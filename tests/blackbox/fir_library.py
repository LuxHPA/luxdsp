#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box FIR impulse library checks: import, peak offset, generation,
deletion guards and persistence across a server restart."""

from __future__ import annotations

import argparse
import math
import os
from pathlib import Path
import struct
import tempfile
from typing import Any

from profile_api_harness import Server, assert_error, check, json_body, upload_text
from lms_pipeline import fir_element, runtime_document


TAPS = 4096


def linear_phase(taps: int, cutoff: float) -> list[float]:
    """Symmetric Hann-windowed sinc low-pass; `cutoff` is a fraction of the rate."""
    centre = (taps - 1) / 2
    values = []
    for index in range(taps):
        x = index - centre
        sinc = 2 * cutoff if x == 0 else math.sin(2 * math.pi * cutoff * x) / (math.pi * x)
        values.append(sinc * (0.5 - 0.5 * math.cos(2 * math.pi * (index + 0.5) / taps)))
    total = sum(values)
    return [value / total for value in values]


def minimum_phase(taps: int, pole: float) -> list[float]:
    """One-pole decay: minimum phase with its peak on the first tap."""
    return [(1 - pole) * pole**index for index in range(taps)]


def text(channels: list[list[float]]) -> bytes:
    return "".join(" ".join(f"{channel[index]:.17e}" for channel in channels) + "\n" for index in range(len(channels[0]))).encode()


def wav_float(rate: int, channels: list[list[float]]) -> bytes:
    frames = b"".join(struct.pack(f"<{len(channels)}f", *(channel[index] for channel in channels)) for index in range(len(channels[0])))
    count = len(channels)
    fmt = struct.pack("<HHIIHH", 3, count, rate, rate * count * 4, count * 4, 32)
    return b"RIFF" + struct.pack("<I", 36 + len(frames)) + b"WAVEfmt " + struct.pack("<I", 16) + fmt + b"data" + struct.pack("<I", len(frames)) + frames


def variant(impulse: dict[str, Any], rate: int) -> dict[str, Any]:
    return next(item for item in impulse["variants"] if item["sample_rate_hz"] == rate)


def request(server: Server, method: str, path: str, body: Any = None, status: int = 200) -> Any:
    actual, _, raw = server.request(method, path, body, cookie=server.cookie, csrf=server.csrf)
    check(actual == status, (method, path, actual, raw[:500]))
    return json_body(raw) if raw else None


def gain_db(server: Server, impulse_id: str, rate: int) -> float:
    response = request(server, "GET", f"/api/fir-impulses/{impulse_id}/variants/{rate}/response?minimum_hz=1000&maximum_hz=1001&points=2")
    check(response["sample_rate_hz"] == rate and response["transfers"], response)
    return response["transfers"][0]["magnitude_db"][0]


def run(root: Path, binary: Path, sox: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="luxdsp-fir-library-") as temporary:
        data_dir = Path(temporary)
        server = Server(root, binary, sox, data_dir)
        try:
            # Peak offset of the uploaded coefficients against the SoX fir origin.
            pre_peak = TAPS - 1 - (TAPS >> 1)
            linear = upload_text(server, "linear", 44_100, text([linear_phase(TAPS, 0.2)]))
            minimum = upload_text(server, "minimum", 44_100, text([minimum_phase(TAPS, 0.9)]))
            check(variant(linear, 44_100)["peak_offset_samples"] == 0, linear)
            check(variant(minimum, 44_100)["peak_offset_samples"] == -pre_peak, minimum)
            check(abs(variant(minimum, 44_100)["peak_offset_seconds"] + pre_peak / 44_100) < 1e-12, minimum)

            # Several WAV files become variants of one stereo impulse.
            stereo = [linear_phase(TAPS, 0.2), minimum_phase(TAPS, 0.9)]
            wav = request(server, "POST", "/api/fir-impulses?name=wav&filename=w441.wav&format=wav", wav_float(44_100, stereo), 201)
            wav = request(server, "POST", f"/api/fir-impulses/{wav['id']}/variants?filename=w1764.wav&format=wav", wav_float(176_400, stereo), 201)
            check(wav["channels"] == 2 and [item["sample_rate_hz"] for item in wav["variants"]] == [44_100, 176_400], wav)
            check(variant(wav, 44_100)["peak_offset_samples"] == 0, wav)

            # Four columns describe a 2x2 matrix.
            matrix = upload_text(server, "matrix", 48_000, b"1 0.5 0.25 2\n")
            check([(role["input_channel"], role["output_channel"]) for role in matrix["channel_map"]] == [(1, 1), (1, 2), (2, 1), (2, 2)], matrix)

            # Generation from the nearest upload, the higher on a tie.
            missing = request(server, "GET", f"/api/fir-impulses/{wav['id']}/missing-rates")["sample_rates_hz"]
            check(missing == [48_000, 88_200, 96_000, 192_000, 352_800, 384_000, 705_600, 768_000], missing)
            assert_error(server, "POST", f"/api/fir-impulses/{wav['id']}/generate", {"sample_rates_hz": [50_000]}, 422, "invalid_impulse")
            assert_error(server, "POST", f"/api/fir-impulses/{wav['id']}/generate", {"sample_rates_hz": [44_100]}, 409, "variant_exists")
            wav = request(server, "POST", f"/api/fir-impulses/{wav['id']}/generate", {"sample_rates_hz": [48_000, 88_200]})
            check(variant(wav, 48_000)["origin"] == {"kind": "generated", "from_sample_rate_hz": 44_100}, wav)
            check(variant(wav, 88_200)["origin"] == {"kind": "generated", "from_sample_rate_hz": 176_400}, wav)
            check(variant(wav, 48_000)["taps"] >= math.ceil(TAPS * 48_000 / 44_100), wav)
            for rate in (48_000, 88_200):
                generated_variant = variant(wav, rate)
                source = variant(wav, generated_variant["origin"]["from_sample_rate_hz"])
                # The peak is located to one sample at either rate.
                tolerance = 1 / rate + 1 / source["sample_rate_hz"]
                check(abs(generated_variant["peak_offset_seconds"] - source["peak_offset_seconds"]) <= tolerance, (source, generated_variant))
                check(abs(gain_db(server, wav["id"], rate) - gain_db(server, wav["id"], source["sample_rate_hz"])) < 1e-3, rate)
            minimum = request(server, "POST", f"/api/fir-impulses/{minimum['id']}/generate", {"sample_rates_hz": [96_000]})
            check(abs(variant(minimum, 96_000)["peak_offset_seconds"] + pre_peak / 44_100) <= 1 / 44_100 + 1 / 96_000, minimum)

            # A generated variant can be removed and generated again.
            request(server, "DELETE", f"/api/fir-impulses/{wav['id']}/variants/48000", status=204)
            check(48_000 in request(server, "GET", f"/api/fir-impulses/{wav['id']}/missing-rates")["sample_rates_hz"], wav)
            wav = request(server, "POST", f"/api/fir-impulses/{wav['id']}/generate", {"sample_rates_hz": [48_000]})
            assert_error(server, "DELETE", f"/api/fir-impulses/{linear['id']}/variants/44100", None, 409, "last_uploaded_variant")

            # Every reference blocks deletion, even from a bypassed element.
            document = runtime_document([{**fir_element(wav["id"]), "bypass": True}], "library ref")
            profile = request(server, "POST", "/api/profiles", document, 201)
            assert_error(server, "DELETE", f"/api/fir-impulses/{wav['id']}", None, 409, "impulse_in_use")
            assert_error(server, "DELETE", f"/api/fir-impulses/{wav['id']}/variants/176400", None, 409, "impulse_in_use")
            request(server, "DELETE", f"/api/fir-impulses/{wav['id']}/variants/88200", status=204)
            library = request(server, "GET", "/api/fir-impulses")
        finally:
            server.stop()

        # Everything survives a restart, including the deletion guard.
        server = Server(root, binary, sox, data_dir)
        try:
            check(request(server, "GET", "/api/fir-impulses") == library, "library changed across restart")
            check(gain_db(server, wav["id"], 48_000) is not None, wav)
            assert_error(server, "DELETE", f"/api/fir-impulses/{wav['id']}", None, 409, "impulse_in_use")
            request(server, "DELETE", f"/api/profiles/{profile['id']}", status=204)
            request(server, "DELETE", f"/api/fir-impulses/{wav['id']}", status=204)
            check(not (data_dir / "fir-impulses" / wav["id"]).exists(), wav)
            print("fir_library: PASS")
        finally:
            server.stop()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    check(args.server.is_file() and os.access(args.server, os.X_OK), args.server)
    check(args.sox.is_file() and os.access(args.sox, os.X_OK), args.sox)
    run(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
