#!/usr/bin/env python3
"""Black-box checks for the real player transport listeners.

The fixture uses only loopback TCP and the Python standard library. It sends
the wire handshake without a player engine and observes the server process,
API presence, cleanup and reconnect behavior.
"""

from __future__ import annotations

import argparse
import http.client
import json
import os
from pathlib import Path
import secrets
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import time
from typing import Any

from lms_pipeline import lms_settings
from live_hub import HubConnection


MAGIC = b"LUXH"
CONTROL = 1
AUDIO = 2
HEADER = struct.Struct(">4sHI")
# The protocol version of the server under test.
PROTOCOL_VERSION = 1
PCM_FORMAT = {
    "format": "pcm",
    "sample_type": "signed_integer",
    "valid_bits": 32,
    "slot_bits": 32,
    "endianness": "little",
    "sample_rate_hz": 48_000,
    "channels": 2,
}


def check(condition: bool, message: str) -> None:
    if not condition:
        raise AssertionError(message)


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def frame(kind: int, body: bytes) -> bytes:
    return HEADER.pack(MAGIC, kind, len(body)) + body


def control(message: dict[str, Any]) -> bytes:
    return frame(CONTROL, json.dumps(message, separators=(",", ":")).encode("utf-8"))


def hello(player_id: str, protocol_version: int | None = PROTOCOL_VERSION, os_name: str = "linux", extra: dict[str, Any] | None = None) -> bytes:
    """The Hello of the fixture; without protocol_version when it is None, with the fields of extra added."""
    message: dict[str, Any] = {
        "type": "hello",
        "player_id": player_id,
        "name": "Transport fixture",
        "info": {
            "version": {"version": "0.1.0"},
            "platform": {"os": os_name, "os_version": None, "arch": "x86_64", "host_name": None},
            "options": {
                "dsd": None,
                "rates_hz": None,
                "pcm_sample": None,
                "access": "shared",
                "volume": "software",
                "follows_server": True,
                "mixer": None,
                "output_buffer_bytes": 3528000,
                "device_buffer": None,
                "device_period": None,
                "io": None,
                "realtime_priority": None,
                "rate_change_delay_ms": 0,
                "dsd_switch_delay_ms": 0,
            },
            "device": {
                "backend": "stdout",
                "id": "transport-device",
                "name": None,
                "capabilities": None,
                "query_error": None,
                "applied": None,
            },
        },
        "capabilities": {"formats": [PCM_FORMAT], "max_audio_payload": 16 * 1024},
        "player_jiffies": 100,
    }
    if protocol_version is not None:
        message["protocol_version"] = protocol_version
    message.update(extra or {})
    return control(message)


def recv_exact(sock: socket.socket, length: int) -> bytes:
    chunks: list[bytes] = []
    remaining = length
    while remaining:
        chunk = sock.recv(remaining)
        if not chunk:
            raise AssertionError(f"socket EOF with {remaining} bytes pending")
        chunks.append(chunk)
        remaining -= len(chunk)
    return b"".join(chunks)


def recv_frame(sock: socket.socket) -> tuple[int, bytes]:
    header = recv_exact(sock, HEADER.size)
    magic, kind, length = HEADER.unpack(header)
    check(magic == MAGIC, f"unexpected response magic: {magic!r}")
    return kind, recv_exact(sock, length)


def recv_control_type(sock: socket.socket, expected: str) -> dict[str, Any]:
    deadline = time.monotonic() + 5
    while time.monotonic() < deadline:
        kind, body = recv_frame(sock)
        check(kind == CONTROL, f"expected control response, got kind {kind}")
        message = json.loads(body.decode("utf-8"))
        if message.get("type") == expected:
            return message
        check(message.get("type") in ("heartbeat", "server_volume"), f"unexpected response: {message!r}")
    raise AssertionError(f"did not receive control message {expected}")


