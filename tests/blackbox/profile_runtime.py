#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Runtime conversion and FIR-bank checks with independent SoX goldens."""

from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct
import tempfile
from typing import Any

from lms_pipeline import (
    PCM,
    FakePlayer,
    Server,
    check,
    dff_payload,
    dsd_format,
    run_runtime_case,
    run_sox,
    runtime_document,
)

BEST = {"quality": "float", "phase": "linear"}
MODULATOR = {"kind": "sdm", "filter": "default", "trellis": None}


def impulse_stereo(frame_count: int = 256) -> bytes:
    frames = []
    for index in range(frame_count):
        left = 1 << 28 if index == 0 else 0
        right = 2 << 28 if index == 16 else 0
        frames.append(struct.pack("<ii", left, right))
    return b"".join(frames)


def matrix_impulse(server: Server, name: str) -> str:
    """A four-channel impulse (L→L, L→R, R→L, R→R) with a 48 and a 96 kHz variant."""
    status, body, _ = server.request(
        "POST", f"/api/fir-impulses?name={name}&filename={name}-48.txt&format=text&sample_rate_hz=48000", b"11 17 13 19\n"
    )
    check(status == 201, (status, body))
    impulse_id = json.loads(body)["id"]
    status, body, _ = server.request(
        "POST", f"/api/fir-impulses/{impulse_id}/variants?filename={name}-96.txt&format=text&sample_rate_hz=96000", b"1 4 2 8\n"
    )
    check(status == 201, (status, body))
    return impulse_id


def profile_document(server: Server) -> dict[str, Any]:
    return runtime_document(
        [
            {"type": "eq", "channels": "all", "shape": "peak", "frequency_hz": 1000.0, "q": 1.0, "gain_db": 3.0},
            {"type": "fir", "impulse_id": matrix_impulse(server, "fir-matrix")},
        ]
    )


def independent_expected(sox: Path, source: bytes, input_rate: int, coefficient_paths: list[Path]) -> bytes:
    # Built here independently of the profile compiler: rate conversion, the
    # EQ, independent route FIRs and the final non-cascading sum are the
    # runtime golden under test.
    return run_sox(
        sox,
        [
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", str(input_rate), "-c", "2", "-L", "-",
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "96000", "-c", "2", "-L", "-",
            "rate", "-v", "96000",
            "equalizer", "1000", "1q", "3",
            "remix", "-m", "1", "2", "1", "2",
            "fir",
            f"1={coefficient_paths[0]}", f"2={coefficient_paths[1]}",
            f"3={coefficient_paths[2]}", f"4={coefficient_paths[3]}",
            "remix", "-m", "1,2", "3,4",
        ],
        source,
    )


# The profile effects in the reference SoX commands, with every FIR path
# reduced to its channel: the coefficient files live in the server library.
GOLDEN_PROFILE_WORDS = [
    "equalizer", "1000", "1q", "3",
    "remix", "-m", "1", "2", "1", "2",
    "fir", "1=", "2=", "3=", "4=",
    "remix", "-m", "1,2", "3,4",
]


def check_signal_path(signal_path: dict[str, Any] | None, kinds: list[str], words: list[str]) -> None:
    """The exposed path lists the stages run and exactly the SoX effects launched."""
    check(signal_path is not None and len(signal_path["compiled_hash"]) == 64, signal_path)
    check([step["kind"] for step in signal_path["steps"]] == kinds, signal_path)
    exposed = [
        word.split("=")[0] + "=" if effect[0] == "fir" and "=" in word else word
        for step in signal_path["steps"]
        for effect in step["effects"]
        for word in effect
    ]
    check(exposed == words, (exposed, words))
    transport = next(step for step in signal_path["steps"] if step["kind"] == "transport")
    device = next(step for step in signal_path["steps"] if step["kind"] == "device")
    check(transport["output"]["sample_rate_hz"] == 96_000, transport)
    check(device["params"]["format"]["sample_rate_hz"] == 96_000, device)


