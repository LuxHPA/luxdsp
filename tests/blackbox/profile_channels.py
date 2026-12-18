#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Bounded black-box server-channel checks for profile channel selection."""

from __future__ import annotations

import argparse
import cmath
import http.client
import json
import os
from pathlib import Path
import re
import shlex
import struct
import subprocess
import sys
import tempfile
import time
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parent))

from lms_pipeline import (  # noqa: E402
    PCM,
    FakePlayer,
    HttpFixture,
    Server as LmsServer,
    lms_mac,
    read_client,
    run_runtime_case,
    runtime_document,
    strm_start,
)
from profile_api_harness import Server, json_body  # noqa: E402


def check(condition: bool, message: object) -> None:
    if not condition:
        raise AssertionError(message)


def eq_document(channels: str | list[int], frequency: float = 1000.0, gain: float = 6.0) -> dict[str, Any]:
    return runtime_document(
        [{"type": "eq", "channels": channels, "shape": "peak", "frequency_hz": frequency, "q": 1.0, "gain_db": gain}]
    )


def request(server: Server, method: str, path: str, body: Any | None = None) -> tuple[int, bytes]:
    status, _, raw = server.request(method, path, body, cookie=server.cookie, csrf=server.csrf)
    return status, raw


def plot_coefficients(sox: Path, frequency: float = 1000.0, gain: float = 6.0) -> tuple[list[float], list[float]]:
    result = subprocess.run(
        [str(sox), "--plot", "data", "-r48000", "-c2", "-n", "-n", "equalizer", str(frequency), "1", str(gain)],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20, check=False,
    )
    check(result.returncode in (0, 2), result.stderr[-1000:])
    text = result.stdout.decode("utf-8")
    check("# name: b" in text and "# name: a" in text, text[:500])
    b_text, a_text = text.split("# name: b", 1)[1].split("# name: a", 1)
    number = r"^\s*([+-]?[0-9.]+e[+-][0-9]+)\s*$"
    b = [float(v) for v in re.findall(number, b_text, re.MULTILINE)]
    a = [float(v) for v in re.findall(number, a_text, re.MULTILINE)]
    check(len(b) == 3 and len(a) == 3, (b, a))
    return b, a


def expected_iir(b: list[float], a: list[float], frequency: float) -> complex:
    z = cmath.exp(-2j * 3.141592653589793 * frequency / 48000)
    return sum(c * z**i for i, c in enumerate(b)) / sum(c * z**i for i, c in enumerate(a))


def response_request(profile: dict[str, Any], request_id: str) -> dict[str, Any]:
    return {
        "request_id": request_id, "document": profile, "scope": {"kind": "chain"},
        "grid": {"minimum_hz": 100.0, "maximum_hz": 10000.0, "points": 8}, "analysis_rate_hz": 48000,
    }


def assert_graph_scope(server: Server, sox: Path) -> None:
    for label, channel in (("left", [1]), ("right", [2]), ("both", "all")):
        hashes: list[str] = []
        for variant, (eq_frequency, eq_gain) in enumerate(((1000.0, 6.0), (1345.0, -1.1))):
            b, a = plot_coefficients(sox, eq_frequency, eq_gain)
            request_id = f"graph-{label}-{variant}"
            status, raw = request(server, "POST", "/api/profiles/response", response_request(eq_document(channel, eq_frequency, eq_gain), request_id))
            body = json_body(raw)
            check(status == 200 and body["request_id"] == request_id, (status, body))
            hashes.append(body["analysis_hash"])
            transfers = {(item["output_channel"], item["input_channel"]): item for item in body["transfers"]}
            for index, frequency in enumerate(body["frequency_hz"]):
                h = expected_iir(b, a, frequency)
                matrix = {
                    (1, 1): 1.0,
                    (1, 2): 0.0,
                    (2, 1): 0.0,
                    (2, 2): 1.0,
                }
                expected = {
                    key: value * h if channel == [1] and key[0] == 1
                    or channel == [2] and key[0] == 2
                    or channel == "all"
                    else value
                    for key, value in matrix.items()
                }
                for key, transfer in transfers.items():
                    actual = complex(transfer["real"][index], transfer["imaginary"][index])
                    check(abs(actual - expected[key]) < 1e-8, (label, key, frequency, actual, expected[key]))
        check(hashes[0] != hashes[1], (label, hashes))