class Server:
    def __init__(
        self,
        root: Path,
        binary: Path,
        data_dir: Path,
        password: str,
        artifacts_dir: Path | None = None,
    ) -> None:
        self.root = root
        self.binary = binary
        self.data_dir = data_dir
        self.http_port = free_port()
        self.control_port = free_port()
        self.audio_port = free_port()
        self.password = password
        self.artifacts_dir = artifacts_dir
        self.events: list[dict[str, Any]] = []
        self.log_path = data_dir / "player-transport.log"
        self.log = self.log_path.open("w", encoding="utf-8")
        env = os.environ.copy()
        env.update(
            {
                "LUXDSP_ADMIN_PASSWORD": password,
                "LUXDSP_BIND": f"127.0.0.1:{self.http_port}",
                "LUXDSP_PLAYER_CONTROL_BIND": f"127.0.0.1:{self.control_port}",
                "LUXDSP_PLAYER_AUDIO_BIND": f"127.0.0.1:{self.audio_port}",
                "LUXDSP_PLAYER_HEARTBEAT_INTERVAL_MS": "250",
                # Longer than every handshake and cleanup assertion: the
                # fixture has no player clock to keep the session alive.
                "LUXDSP_PLAYER_TIMEOUT_MS": "30000",
                "LUXDSP_DATA_DIR": str(data_dir),
                "LUXDSP_SOX_PATH": "/bin/false",
                "LUXDSP_LOG_LEVEL": "info",
            }
        )
        self.process = subprocess.Popen(
            [str(binary)],
            cwd=root,
            env=env,
            stdout=self.log,
            stderr=subprocess.STDOUT,
        )
        try:
            self.cookie, self.csrf = self._wait_ready_and_login()
            # A port where no LMS listens, so the server never reaches a real one.
            status, body, _ = self._request("GET", "/api/settings")
            check(status == 200, f"settings read failed: {status}, {body!r}")
            settings = lms_settings(json.loads(body), free_port())
            if settings is not None:
                status, body, _ = self._request("PUT", "/api/settings", settings)
                check(status == 200, f"settings save failed: {status}, {body!r}")
        except BaseException:
            # The caller only stops a server it received.
            self.stop()
            raise

    def record_event(self, event: str, **fields: Any) -> None:
        """Record fixture-only wire milestones without admin credentials."""
        self.events.append({"event": event, **fields})

    def _persist_artifacts(self, log: str) -> None:
        if self.artifacts_dir is None:
            return
        self.artifacts_dir.mkdir(parents=True, exist_ok=True)
        (self.artifacts_dir / "player-transport.log").write_text(log, encoding="utf-8")
        events = "".join(json.dumps(event, sort_keys=True) + "\n" for event in self.events)
        (self.artifacts_dir / "player-transport-events.jsonl").write_text(events, encoding="utf-8")

    def _request(self, method: str, path: str, body: Any | None = None) -> tuple[int, bytes, dict[str, str]]:
        connection = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3)
        headers = {"Accept": "application/json"}
        payload: bytes | None = None
        if body is not None:
            payload = json.dumps(body, separators=(",", ":")).encode("utf-8")
            headers["Content-Type"] = "application/json"
        cookie = getattr(self, "cookie", None)
        csrf = getattr(self, "csrf", None)
        if cookie:
            headers["Cookie"] = cookie
        if csrf:
            headers["X-CSRF-Token"] = csrf
        try:
            connection.request(method, path, body=payload, headers=headers)
            response = connection.getresponse()
            return response.status, response.read(), {key.lower(): value for key, value in response.getheaders()}
        finally:
            connection.close()

    def _wait_ready_and_login(self) -> tuple[str, str]:
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                raise AssertionError(self.log_path.read_text(encoding="utf-8", errors="replace"))
            try:
                status, body, _ = self._request("GET", "/api/health")
                if status == 200 and json.loads(body)["audio_ready"] is False and json.loads(body)["audio_problems"]:
                    break
            except OSError:
                pass
            time.sleep(0.05)
        else:
            raise AssertionError("server health endpoint did not become ready")
        status, body, headers = self._request("POST", "/api/auth/login", {"password": "not-used"})
        # A wrong password is refused; the right one is the value passed in
        # the server environment.
        check(status == 403, f"unexpected probe login response: {status}, {body!r}")
        status, body, headers = self._request("POST", "/api/auth/login", {"password": self.password})
        check(status == 200, f"login failed: {status}, {body!r}")
        payload = json.loads(body)
        cookie_header = headers.get("set-cookie", "")
        cookie = cookie_header.split(";", 1)[0]
        check(cookie.startswith("luxhpa_session="), f"session cookie missing: {cookie_header!r}")
        return cookie, str(payload["csrf_token"])

    def players(self) -> list[dict[str, Any]]:
        status, body, _ = self._request("GET", "/api/players")
        check(status == 200, f"players endpoint failed: {status}, {body!r}")
        value = json.loads(body)
        check(isinstance(value, list), f"players response is not a list: {value!r}")
        return value

    def wait_players(self, expected: int) -> list[dict[str, Any]]:
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            players = self.players()
            if len(players) == expected:
                return players
            time.sleep(0.03)
        current = self.players()
        log = self.log_path.read_text(encoding="utf-8", errors="replace")
        raise AssertionError(
            f"expected {expected} players, got {current!r}; server_log_tail={log[-2000:]!r}"
        )

    def stop(self) -> str:
        if self.process.poll() is None:
            self.process.send_signal(signal.SIGTERM)
            try:
                self.process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(timeout=5)
        self.log.close()
        log = self.log_path.read_text(encoding="utf-8", errors="replace")
        self._persist_artifacts(log)
        return log