def run_pcm_case(root: Path, binary: Path, sox: Path, input_rate: int) -> None:
    # 235 input frames at 44.1 kHz land on one complete 512-frame runtime
    # block after 96 kHz conversion. This avoids a partial trailing SoX block
    # while retaining distinct L/R impulses for the matrix sum assertion.
    source = impulse_stereo(235)
    with tempfile.TemporaryDirectory(prefix=f"luxdsp-profile-runtime-{input_rate}-") as temporary:
        coefficient_paths = []
        for index, value in enumerate((1, 2, 4, 8)):
            path = Path(temporary) / f"golden-{index}.txt"
            path.write_text(f"{value}\n", encoding="utf-8")
            coefficient_paths.append(path)
        expected = independent_expected(sox, source, input_rate, coefficient_paths)

    def verify_runtime(_data_dir: Path, received: bytes) -> None:
        check(received == expected, (len(received), len(expected)))

    def verify_prepare(_lms: Any, player: FakePlayer, _received: bytes) -> None:
        prepares = [message for message in player.wire_messages if message.get("type") == "prepare"]
        check(len(prepares) == 1, prepares)
        check(prepares[0]["format"]["sample_rate_hz"] == 96_000, prepares)
        check_signal_path(
            player.playing_paths[-1],
            ["source", "decode", "resample", "equalizer", "fir", "write", "transport", "volume", "device"],
            ["rate", "-v", "96000", *GOLDEN_PROFILE_WORDS],
        )

    run_runtime_case(
        root,
        binary,
        sox,
        name=f"profile-fir-matrix-{input_rate}",
        source_body=source,
        codec=b"p3321" if input_rate == 44_100 else b"p3921",
        expected=expected,
        formats=[{**PCM, "sample_rate_hz": 96_000}],
        profile_builder=lambda server, _player_id: profile_document(server),
        inspect_data=verify_runtime,
        repeat_runtime=verify_prepare,
    )
    print(f"PASS EQ + FIR matrix {input_rate}->96000 selected bank96 exact runtime")


def run_dsd_pcm_case(root: Path, binary: Path, sox: Path) -> None:
    # This is a valid DFF source (the same native-DSD fixture family used by
    # profile_contract.py), played by a PCM-only player.
    source = dff_payload(bytes.fromhex("963d1e72a4c83f51") * 8)
    with tempfile.TemporaryDirectory(prefix="luxdsp-profile-dsd-runtime-") as temporary:
        coefficient_paths = []
        for index, value in enumerate((1, 2, 4, 8)):
            path = Path(temporary) / f"golden-{index}.txt"
            path.write_text(f"{value}\n", encoding="utf-8")
            coefficient_paths.append(path)
        # Independent SoX contract: decode DSD to 352.8 kHz PCM, convert to
        # the 96 kHz output rate, then apply the EQ and the selected 96 kHz FIR bank and
        # sum its four route outputs.
        expected = run_sox(
            sox,
            [
                "-t", "dff", "-", "-t", "raw", "-e", "signed-integer", "-b", "32",
                "-r", "96000", "-c", "2", "-L", "-",
                "rate", "-v", "352800",
                "rate", "-v", "96000",
                "equalizer", "1000", "1q", "3",
                "remix", "-m", "1", "2", "1", "2",
                "fir",
                f"1={coefficient_paths[0]}", f"2={coefficient_paths[1]}",
                f"3={coefficient_paths[2]}", f"4={coefficient_paths[3]}",
                "remix", "-m", "1,2", "3,4",
            ],
            source,
        )

    def verify_runtime(_data_dir: Path, received: bytes) -> None:
        check(received == expected, (len(received), len(expected)))

    def verify_prepare(_lms: Any, player: FakePlayer, _received: bytes) -> None:
        prepares = [message for message in player.wire_messages if message.get("type") == "prepare"]
        check(len(prepares) == 1, prepares)
        check(prepares[0]["format"]["format"] == "pcm", prepares)
        check(prepares[0]["format"]["sample_rate_hz"] == 96_000, prepares)
        check_signal_path(
            player.playing_paths[-1],
            ["source", "resample", "resample", "equalizer", "fir", "write", "transport", "volume", "device"],
            ["rate", "-v", "352800", "rate", "-v", "96000", *GOLDEN_PROFILE_WORDS],
        )
        check(player.playing_paths[-1]["steps"][0]["params"]["container"] == "dff", player.playing_paths)

    run_runtime_case(
        root,
        binary,
        sox,
        name="profile-dsd-pcm96-fir96",
        source_body=source,
        codec=b"d0000",
        expected=expected,
        formats=[{**PCM, "sample_rate_hz": 96_000}],
        profile_builder=lambda server, _player_id: profile_document(server),
        inspect_data=verify_runtime,
        repeat_runtime=verify_prepare,
    )
    print("PASS DSD->PCM352.8->PCM96 EQ + FIR selected bank96 exact runtime")