def runtime_payload() -> bytes:
    frames = [(100_000_000, -200_000_000), (300_000_000, -400_000_000), (-500_000_000, 600_000_000), (700_000_000, -800_000_000)]
    return b"".join(struct.pack("<ii", left, right) for left, right in frames)


def assert_runtime(root: Path, server: Path, sox: Path) -> None:
    source = runtime_payload()

    def sox_golden(selected: int | None) -> bytes:
        with tempfile.TemporaryDirectory(prefix="luxdsp-channel-golden-") as temporary:
            temporary_path = Path(temporary)
            input_path = temporary_path / "input.raw"
            output_path = temporary_path / "output.raw"
            input_path.write_bytes(source)
            args = [
                str(sox),
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-L", "-r", "48000", "-c", "2",
                str(input_path),
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-L", "-r", "48000", "-c", "2",
                str(output_path), "equalizer",
            ]
            if selected is not None:
                args.append(f"--channels={selected}")
            args.extend(["1000", "1q", "6"])
            result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20, check=False)
            check(result.returncode == 0, result.stderr[-1000:])
            return output_path.read_bytes()

    for name, selected in (("left", 1), ("right", 2), ("both", None)):
        channels = [selected] if selected is not None else "all"
        run_runtime_case(
            root, server, sox, name=f"channels-{name}", source_body=source, codec=b"p3421",
            expected=sox_golden(selected), formats=[PCM],
            profile_builder=lambda _server, _player, channels=channels: eq_document(channels),
        )


def assert_probe_cleanup(root: Path, server_binary: Path, sox: Path) -> None:
    """Startup verification bounds a hanging or noisy SoX and reaps every probe child."""
    for mode, bound_seconds in (("timeout", 10.0), ("output", 8.0)):
        with tempfile.TemporaryDirectory(prefix=f"luxdsp-channel-probe-{mode}-") as temporary:
            temporary_path = Path(temporary)
            marker = temporary_path / "probe-pids"
            fixture = temporary_path / "sox-fixture"
            fixture.write_text(
                "#!/bin/sh\n"
                f"echo $$ >> {shlex.quote(str(marker))}\n"
                "if [ \"$1\" = \"--help-effect\" ]; then\n"
                + ("  exec /bin/sleep 20\n" if mode == "timeout" else "  dd if=/dev/zero bs=1024 count=20 2>/dev/null\n")
                + "  exit 1\n"
                "fi\n"
                f"exec {shlex.quote(str(sox))} \"$@\"\n",
                encoding="utf-8",
            )
            fixture.chmod(0o755)
            data_dir = temporary_path / "data"
            data_dir.mkdir()
            started = time.monotonic()
            server = Server(root, server_binary, fixture, data_dir)
            try:
                elapsed = time.monotonic() - started
                status, raw = request(server, "GET", "/api/health")
                health = json_body(raw)
                check(status == 200 and health["audio_ready"] is False, (mode, status, health))
                check(any(problem["code"] == "sox_missing_effect" for problem in health["audio_problems"]), (mode, health))
                check(elapsed < bound_seconds, (mode, elapsed))
                pids = [int(line) for line in marker.read_text().splitlines() if line.strip()] if marker.exists() else []
                time.sleep(0.2)
                for pid in pids:
                    try:
                        os.kill(pid, 0)
                    except ProcessLookupError:
                        continue
                    raise AssertionError((mode, "probe child still exists", pid))
            finally:
                server.stop()
    print("SKIP probe cancellation: no cancellation endpoint is exposed by the assigned API")


def assert_old_engine_runtime(root: Path, server_binary: Path, sox: Path, old_sox: Path) -> None:
    """Save under the new engine, restart on the old one, then fail causally at runtime."""
    assert_refused_before_audio(
        root, server_binary, sox, old_sox, eq_document([1]),
        player_id="channels-old-engine", audio_ready=False, log_marker="lacks option --channels",
    )
    print("PASS old-engine runtime guard: causal failure before audio")