def connect_player(server: Server, player_id: str) -> tuple[socket.socket, socket.socket]:
    control_socket = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
    server.record_event("control_connected", player_id=player_id)
    control_socket.sendall(hello(player_id))
    welcome = recv_control_type(control_socket, "welcome")
    server.record_event(
        "welcome_received",
        player_id=player_id,
        session_len=len(str(welcome["session"])),
        session_prefix=str(welcome["session"])[:8],
        audio_token_len=len(str(welcome["audio_token"])),
        audio_token_prefix=str(welcome["audio_token"])[:8],
    )
    check(welcome["audio_port"] == server.audio_port, f"server advertised wrong audio port: {welcome!r}")

    audio_socket = socket.create_connection(("127.0.0.1", server.audio_port), timeout=3)
    server.record_event("audio_connected", player_id=player_id)
    audio_socket.sendall(
        control(
            {
                "type": "attach_audio",
                "session": welcome["session"],
                "audio_token": welcome["audio_token"],
            }
        )
    )
    server.record_event(
        "attach_audio_sent",
        player_id=player_id,
        session_len=len(str(welcome["session"])),
        session_prefix=str(welcome["session"])[:8],
        audio_token_len=len(str(welcome["audio_token"])),
        audio_token_prefix=str(welcome["audio_token"])[:8],
    )
    recv_control_type(audio_socket, "audio_attached")
    server.record_event("audio_attached_received", player_id=player_id)
    recv_control_type(control_socket, "session_ready")
    server.record_event("session_ready_received", player_id=player_id)
    players = server.wait_players(1)
    presence = players[0]
    check(presence["id"] == player_id, f"wrong presence id: {presence!r}")
    check(presence["name"] == "Transport fixture", f"wrong presence name: {presence!r}")
    server.record_event("api_visible", player_id=player_id)
    check(presence["info"]["device"]["id"] == "transport-device", f"presence did not preserve info: {presence!r}")
    check(presence["addresses"]["control"] == "127.0.0.1", f"presence did not record the address: {presence!r}")
    return control_socket, audio_socket


def close_pair(control_socket: socket.socket, audio_socket: socket.socket) -> None:
    for sock in (control_socket, audio_socket):
        try:
            sock.close()
        except OSError:
            pass


def reconnect_and_close(server: Server, player_id: str) -> None:
    control_socket, audio_socket = connect_player(server, player_id)
    close_pair(control_socket, audio_socket)
    server.wait_players(0)