def pcm_section(rate_hz: int, bits: int, dither: str) -> dict[str, Any]:
    return {
        "output": "pcm",
        "rate": {"kind": "fixed", "hz": rate_hz},
        "rate_limit_hz": None,
        "depth": {"kind": "fixed", "bits": bits},
        "dither": {"kind": dither},
        "resampler": BEST,
    }


def dsd_section(bit_rate_hz: int) -> dict[str, Any]:
    return {"output": "dsd", "rate": {"kind": "fixed", "hz": bit_rate_hz}, "modulator": MODULATOR, "resampler": BEST}


def per_source(pcm: dict[str, Any], dsd: dict[str, Any]) -> dict[str, Any]:
    return {"bit_perfect": False, "mode": {"kind": "per_source", "pcm": pcm, "dsd": dsd}}


def sox_dff(sox: Path, input_args: list[str], effects: list[str], body: bytes) -> bytes:
    """The bitstream of the DFF file SoX writes from the input through the effects."""
    with tempfile.TemporaryDirectory(prefix="luxdsp-dff-reference-") as temporary:
        path = Path(temporary) / "reference.dff"
        run_sox(sox, [*input_args, str(path), *effects], body)
        dff = path.read_bytes()
    offset = 16
    while offset < len(dff):
        chunk, size = dff[offset:offset + 4], int.from_bytes(dff[offset + 4:offset + 12], "big")
        if chunk == b"DSD ":
            return dff[offset + 12:offset + 12 + size]
        offset += 12 + size + (size & 1)
    raise AssertionError("DFF file without DSD chunk")


def sine_pcm(frame_count: int, rate: int) -> bytes:
    import math

    return b"".join(
        struct.pack(
            "<ii",
            int(0.5 * (1 << 31) * math.sin(2 * math.pi * 1000 * index / rate)),
            int(0.25 * (1 << 31) * math.sin(2 * math.pi * 3000 * index / rate)),
        )
        for index in range(frame_count)
    )


def raw_output(rate: int, bits: int) -> list[str]:
    return ["-t", "raw", "-e", "signed-integer", "-b", str(bits), "-r", str(rate), "-c", "2", "-L", "-"]


RAW_44K_INPUT = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "44100", "-c", "2", "-L", "-"]


def prepared_output(player: FakePlayer) -> dict[str, Any]:
    prepares = [message for message in player.wire_messages if message.get("type") == "prepare"]
    check(len(prepares) == 1, prepares)
    return prepares[0]["format"]


def run_pcm_rate_depth_case(root: Path, binary: Path, sox: Path) -> None:
    """44.1 kHz 32 bit to 48 kHz 16 bit without dither: the independent SoX run is bit exact."""
    source = sine_pcm(4410, 44_100)
    expected = run_sox(sox, ["-D", *RAW_44K_INPUT, *raw_output(48_000, 16), "rate", "-x", "48000"], source)
    output = {**PCM, "valid_bits": 16, "slot_bits": 16}

    def verify(_lms: Any, player: FakePlayer, _received: bytes) -> None:
        check(prepared_output(player) == output, prepared_output(player))

    run_runtime_case(
        root,
        binary,
        sox,
        name="conversion-pcm44-pcm48-16",
        source_body=source,
        codec=b"p3321",
        expected=expected,
        formats=[output],
        conversion=per_source(pcm_section(48_000, 16, "none"), pcm_section(48_000, 16, "none")),
        repeat_runtime=verify,
    )
    print("PASS PCM 44.1k/32 -> PCM 48k/16 no dither exact against independent SoX")


