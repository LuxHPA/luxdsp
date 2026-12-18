#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Generated FIR variant runtime and CPU phase/gain acceptance fixture.

The server generates each target-rate variant through the impulse library API
and plays it through the loopback LMS/fake player path.  The captured runtime
stream is then checked against an independent SoX CPU invocation using the
stored variant file.  The variant is also applied to a target-rate impulse so
that the FIR origin is checked independently of the source-rate converter.
"""

from __future__ import annotations

import argparse
import math
import os
from pathlib import Path
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
from typing import Any


TESTS_DIR = Path(__file__).resolve().parent
if str(TESTS_DIR) not in sys.path:
    sys.path.insert(0, str(TESTS_DIR))

import lms_pipeline as fixture


def run_sox_cpu(sox: Path, args: list[str], body: bytes) -> bytes:
    env = os.environ.copy()
    env.pop("SOX_OPTS", None)
    result = subprocess.run(
        [str(sox), *args],
        input=body,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        timeout=30,
        env=env,
    )
    fixture.check(result.returncode == 0, (result.returncode, result.stderr[-2000:]))
    return result.stdout


def symmetric_coefficients(tap_count: int) -> list[float]:
    fixture.check(tap_count in (31, 32), tap_count)
    if tap_count == 31:
        values = [float(index) for index in range(1, 17)] + [float(index) for index in range(15, 0, -1)]
    else:
        values = [float(index) for index in range(1, 17)] + [float(index) for index in range(16, 0, -1)]
    total = sum(values)
    return [value / total for value in values]


def pcm_impulse(frame_count: int, impulse_frame: int, amplitude: int) -> bytes:
    fixture.check(0 <= impulse_frame < frame_count, (frame_count, impulse_frame))
    silence = struct.pack("<ii", 0, 0)
    impulse = struct.pack("<ii", amplitude, 0)
    return silence * impulse_frame + impulse + silence * (frame_count - impulse_frame - 1)


def unpack_pcm_stereo(body: bytes) -> list[tuple[int, int]]:
    fixture.check(len(body) % 8 == 0, len(body))
    return list(struct.iter_unpack("<ii", body))


def unpack_f64_mono(body: bytes) -> list[float]:
    fixture.check(len(body) % 8 == 0, len(body))
    return [struct.unpack("<d", body[index : index + 8])[0] for index in range(0, len(body), 8)]


def first_mismatch(left: bytes, right: bytes) -> tuple[int, int, int] | None:
    limit = min(len(left), len(right))
    for index in range(limit):
        if left[index] != right[index]:
            return index, left[index], right[index]
    if len(left) != len(right):
        return limit, -1, -1
    return None


def runtime_case(
    root: Path,
    server_binary: Path,
    sox: Path,
    *,
    name: str,
    source_rate: int,
    target_rate: int,
    codec: bytes,
    source_coefficients: list[float],
    source_body: bytes,
    impulse_frame: int,
) -> dict[str, Any]:
    listener = socket.socket()
    listener.bind(("127.0.0.1", 0))
    listener.listen(1)
    lms_port = int(listener.getsockname()[1])
    server: fixture.Server | None = None
    player: fixture.FakePlayer | None = None
    lms: socket.socket | None = None
    http = fixture.HttpFixture(source_body)
    http_thread: threading.Thread | None = None
    temporary_context = tempfile.TemporaryDirectory(prefix=f"luxdsp-fir-phase-{name}-")
    data_dir = Path(temporary_context.name)
    try:
        server = fixture.Server(
            root,
            server_binary,
            data_dir,
            lms_port,
            sox,
            extra_env={"SOX_OPTS": ""},
        )
        coefficient_text = "\n".join(f"{value:.17e}" for value in source_coefficients) + "\n"
        impulse = fixture.create_impulse(server, f"phase-{name}", source_rate, coefficient_text.encode())
        status, body, _ = server.request(
            "POST", f"/api/fir-impulses/{impulse['id']}/generate", {"sample_rates_hz": [target_rate]}
        )
        fixture.check(status == 200, (status, body))
        impulse = fixture.json.loads(body)
        variant = next(item for item in impulse["variants"] if item["sample_rate_hz"] == target_rate)
        fixture.check(variant["origin"] == {"kind": "generated", "from_sample_rate_hz": source_rate}, variant)
        # A symmetric kernel resampled with linear phase keeps its peak on the
        # origin, up to the fractional centre of the new grid.
        fixture.check(abs(variant["peak_offset_samples"]) <= 1, variant)
        profile_id = fixture.create_runtime_profile(server, f"fir-phase-{name}", [fixture.fir_element(impulse["id"])])
        fixture.check(profile_id, "runtime profile id missing")
        player_id = f"fir-phase-{name}"
        fixture.assign_profile(server, player_id, profile_id)
        player = fixture.FakePlayer(
            server,
            player_id,
            b"",
            eos_targets=[0],
            formats=[{**fixture.PCM, "sample_rate_hz": target_rate}],
        )
        server.wait_players(1)
        lms, _ = listener.accept()
        lms.settimeout(5)
        opcode, payload = fixture.read_client(lms)
        fixture.check(opcode == b"HELO" and payload[2:8] == fixture.lms_mac(player_id), (opcode, payload[:16]))
        http_thread = threading.Thread(target=http.serve, daemon=True)
        http_thread.start()
        lms.sendall(fixture.strm_start(http.port, codec))
        events: list[bytes] = []
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline and b"STMu" not in events:
            opcode, payload = fixture.read_client(lms)
            if opcode == b"STAT":
                events.append(payload[:4])
            elif opcode == b"RESP":
                fixture.check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
            elif opcode == b"DSCO":
                raise AssertionError(payload)
        fixture.check(
            all(marker in events for marker in (b"STMc", b"STMs", b"STMd", b"STMu")),
            (name, events),
        )
        received = bytes(player.received)
        cache_path = fixture.variant_file(data_dir, impulse, target_rate)
        cached = [float(token) for token in cache_path.read_text(encoding="utf-8").split()]
        fixture.check(cached and all(math.isfinite(value) for value in cached), cache_path)
        fixture.check(len(cached) > len(source_coefficients), (len(cached), len(source_coefficients)))

        source_symmetry_error = max(
            abs(source_coefficients[index] - source_coefficients[-1 - index])
            for index in range(len(source_coefficients))
        )
        fixture.check(source_symmetry_error < 1e-15, source_symmetry_error)
        cache_gain = sum(cached)
        fixture.check(abs(cache_gain - 1.0) <= 1e-6, (name, cache_gain))

        # This is the independent runtime golden: use the stored variant in a
        # separate CPU SoX process, with exactly the profile's rate/FIR chain.
        expected = run_sox_cpu(
            sox,
            [
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", str(source_rate), "-c", "2", "-L", "-",
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", str(target_rate), "-c", "2", "-L", "-",
                "rate", "-v", str(target_rate),
                # The stream grows by a late peak, declared latency, and by the
                # taps past the centre, which the fir effect lets out on silence.
                "pad", "0", f"{max(variant['peak_offset_samples'], 0) + len(cached) // 2}s",
                "fir", str(cache_path),
            ],
            source_body,
        )
        mismatch = first_mismatch(received, expected)
        if mismatch is not None:
            print(
                f"MISMATCH {name}: first_byte={mismatch[0]} actual={mismatch[1]} expected={mismatch[2]} "
                f"actual_bytes={len(received)} expected_bytes={len(expected)}",
                flush=True,
            )
            raise AssertionError((name, mismatch))
        actual_frames = unpack_pcm_stereo(received)
        expected_frames = unpack_pcm_stereo(expected)
        fixture.check(len(actual_frames) == len(expected_frames), (name, len(actual_frames), len(expected_frames)))

        # Apply only the stored variant at its target rate.  SoX's CPU FIR
        # origin is pre_peak = N-1-(N>>1), with post_peak as the remaining
        # tail.  This avoids treating FIFO time-to-first-output as phase.
        target_frames = 8192
        target_impulse = target_frames // 2
        impulse_f64 = b"".join(
            struct.pack("<d", 1.0 if index == target_impulse else 0.0)
            for index in range(target_frames)
        )
        fir_only = unpack_f64_mono(
            run_sox_cpu(
                sox,
                [
                    "-t", "f64", "-e", "floating-point", "-b", "64", "-L", "-r", str(target_rate), "-c", "1", "-",
                    "-t", "f64", "-e", "floating-point", "-b", "64", "-r", str(target_rate), "-c", "1", "-",
                    "fir", str(cache_path),
                ],
                impulse_f64,
            )
        )
        fixture.check(len(fir_only) == target_frames, (name, len(fir_only), target_frames))
        pre_peak = len(cached) - 1 - (len(cached) >> 1)
        post_peak = len(cached) - 1 - pre_peak
        fixture.check(target_impulse - pre_peak >= 0 and target_impulse + post_peak < len(fir_only), (name, pre_peak, post_peak))
        response = fir_only[target_impulse - pre_peak : target_impulse + post_peak + 1]
        max_kernel_error = max(abs(actual - expected_kernel) for actual, expected_kernel in zip(response, cached))
        fixture.check(max_kernel_error <= 1e-10, (name, max_kernel_error, len(cached)))
        response_gain = sum(response)
        phase_offset = sum((index - pre_peak) * value for index, value in enumerate(response)) / response_gain
        print(
            f"PASS {name}: cache_taps={len(cached)} cache_dc={cache_gain:.9f} "
            f"frames={len(actual_frames)} kernel_error={max_kernel_error:.3e} phase_offset={phase_offset:.6f}",
            flush=True,
        )
        # The variant keeps the source origin on its own: its centroid sits
        # where the source centroid sits, converted to target samples.
        source_pre_peak = len(source_coefficients) - 1 - (len(source_coefficients) >> 1)
        source_offset = sum((index - source_pre_peak) * value for index, value in enumerate(source_coefficients)) / sum(source_coefficients)
        expected_offset = source_offset * target_rate / source_rate
        fixture.check(abs(phase_offset - expected_offset) <= 1e-6, (name, phase_offset, expected_offset, pre_peak, post_peak))
        return {
            "name": name,
            "cache_taps": len(cached),
            "cache_dc": cache_gain,
            "frames": len(actual_frames),
            "phase_offset": phase_offset,
        }
    except Exception as error:
        log = server.log_path.read_text(errors="replace") if server is not None else ""
        raise AssertionError(
            f"FIR phase case {name} failed: {error}; "
            f"player_error={player.error if player is not None else None!r}; server_log_tail={log[-6000:]!r}"
        ) from error
    finally:
        http.close()
        if http_thread is not None:
            http_thread.join(timeout=5)
        listener.close()
        if lms is not None:
            try:
                lms.close()
            except OSError:
                pass
        if player is not None:
            player.close()
        if server is not None:
            server.stop()
        temporary_context.cleanup()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    root = args.cwd.resolve()
    server_binary = (args.server or root / "publish/luxdsp").resolve()
    sox = args.sox.resolve()
    fixture.check(server_binary.is_file() and os.access(server_binary, os.X_OK), server_binary)
    fixture.check(sox.is_file() and os.access(sox, os.X_OK), sox)
    summaries: list[dict[str, Any]] = []
    for tap_count, source_rate, target_rate, codec in (
        (31, 48_000, 96_000, b"p3421"),
        (32, 48_000, 96_000, b"p3421"),
        (31, 96_000, 44_100, b"p3921"),
        (32, 96_000, 44_100, b"p3921"),
    ):
        name = f"n{tap_count}-{source_rate}-to-{target_rate}"
        source_coefficients = symmetric_coefficients(tap_count)
        frames = 8192
        impulse_frame = frames // 2
        summaries.append(
            runtime_case(
                root,
                server_binary,
                sox,
                name=name,
                source_rate=source_rate,
                target_rate=target_rate,
                codec=codec,
                source_coefficients=source_coefficients,
                source_body=pcm_impulse(frames, impulse_frame, 0x20000000),
                impulse_frame=impulse_frame,
            )
        )
    print(f"PASS FIR phase/gain matrix: {summaries}")


if __name__ == "__main__":
    main()