def run_control_only_case(server: Server, player_id: str) -> None:
    """Prove that one pending Hello stays alive until the audio attach."""
    control_socket = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
    server.record_event(
        "control_only_connected",
        player_id=player_id,
        peer_port=control_socket.getsockname()[1],
    )
    try:
        control_socket.sendall(hello(player_id))
        welcome = recv_control_type(control_socket, "welcome")
        server.record_event(
            "control_only_welcome",
            player_id=player_id,
            session_len=len(str(welcome["session"])),
            session_prefix=str(welcome["session"])[:8],
            audio_token_len=len(str(welcome["audio_token"])),
            audio_token_prefix=str(welcome["audio_token"])[:8],
        )
        server.wait_players(0)
        recv_control_type(control_socket, "heartbeat")
        server.record_event("control_only_heartbeat", player_id=player_id)
    finally:
        close_pair(control_socket, control_socket)
    server.wait_players(0)


def run_delayed_attach_fragment_case(server: Server, player_id: str) -> None:
    """Keep one pending Hello across ticks, then fragment an active frame."""
    control_socket = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
    audio_socket: socket.socket | None = None
    try:
        control_socket.sendall(hello(player_id))
        welcome = recv_control_type(control_socket, "welcome")
        server.record_event("delayed_welcome_received", player_id=player_id)
        for index in range(3):
            heartbeat = recv_control_type(control_socket, "heartbeat")
            check(heartbeat["session"] == welcome["session"], f"pending heartbeat session mismatch: {heartbeat!r}")
            control_socket.sendall(control(heartbeat))
            server.record_event("pending_heartbeat_echoed", player_id=player_id, ordinal=index + 1)
            time.sleep(0.35)

        audio_socket = socket.create_connection(("127.0.0.1", server.audio_port), timeout=3)
        audio_socket.sendall(
            control(
                {
                    "type": "attach_audio",
                    "session": welcome["session"],
                    "audio_token": welcome["audio_token"],
                }
            )
        )
        recv_control_type(audio_socket, "audio_attached")
        recv_control_type(control_socket, "session_ready")
        server.wait_players(1)

        heartbeat_frame = control(
            {"type": "heartbeat", "session": welcome["session"], "nonce": "99"}
        )
        control_socket.sendall(heartbeat_frame[:6])
        time.sleep(0.4)
        control_socket.sendall(heartbeat_frame[6:])
        for index in range(3):
            heartbeat = recv_control_type(control_socket, "heartbeat")
            control_socket.sendall(control(heartbeat))
            server.record_event("active_heartbeat_echoed", player_id=player_id, ordinal=index + 1)
        close_pair(control_socket, audio_socket)
        server.wait_players(0)
    finally:
        close_pair(control_socket, audio_socket or control_socket)


def run_real_player_case(server: Server, player_binary: Path) -> None:
    player = subprocess.Popen(
        [
            str(player_binary),
            "--middleware",
            f"127.0.0.1:{server.control_port}",
            "--player-id",
            "real-stdout-player",
            "--output",
            "-",
            "--rates",
            "48000",
        ],
        cwd=server.root,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    )
    try:
        players = server.wait_players(1)
        presence = players[0]
        check(presence["id"] == "real-stdout-player", f"real player presence mismatch: {presence!r}")
        device = presence["info"]["device"]
        check(device["backend"] == "stdout" and device["id"] == "-", f"real stdout metadata mismatch: {presence!r}")
        player.send_signal(signal.SIGTERM)
        player.wait(timeout=5)
        server.wait_players(0)
    except Exception as error:
        if player.poll() is None:
            player.send_signal(signal.SIGTERM)
            try:
                player.wait(timeout=2)
            except subprocess.TimeoutExpired:
                player.kill()
                player.wait(timeout=5)
        stderr = player.stderr.read().decode("utf-8", errors="replace") if player.stderr else ""
        raise AssertionError(f"real player integration failed: {error}; player_stderr={stderr!r}") from error
    finally:
        if player.poll() is None:
            player.kill()
            player.wait(timeout=5)


def expected_version_reason(player_version: int | None, program: str) -> str:
    side = "LuxDSP" if player_version is not None and player_version > PROTOCOL_VERSION else program
    shown = "none" if player_version is None else str(player_version)
    return f"Update {side}: {program} protocol version {shown}, LuxDSP protocol version {PROTOCOL_VERSION}"