def run_pcm_dither_case(root: Path, binary: Path, sox: Path) -> None:
    """44.1 kHz 32 bit to 96 kHz 16 bit for a 32 bit slot with TPDF: with the
    repeatable dither seed the independent SoX run is bit exact."""
    source = sine_pcm(4410, 44_100)
    expected = run_sox(
        sox, ["-D", "-R", *RAW_44K_INPUT, *raw_output(96_000, 16), "rate", "-x", "96000", "dither", "-p", "16"], source
    )
    output = {**PCM, "sample_rate_hz": 96_000, "valid_bits": 16}

    def verify(_lms: Any, player: FakePlayer, _received: bytes) -> None:
        check(prepared_output(player) == output, prepared_output(player))

    run_runtime_case(
        root,
        binary,
        sox,
        name="conversion-pcm44-pcm96-16",
        source_body=source,
        codec=b"p3321",
        expected=expected,
        formats=[output],
        conversion=per_source(pcm_section(96_000, 16, "tpdf"), pcm_section(96_000, 16, "tpdf")),
        repeat_runtime=verify,
    )
    print("PASS PCM 44.1k/32 -> PCM 96k/16 for a 32 bit slot TPDF exact against independent SoX")


def run_pcm_dsd_case(root: Path, binary: Path, sox: Path) -> None:
    """44.1 kHz PCM to DSD64 without a profile: one rate conversion straight to the DSD rate, then the default
    modulator."""
    source = sine_pcm(4410, 44_100)
    expected = sox_dff(
        sox, ["-D", *RAW_44K_INPUT], ["rate", "-x", "2822400", "sdm"], source
    )
    output = dsd_format("msb_first")

    def verify(_lms: Any, player: FakePlayer, _received: bytes) -> None:
        check(prepared_output(player) == output, prepared_output(player))

    run_runtime_case(
        root,
        binary,
        sox,
        name="conversion-pcm44-dsd64",
        source_body=source,
        codec=b"p3321",
        expected=expected,
        formats=[{**PCM, "sample_rate_hz": 44_100}, output],
        conversion=per_source(dsd_section(2_822_400), dsd_section(2_822_400)),
        repeat_runtime=verify,
    )
    print("PASS PCM 44.1k -> DSD64 exact against independent SoX")


def run_dsd_dsd_case(root: Path, binary: Path, sox: Path) -> None:
    """DSD64 to DSD128: decimation to 352.8 kHz, then the modulator at the new rate."""
    source = dff_payload(bytes.fromhex("963d1e72a4c83f51") * 512)
    expected = sox_dff(
        sox, ["-D", "-t", "dff", "-"], ["rate", "-x", "352800", "rate", "-x", "5644800", "sdm"], source
    )
    output = {**dsd_format("msb_first"), "bit_rate_hz": 5_644_800}

    def verify(_lms: Any, player: FakePlayer, _received: bytes) -> None:
        check(prepared_output(player) == output, prepared_output(player))

    run_runtime_case(
        root,
        binary,
        sox,
        name="conversion-dsd64-dsd128",
        source_body=source,
        codec=b"d0000",
        expected=expected,
        formats=[output],
        conversion=per_source(dsd_section(5_644_800), dsd_section(5_644_800)),
        repeat_runtime=verify,
    )
    print("PASS DSD64 -> DSD128 exact against independent SoX")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    run_pcm_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve(), 44_100)
    run_dsd_pcm_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
    run_pcm_rate_depth_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
    run_pcm_dither_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
    run_pcm_dsd_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
    run_dsd_dsd_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
