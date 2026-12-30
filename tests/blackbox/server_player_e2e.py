#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Real LuxDSP -> LuxPlayer middleware -> stdout acceptance case."""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import sys
import tempfile
import threading
import time

TESTS = Path(__file__).resolve().parent
sys.path.insert(0, str(TESTS))

from lms_pipeline import (  # noqa: E402
    HttpFixture,
    Server,
    audg,
    check,
    create_impulse,
    fir_element,
    lms_mac,
    read_client,
    runtime_document,
    strm_quit,
    strm_start,
    wait_until,
)


class OutputCapture:
    """What the player writes to stdout: its length and, by index, the frames that are not
    silence. An open output writes silence for as long as it runs, as fast as it is read."""

    def __init__(self) -> None:
        self.length = 0
        self.frame_count = 0
        self.pending = b""
        self.frames: list[tuple[int, bytes]] = []
        self.lock = threading.Lock()

    def append(self, chunk: bytes) -> None:
        with self.lock:
            data = self.pending + chunk
            whole = len(data) - len(data) % 8
            if any(data[:whole]):
                for offset in range(0, whole, 8):
                    frame = data[offset : offset + 8]
                    if any(frame):
                        self.frames.append((self.frame_count + offset // 8, frame))
            self.pending = data[whole:]
            self.length += len(chunk)
            self.frame_count += whole // 8

    def __len__(self) -> int:
        with self.lock:
            return self.length


def spawn_player(binary: Path, port: int, state: Path) -> subprocess.Popen[bytes]:
    """Starts LuxPlayer in middleware mode on the HTTP port of the server, with PCM on stdout once the
    server configures it, and a state directory of its own: its id lives under XDG_STATE_HOME on
    Linux and FreeBSD, and under HOME on macOS."""
    state.mkdir()
    environment = dict(os.environ, HOME=str(state), XDG_STATE_HOME=str(state))
    argv = [str(binary), "--middleware", f"127.0.0.1:{port}", "--stdout"]
    return subprocess.Popen(argv, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=environment)


def output_config(rates_hz: list[int]) -> dict[str, object]:
    """The output configuration of the player: stdout with software volume at `rates_hz`."""
    return {
        "device": {"backend": "stdout", "id": None},
        "volume": "software",
        "mixer": None,
        "dsd": None,
        "access": "shared",
        "max_rate_hz": None,
        "rates_hz": rates_hz,
        "output_buffer_kib": None,
        "device_buffer": None,
        "device_period": None,
        "pcm_sample": None,
        "io": None,
        "alsa_double_open": False,
        "alsa_pcm_bridge": False,
        "realtime_priority": None,
        "rate_change_delay_ms": 0,
        "dsd_switch_delay_ms": 0,
        "idle_close_seconds": None,
    }


def configure_player(server: Server, player_id: str, rates_hz: list[int]) -> float:
    """Saves the output configuration of the player and waits for it to be active: returns the
    seconds from the request to the active state."""
    started = time.monotonic()
    status, body, _ = server.request(
        "PUT",
        f"/api/players/{player_id}/output-config",
        {"name": "E2E player", "config": output_config(rates_hz)},
    )
    check(status == 200, (status, body))
    view = json.loads(body)
    check(view["name"] == "E2E player" and view["config"]["rates_hz"] == rates_hz and view["issues"] == [], view)

    def active() -> bool:
        # A player configured for the first time opens a new session, and is off the list until then
        return {item["id"]: item for item in server.players()}.get(player_id, {}).get("state") == "active"

    wait_until(active, 10, "player did not become active after its configuration")
    return time.monotonic() - started


def stop_player(player: subprocess.Popen[bytes], stdout_thread: threading.Thread | None) -> None:
    if player.poll() is None:
        player.send_signal(signal.SIGTERM)
        try:
            player.wait(timeout=5)
        except subprocess.TimeoutExpired:
            player.kill()
            player.wait(timeout=5)
    if stdout_thread is not None:
        stdout_thread.join(timeout=2)


def source_pcm(frame_count: int = 8192) -> bytes:
    frame = (0x01000000).to_bytes(4, "little", signed=True) + (-0x02000000).to_bytes(
        4, "little", signed=True
    )
    return frame * frame_count


def golden_pcm(frame_count: int = 8192) -> bytes:
    frame = (0x00800000).to_bytes(4, "little", signed=True) + (-0x01000000).to_bytes(
        4, "little", signed=True
    )
    return frame * frame_count


def stdout_diagnostics(output: OutputCapture, expected_frame: bytes) -> dict[str, object]:
    golden = [index for index, frame in output.frames if frame == expected_frame]
    golden_runs: list[tuple[int, int]] = []
    for index in golden:
        if golden_runs and index == golden_runs[-1][1] + 1:
            golden_runs[-1] = (golden_runs[-1][0], index)
        else:
            golden_runs.append((index, index))
    return {
        "length": output.length,
        "trailing_bytes": len(output.pending),
        "golden_frame_count": len(golden),
        "golden_runs": golden_runs[:32],
        "unexpected_frame_positions": [
            index for index, frame in output.frames if frame != expected_frame
        ][:32],
        "zero_frame_count": output.frame_count - len(output.frames),
    }


def drain_stdout_until_golden(
    player, output: OutputCapture, expected_size: int, ready: threading.Event
) -> threading.Thread:
    def drain() -> None:
        check(player.stdout is not None, "player stdout pipe missing")
        while chunk := os.read(player.stdout.fileno(), 65536):
            output.append(chunk)
            if len(output) >= expected_size:
                ready.set()

    thread = threading.Thread(target=drain, daemon=True)
    thread.start()
    return thread


def player_logs(server: Server, player_id: str, after: int) -> list[dict[str, object]]:
    status, body, _ = server.request("GET", f"/api/players/{player_id}/logs?after={after}")
    check(status == 200, (status, body))
    reply = json.loads(body)
    lines = reply["lines"]
    sequences = [int(line["sequence"]) for line in lines]
    check(all(sequence > after for sequence in sequences), (after, reply))
    check(sequences == sorted(set(sequences)), reply)
    check(not sequences or sequences[-1] <= int(reply["latest_sequence"]), reply)
    for line in lines:
        print(f"player log #{line['sequence']} {line['level']} {line['component']}: {line['message']}")
    return lines


def run_case(root: Path, server_binary: Path, player_binary: Path, sox: Path) -> None:
    source = source_pcm()
    expected = golden_pcm()
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player = None
    player_closed = False
    stdout_thread: threading.Thread | None = None
    output = OutputCapture()
    golden_ready = threading.Event()
    lms: socket.socket | None = None
    http = HttpFixture(source)
    http_thread: threading.Thread | None = None
    started = time.monotonic()
    with tempfile.TemporaryDirectory(prefix="luxdsp-server-player-e2e-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            player = spawn_player(player_binary, server.http_port, Path(temporary) / "player")
            stdout_thread = drain_stdout_until_golden(player, output, len(expected), golden_ready)
            listed = server.wait_players(1)[0]
            player_id = str(listed["id"])
            check(listed["state"] == "to_activate" and listed["name"] is None and listed["capabilities"] is None, listed)
            # A player LuxDSP has not configured stays away from the music server
            lms_listener.settimeout(1)
            try:
                lms_listener.accept()
                raise AssertionError("the music server got a player to activate")
            except socket.timeout:
                pass
            activation = configure_player(server, player_id, [48_000])
            print(f"activation took {activation:.2f} s")
            lms_listener.settimeout(10)
            lms, _ = lms_listener.accept()
            # A one-tap unit FIR runs the real FIR bank without changing the
            # constant golden frame that the stdout check relies on.
            impulse = create_impulse(server, "server-unit", 48_000, b"1\n")
            document = runtime_document(
                [fir_element(impulse["id"]), {"type": "gain", "channels": "all", "gain_db": -6.020599913279624}],
                "Server player",
            )
            status, body, _ = server.request("POST", "/api/profiles", document)
            check(status == 201, (status, body))
            status, body, _ = server.request(
                "PUT", f"/api/players/{player_id}/profile", {"profile_id": json.loads(body)["id"]}
            )
            check(status in (200, 204), (status, body))
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO", (opcode, payload[:32]))
            check(payload[2:8] == lms_mac(player_id), payload[2:8].hex())
            check(b"pcm" in payload, "real middleware player omitted PCM capability")

            status, body, _ = server.request(
                "PUT", f"/api/players/{player_id}/log-level", {"level": "info"}
            )
            check(status == 200, (status, body))
            check(json.loads(body) == {"player_id": player_id, "level": "info"}, body)
            # The player hands its lines to the journal from its log thread.
            idle_lines = player_logs(server, player_id, 0)
            deadline = time.monotonic() + 5
            while not idle_lines and time.monotonic() < deadline:
                time.sleep(0.05)
                idle_lines = player_logs(server, player_id, 0)
            check(
                any(line["message"] == "log level set to Info" for line in idle_lines),
                idle_lines,
            )
            last_sequence = int(idle_lines[-1]["sequence"])
            epoch_lines: list[dict[str, object]] = []

            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            # The volume of a new output is 0 until LMS is set to another level than the one it held.
            lms.sendall(audg(256, 256))
            time.sleep(1.2)
            lms.sendall(audg(65_536, 65_536))
            time.sleep(1.2)
            lms.sendall(strm_start(http.port, b"p3421"))
            events: list[bytes] = []
            eof_deadline = time.monotonic() + 30
            while time.monotonic() < eof_deadline and events.count(b"STMu") < 1:
                try:
                    opcode, payload = read_client(lms)
                except socket.timeout:
                    continue
                if opcode == b"STAT":
                    events.append(payload[:4])
                    if payload[:4] == b"STMs":
                        epoch_lines = player_logs(server, player_id, last_sequence)
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(f"server disconnected before EOF: {payload!r}")
            check(golden_ready.is_set(), (len(output), len(expected), events))
            wait_deadline = time.monotonic() + 5
            while not any(str(line["message"]).startswith("new track: epoch") for line in epoch_lines) and time.monotonic() < wait_deadline:
                time.sleep(0.1)
                epoch_lines = player_logs(server, player_id, last_sequence)
            check(
                any(str(line["message"]).startswith("new track: epoch") for line in epoch_lines),
                epoch_lines,
            )
            last_sequence = int(epoch_lines[-1]["sequence"])
            check(http_thread is not None and not http_thread.is_alive(), "HTTP source did not reach EOF")
            check(b"STMc" in events and b"STMs" in events and b"STMd" in events, events)
            check(events.count(b"STMu") == 1, events)
            check(http.error is None, repr(http.error))

            def registry_ended() -> bool:
                players = {item["id"]: item for item in server.players()}
                playback = players.get(player_id, {}).get("playback")
                return isinstance(playback, dict) and playback.get("state") == "ended"

            wait_until(registry_ended, 10, "registry did not report Ended after STMu")
            ended = {item["id"]: item for item in server.players()}[player_id]["playback"]
            check(ended["position"] == str(len(expected) // 8), ended)
            check(ended["position_quality"] == "estimated", ended)

            quit_started = time.monotonic()
            lms.sendall(strm_quit())
            quit_deadline = quit_started + 10
            while time.monotonic() < quit_deadline:
                try:
                    opcode, _ = read_client(lms)
                except (AssertionError, ConnectionResetError):
                    break
                except socket.timeout:
                    break
                if opcode == b"DSCO":
                    break
            def registry_stopped() -> bool:
                players = {item["id"]: item for item in server.players()}
                playback = players.get(player_id, {}).get("playback")
                return not isinstance(playback, dict) or playback.get("state") in {"idle", "ended"}

            wait_until(registry_stopped, 10, "registry did not report stopped playback")
            final_lines = player_logs(server, player_id, 0)
            wait_deadline = time.monotonic() + 5
            while not any(str(line["message"]).endswith("finished") for line in final_lines) and time.monotonic() < wait_deadline:
                time.sleep(0.1)
                final_lines = player_logs(server, player_id, 0)
            check(
                any(str(line["message"]).endswith("finished") for line in final_lines),
                final_lines,
            )
            check(time.monotonic() - quit_started < 10, "server Stop exceeded bound")
            # A changed configuration takes the player away from the music server until it applies it
            reconfiguration = configure_player(server, player_id, [48_000, 96_000])
            print(f"reconfiguration took {reconfiguration:.2f} s")
            check(reconfiguration < 10, f"reconfiguration took {reconfiguration:.2f} s")
            stop_player(player, stdout_thread)
            player_closed = True
            check(stdout_thread is None or not stdout_thread.is_alive(), "stdout reader did not join")
            check(len(output) >= len(expected), (len(output), len(expected)))
            diagnostics = stdout_diagnostics(output, expected[:8])
            check(
                not output.pending
                and diagnostics["golden_frame_count"] == len(expected) // 8
                and not diagnostics["unexpected_frame_positions"],
                diagnostics,
            )
            check(time.monotonic() - started < 30, "server EOF exceeded bound")
            print("PASS real server + LuxPlayer middleware stdout exact PCM/HELO/EOF/Stop/logs")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            stderr = ""
            if player is not None and player.poll() is not None and player.stderr is not None:
                stderr = player.stderr.read().decode(errors="replace")
            raise AssertionError(
                f"server/player e2e failed: {error}; events={events if 'events' in locals() else None!r}; "
                f"stdout_bytes={len(output)}; player_exit={player.poll() if player else None}; "
                f"player_stderr={stderr[-4000:]!r}; server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http.close()
            if http_thread is not None:
                http_thread.join(timeout=5)
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            lms_listener.close()
            if player is not None and not player_closed:
                stop_player(player, stdout_thread)
            if server is not None:
                server.stop()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=TESTS.parents[1])
    parser.add_argument("--server", type=Path)
    parser.add_argument("--player", type=Path, required=True, help="LuxPlayer executable")
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    root = args.cwd.resolve()
    server_binary = (args.server or root / "publish/luxdsp").resolve()
    check(server_binary.is_file() and server_binary.stat().st_mode & 0o111, server_binary)
    check(args.player.is_file() and args.player.stat().st_mode & 0o111, args.player)
    check(args.sox.is_file() and args.sox.stat().st_mode & 0o111, args.sox)
    run_case(root, server_binary, args.player.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