def run_protocol_version_case(server: Server, player_id: str) -> None:
    """A Hello of another protocol version, or without one, is refused with the side to update and both versions,
    whatever fields it adds; the same reason reaches the log and the refused players of the live state, until the
    player connects with the version of the server. An Android player is LuxDroid."""
    hub = HubConnection(server.http_port, server.cookie)
    try:
        future = {"future_field": {"nested": [1, None]}}
        cases = (
            (f"{player_id}-newer", PROTOCOL_VERSION + 1, "linux", future, "server", "LuxPlayer"),
            (f"{player_id}-phone", None, "android", None, "app", "LuxDroid"),
            (player_id, None, "linux", future, "player", "LuxPlayer"),
        )
        for refused_id, version, os_name, extra, update, program in cases:
            refused = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
            refused.sendall(hello(refused_id, version, os_name, extra))
            reject = recv_control_type(refused, "reject")
            close_pair(refused, refused)
            reason = expected_version_reason(version, program)
            check(reject == {"type": "reject", "code": "protocol_version_mismatch", "message": reason}, f"version reject mismatch: {reject!r}")
            server.record_event("protocol_version_rejected", player_id=refused_id, update=update)

            deadline = time.monotonic() + 5
            while reason not in server.log_path.read_text(encoding="utf-8", errors="replace"):
                check(time.monotonic() < deadline, f"server log lacks the version reason {reason!r}")
                time.sleep(0.03)
            check(
                f"player rejected for its protocol version player_id={refused_id} reason={reason}"
                in server.log_path.read_text(encoding="utf-8", errors="replace"),
                "server log line of the version refusal mismatch",
            )

            listed = [entry for entry in hub.snapshot()["snapshot"]["rejected_players"] if entry["id"] == refused_id]
            check(
                listed
                == [
                    {
                        "id": refused_id,
                        "name": "Transport fixture",
                        "version": "0.1.0",
                        "player_protocol_version": version,
                        "server_protocol_version": PROTOCOL_VERSION,
                        "update": update,
                        "reason": reason,
                    }
                ],
                f"refused player missing from the live state: {listed!r}",
            )
        # A Hello of the version of the server is held to its contract
        invalid = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
        invalid.sendall(hello(f"{player_id}-invalid", PROTOCOL_VERSION, extra=future))
        reject = recv_control_type(invalid, "reject")
        close_pair(invalid, invalid)
        check(reject["code"] == "protocol_violation", f"unknown field of the current version not refused: {reject!r}")
        server.wait_players(0)

        # The same id with the version of the server plays as before and leaves the refused players
        control_socket, audio_socket = connect_player(server, player_id)
        server.wait_players(1)
        rejected = [entry["id"] for entry in hub.snapshot()["snapshot"]["rejected_players"]]
        check(rejected == [f"{player_id}-phone", f"{player_id}-newer"], f"connected player still listed as refused: {rejected!r}")
        close_pair(control_socket, audio_socket)
        server.wait_players(0)
    finally:
        hub.close()