def assert_refused_before_audio(
    root: Path,
    server_binary: Path,
    save_sox: Path,
    run_sox: Path,
    document: dict[str, Any],
    *,
    player_id: str,
    audio_ready: bool,
    log_marker: str,
) -> None:
    """Save `document` under `save_sox`, restart on `run_sox`, assign it and
    start a track: the track ends before any audio and the log names the cause."""
    import socket
    import threading

    source = runtime_payload()
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: LmsServer | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http = HttpFixture(source)
    http_thread: threading.Thread | None = None
    temporary_context = tempfile.TemporaryDirectory(prefix="luxdsp-refused-runtime-")
    try:
        server = LmsServer(root, server_binary, Path(temporary_context.name), lms_port, save_sox)
        status, body, _ = server.request("POST", "/api/profiles", document)
        check(status == 201, (status, body))
        profile_id = str(json.loads(body)["id"])

        server.stop()
        data_dir = Path(temporary_context.name)
        server = LmsServer(root, server_binary, data_dir, lms_port, run_sox)
        status, body, _ = server.request("GET", "/api/health")
        check(status == 200 and json.loads(body)["audio_ready"] is audio_ready, (status, body))

        player = FakePlayer(server, player_id, b"", formats=[PCM])
        server.wait_players(1)
        lms, _ = lms_listener.accept()
        lms.settimeout(5)
        opcode, payload = read_client(lms)
        check(opcode == b"HELO" and payload[2:8] == lms_mac(player_id), (opcode, payload[:16]))
        status, body, _ = server.request(
            "PUT", f"/api/players/{player_id}/profile", {"profile_id": profile_id}
        )
        check(status == 200, (status, body))
        http_thread = threading.Thread(target=http.serve, daemon=True)
        http_thread.start()
        lms.sendall(strm_start(http.port, b"p3421"))

        events: list[bytes] = []
        stream_ended = False
        # A track refused after the source connected ends once the source
        # cleanup budget (12 s) runs out.
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline and b"STMn" not in events:
            try:
                opcode, payload = read_client(lms)
            except TimeoutError:
                continue
            except Exception:
                stream_ended = True
                break
            if opcode == b"STAT":
                events.append(payload[:4])
            elif opcode == b"RESP":
                check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
            elif opcode == b"DSCO":
                raise AssertionError(("runtime disconnected", payload[:64], events))
        check(stream_ended or b"STMn" in events, events)
        check(b"STMu" not in events, events)
        check(bytes(player.received) == b"", bytes(player.received))
        # The cause reaches the log as the failure is handled, after the STAT.
        deadline = time.monotonic() + 5
        log = server.log_path.read_text(errors="replace")
        while log_marker not in log and time.monotonic() < deadline:
            time.sleep(0.1)
            log = server.log_path.read_text(errors="replace")
        check(log_marker in log, log[-6000:])
    finally:
        http.close()
        if http_thread is not None:
            http_thread.join(timeout=5)
        lms_listener.close()
        if lms is not None:
            lms.close()
        if player is not None:
            player.close()
        if server is not None:
            server.stop()
        temporary_context.cleanup()


def assert_scope_and_old_engine(root: Path, server_binary: Path, sox: Path, old_sox: Path | None) -> None:
    with tempfile.TemporaryDirectory(prefix="luxdsp-channel-schema-") as temporary:
        server = Server(root, server_binary, sox, Path(temporary))
        try:
            assert_graph_scope(server, sox)
        finally:
            server.stop()

    if old_sox is None:
        print("SKIP old-engine: snapshot executable not found")
        return
    with tempfile.TemporaryDirectory(prefix="luxdsp-channel-old-") as temporary:
        server = Server(root, server_binary, old_sox, Path(temporary))
        try:
            status, raw = request(server, "GET", "/api/health")
            health = json_body(raw)
            check(status == 200 and health["audio_ready"] is False, health)
            check(any("lacks option --channels" in problem for problem in health["audio_problems"]), health)
        finally:
            server.stop()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    parser.add_argument("--sox-old", type=Path, default=Path("work/sox-channel-before/sox"))
    args = parser.parse_args()
    check(args.server.is_file() and os.access(args.server, os.X_OK), args.server)
    check(args.sox.is_file() and os.access(args.sox, os.X_OK), args.sox)
    old_sox = args.sox_old if args.sox_old.is_absolute() else args.cwd / args.sox_old
    try:
        assert_scope_and_old_engine(args.cwd.resolve(), args.server.resolve(), args.sox.resolve(), old_sox.resolve() if old_sox.is_file() else None)
        assert_probe_cleanup(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
        if old_sox.is_file():
            assert_old_engine_runtime(args.cwd.resolve(), args.server.resolve(), args.sox.resolve(), old_sox.resolve())
        assert_runtime(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
    except Exception as error:
        print(f"FAIL {error}")
        return 1
    print("profile_channels: PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