def main() -> None:
    parser = argparse.ArgumentParser(description="Run independent player transport checks.")
    parser.add_argument("--cwd", type=Path, help="repository root")
    parser.add_argument("--server", type=Path, help="path to luxdsp")
    parser.add_argument("--player", type=Path, help="optional real LuxPlayer binary")
    parser.add_argument(
        "--control-only",
        action="store_true",
        help="isolate pending control Hello/Welcome/heartbeat before audio attach",
    )
    parser.add_argument(
        "--delayed-attach-fragment",
        action="store_true",
        help="keep a pending session across ticks, then fragment an active heartbeat frame",
    )
    parser.add_argument(
        "--artifacts-dir",
        type=Path,
        help="persist server log and fixture wire events outside the temporary data directory",
    )
    args = parser.parse_args()
    # A stopped run still reaches the cleanup that stops the server.
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(128 + signal.SIGTERM))
    root = (args.cwd or Path(__file__).resolve().parents[2]).resolve()
    binary = (args.server or root / "publish/luxdsp").resolve()
    check(binary.is_file() and os.access(binary, os.X_OK), f"server binary not executable: {binary}")
    with tempfile.TemporaryDirectory(prefix="luxdsp-player-transport-") as temporary:
        data_dir = Path(temporary)
        password = secrets.token_urlsafe(24)
        server = Server(root, binary, data_dir, password, args.artifacts_dir)
        player_id = "transport-player"
        try:
            if args.control_only:
                run_control_only_case(server, player_id)
                print("PASS pending control heartbeat before audio attach")
                return
            if args.delayed_attach_fragment:
                run_delayed_attach_fragment_case(server, player_id)
                print("PASS delayed attach and fragmented active frame")
                return
            if args.player is not None:
                player_binary = (args.player if args.player.is_absolute() else root / args.player).resolve()
                check(player_binary.is_file() and os.access(player_binary, os.X_OK), f"player binary not executable: {player_binary}")
                run_real_player_case(server, player_binary)
            run_protocol_version_case(server, player_id)
            # The first control handshake reserves the id; a pending duplicate
            # is rejected and cannot replace it.
            pending_control = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
            server.record_event("pending_control_connected", player_id=player_id)
            pending_control.sendall(hello(player_id))
            recv_control_type(pending_control, "welcome")
            server.record_event("pending_welcome_received", player_id=player_id)
            duplicate = socket.create_connection(("127.0.0.1", server.control_port), timeout=3)
            server.record_event("duplicate_control_connected", player_id=player_id)
            duplicate.sendall(hello(player_id))
            reject = recv_control_type(duplicate, "reject")
            server.record_event("duplicate_rejected", player_id=player_id, code=reject.get("code"))
            check(reject["code"] == "duplicate_player_id", f"pending duplicate was accepted: {reject!r}")
            close_pair(duplicate, duplicate)
            # A pending player is not listed by the API, so the release of its
            # id shows only on its connection: the server closes it after the
            # release, once it reads the end of the player's stream.
            pending_control.shutdown(socket.SHUT_WR)
            try:
                while pending_control.recv(4096):
                    pass
            except ConnectionResetError:
                pass
            server.record_event("pending_closed_by_server", player_id=player_id)
            close_pair(pending_control, pending_control)
            server.wait_players(0)

            control_socket, audio_socket = connect_player(server, player_id)
            # Bad magic after SessionReady must tear down the generation.
            control_socket.sendall(HEADER.pack(b"NOPE", CONTROL, 0))
            server.record_event("malformed_magic_sent", player_id=player_id)
            server.wait_players(0)
            close_pair(control_socket, audio_socket)
            reconnect_and_close(server, player_id)

            control_socket, audio_socket = connect_player(server, player_id)
            # A well-framed but invalid audio body also tears down the active
            # generation.
            audio_socket.sendall(frame(AUDIO, bytes(44)))
            server.record_event("invalid_audio_sent", player_id=player_id)
            server.wait_players(0)
            close_pair(control_socket, audio_socket)
            reconnect_and_close(server, player_id)

            control_socket, audio_socket = connect_player(server, player_id)
            # A control frame truncated after SessionReady is a protocol error
            # and removes the player from the API.
            control_socket.sendall(HEADER.pack(MAGIC, CONTROL, 5) + b"{")
            server.record_event("truncated_control_sent", player_id=player_id)
            control_socket.shutdown(socket.SHUT_WR)
            server.wait_players(0)
            close_pair(control_socket, audio_socket)
            reconnect_and_close(server, player_id)

            control_socket, audio_socket = connect_player(server, player_id)
            # Audio EOF is covered separately from invalid audio bytes.
            audio_socket.shutdown(socket.SHUT_WR)
            server.record_event("audio_eof_sent", player_id=player_id)
            server.wait_players(0)
            close_pair(control_socket, audio_socket)
            server.wait_players(0)
        finally:
            log = server.stop()
        check("panic" not in log.lower(), f"server panic during player transport test: {log[-3000:]}")
        print(
            "PASS player transport: protocol version refusal, duplicate rejection, teardown on bad magic, invalid audio, "
            "truncated control and audio EOF, reconnect"
            + (", real LuxPlayer presence" if args.player is not None else "")
        )


if __name__ == "__main__":
    main()
