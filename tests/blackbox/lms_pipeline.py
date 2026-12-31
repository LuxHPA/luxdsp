#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Loopback LMS -> HTTP/SoX -> middleware pipeline acceptance fixture."""

from __future__ import annotations

import argparse
from contextlib import ExitStack, contextmanager
import errno
import hashlib
import http.client
import json
import math
import os
from pathlib import Path
import random
import signal
import socket
import sqlite3
import struct
import subprocess
import tempfile
import threading
import time
from typing import Any, Callable, Iterator

from websockets.exceptions import ConnectionClosed, ConnectionClosedOK
from websockets.sync.client import connect

MAGIC = b"LUXH"
CONTROL = 1
AUDIO = 2
# The protocol version of the server under test.
PROTOCOL_VERSION = 3
CONTROL_PATH = "/player/control"
AUDIO_PATH = "/player/audio"
HEADER = struct.Struct(">4sHI")
SLIM_HEADER = struct.Struct(">H")
BLOCK_BYTES = 16 * 1024
PCM = {
    "format": "pcm",
    "sample_type": "signed_integer",
    "valid_bits": 32,
    "slot_bits": 32,
    "endianness": "little",
    "sample_rate_hz": 48_000,
    "channels": 2,
}
OPUS = {"format": "opus", "sample_rate_hz": 48_000, "channels": 2}


def check(condition: bool, message: object) -> None:
    if not condition:
        raise AssertionError(message)


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


class PlayerSocket:
    """A connection of a fake player: a binary WebSocket to the HTTP port of the
    server, read as one byte stream with the calls of a socket. Each `sendall`
    is one WebSocket message. A WebSocket close reads as the end of the stream,
    a connection dropped without one as a reset."""

    def __init__(self, port: int, path: str, timeout: float = 5) -> None:
        # The connection lives in its context until `close`
        self.context = ExitStack()
        self.websocket = self.context.enter_context(connect(
            f"ws://127.0.0.1:{port}{path}",
            open_timeout=timeout,
            close_timeout=2,
            max_size=None,
            compression=None,
        ))
        self.timeout = timeout
        self.pending = bytearray()
        self.ended = False

    def settimeout(self, timeout: float) -> None:
        self.timeout = timeout

    def getsockname(self) -> Any:
        return self.websocket.local_address

    def sendall(self, data: bytes) -> None:
        try:
            self.websocket.send(bytes(data))
        except ConnectionClosed as error:
            raise BrokenPipeError(str(error)) from error

    def _receive(self, timeout: float | None) -> None:
        """Waits for the next message, or the end of the stream; TimeoutError when none comes in time."""
        try:
            message = self.websocket.recv(timeout)
        except ConnectionClosedOK:
            self.ended = True
            return
        except ConnectionClosed as error:
            self.ended = True
            raise ConnectionResetError(str(error)) from error
        check(isinstance(message, bytes), f"text message from the server: {message!r}")
        self.pending.extend(message)

    def readable(self, timeout: float) -> bool:
        """Whether bytes, or the end of the stream, are there to read within `timeout`."""
        if not self.pending and not self.ended:
            try:
                self._receive(timeout)
            except TimeoutError:
                return False
        return True

    def recv(self, length: int) -> bytes:
        if not self.pending and not self.ended:
            self._receive(self.timeout)
        chunk = bytes(self.pending[:length])
        del self.pending[:length]
        return chunk

    def close(self) -> None:
        self.context.close()


def lms_settings(settings: dict[str, Any], lms_port: int, max_pipelines: int | None = None) -> dict[str, Any] | None:
    """The first settings of a server with the LMS on loopback at `lms_port` as source and, when given, `max_pipelines`,
    as the admin UI saves them, or None when the settings were already saved."""
    if settings["revision"] != 1:
        return None
    return {
        **settings,
        "max_pipelines": settings["max_pipelines"] if max_pipelines is None else max_pipelines,
        "source": {
            "kind": "lms",
            "host": "127.0.0.1",
            "transport": {"kind": "slimproto", "port": lms_port},
            "control": {"port": 9000, "credentials": None},
        },
    }


def frame(kind: int, body: bytes) -> bytes:
    return HEADER.pack(MAGIC, kind, len(body)) + body


def control(message: dict[str, Any]) -> bytes:
    return frame(CONTROL, json.dumps(message, separators=(",", ":")).encode())


def dsd_format(bit_order: str = "msb_first") -> dict[str, Any]:
    return {
        "format": "dsd",
        "packing": "raw",
        "layout": "interleaved",
        "bit_rate_hz": 2_822_400,
        "channels": 2,
        "bit_order": bit_order,
    }


def volume_control(formats: list[dict[str, Any]]) -> str:
    """A fake player that takes DSD has hardware volume, which lets DSD reach it."""
    return "hardware" if any(format["format"] == "dsd" for format in formats) else "software"


def hello(player_id: str, formats: list[dict[str, Any]], backend: Any = "stdout") -> bytes:
    return control(
        {
            "type": "hello",
            "player_id": player_id,
            "config_source": "player",
            "name": "Fake player",
            "info": {
                "version": {"version": "0.1.0"},
                "platform": {"os": "linux", "os_version": None, "arch": "x86_64", "host_name": None},
                "options": {
                    "dsd": None,
                    "rates_hz": None,
                    "pcm_sample": None,
                    "access": "shared",
                    "volume": volume_control(formats),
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
                    "backend": backend,
                    "id": "test-device",
                    "name": None,
                    "capabilities": None,
                    "query_error": None,
                    "applied": None,
                },
            },
            "capabilities": {"formats": formats, "max_audio_payload": BLOCK_BYTES},
            "player_jiffies": jiffies(),
            "protocol_version": PROTOCOL_VERSION,
        }
    )


def jiffies() -> int:
    """The fake player clock: monotonic milliseconds, on 32 bits."""
    return int(time.monotonic() * 1000) & 0xFFFF_FFFF


def opened_output(transport: dict[str, Any], volume: str) -> dict[str, Any]:
    """What a fake device, like stdout, declares it opened for `transport`."""
    if transport["format"] == "dsd":
        device = {"format": "dsd", "transport": "native8", "bit_rate_hz": transport["bit_rate_hz"]}
    elif transport["format"] == "opus":
        device = {"format": "pcm", "sample_rate_hz": transport["sample_rate_hz"], "sample": "s32_le", "device_rate_hz": None}
    else:
        device = {
            "format": "pcm",
            "sample_rate_hz": transport["sample_rate_hz"],
            "sample": "s32_le",
            "device_rate_hz": None,
        }
    return {"format": device, "access": None, "volume": volume, "delay_us": None}


def read_exact(sock: socket.socket | PlayerSocket, length: int) -> bytes:
    result = bytearray()
    while len(result) < length:
        chunk = sock.recv(length - len(result))
        if not chunk:
            raise AssertionError(f"EOF after {len(result)}/{length} bytes")
        result.extend(chunk)
    return bytes(result)


def read_frame(sock: PlayerSocket) -> tuple[int, bytes]:
    magic, kind, length = HEADER.unpack(read_exact(sock, HEADER.size))
    check(magic == MAGIC, magic)
    return kind, read_exact(sock, length)


def read_control(sock: PlayerSocket, expected: str | None = None) -> dict[str, Any]:
    kind, body = read_frame(sock)
    check(kind == CONTROL, f"expected control, got {kind}")
    message = json.loads(body.decode())
    if expected is not None:
        check(message.get("type") == expected, message)
    return message


def read_control_expected(sock: PlayerSocket, expected: str) -> dict[str, Any]:
    while True:
        message = read_control(sock)
        if message.get("type") == "heartbeat":
            sock.sendall(control(message))
            continue
        if message.get("type") == "server_volume" and expected != "server_volume":
            continue
        check(message.get("type") == expected, message)
        return message


def slim_frame(opcode: bytes, payload: bytes = b"") -> bytes:
    body = opcode + payload
    return SLIM_HEADER.pack(len(body)) + body


def read_client(sock: socket.socket) -> tuple[bytes, bytes]:
    """Read server->LMS client frames emitted by slimproto::encode_client."""
    opcode = read_exact(sock, 4)
    length = struct.unpack(">I", read_exact(sock, 4))[0]
    return opcode, read_exact(sock, length)


def stat_event(payload: bytes) -> tuple[bytes, int]:
    """Return STAT event and elapsed milliseconds from the SlimProto payload."""
    check(len(payload) >= 47, payload)
    return payload[:4], int.from_bytes(payload[43:47], "big")


def lms_mac(player_id: str) -> bytes:
    digest = bytearray(hashlib.sha256(b"luxhpa-player-v1:" + player_id.encode()).digest()[:6])
    digest[0] = (digest[0] & 0xFE) | 0x02
    return bytes(digest)


def pcm_body(frame_count: int = 4096) -> bytes:
    return struct.pack("<ii", 0x01020304, -0x1020304) * frame_count


class Server:
    def __init__(
        self,
        root: Path,
        binary: Path,
        data_dir: Path,
        lms_port: int,
        sox: Path,
        *,
        extra_env: dict[str, str] | None = None,
        max_pipelines: int | None = None,
    ) -> None:
        self.root = root
        self.data_dir = data_dir
        self.http_port = free_port()
        self.log_path = data_dir / "lms-pipeline.log"
        self.log = self.log_path.open("w", encoding="utf-8")
        env = os.environ.copy()
        env.update(
            {
                "LUXDSP_BIND": f"127.0.0.1:{self.http_port}",
                "LUXDSP_SOX_PATH": str(sox),
                "LUXDSP_DATA_DIR": str(data_dir),
                "LUXDSP_PLAYER_HEARTBEAT_INTERVAL_MS": "250",
                "LUXDSP_PLAYER_TIMEOUT_MS": "30000",
                "LUXDSP_LOG_LEVEL": "debug",
            }
        )
        if extra_env:
            env.update(extra_env)
        self.process = subprocess.Popen(
            [str(binary)], cwd=root, env=env, stdout=self.log, stderr=subprocess.STDOUT
        )
        try:
            self.cookie, self.csrf = self._login()
            status, body, _ = self.request("GET", "/api/settings")
            check(status == 200, (status, body))
            settings = lms_settings(json.loads(body), lms_port, max_pipelines)
            if settings is not None:
                status, body, _ = self.request("PUT", "/api/settings", settings)
                check(status == 200, (status, body))
        except BaseException:
            # The caller only stops a server it received.
            self.stop()
            raise

    def request(self, method: str, path: str, body: Any | None = None) -> tuple[int, bytes, dict[str, str]]:
        connection = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3)
        headers = {"Accept": "application/json"}
        payload = None
        if body is not None:
            if isinstance(body, bytes):
                payload = body
                headers["Content-Type"] = "application/octet-stream"
            else:
                payload = json.dumps(body, separators=(",", ":")).encode()
                headers["Content-Type"] = "application/json"
        headers["Cookie"] = self.cookie if hasattr(self, "cookie") else ""
        headers["X-CSRF-Token"] = self.csrf if hasattr(self, "csrf") else ""
        try:
            connection.request(method, path, body=payload, headers=headers)
            response = connection.getresponse()
            return response.status, response.read(), {k.lower(): v for k, v in response.getheaders()}
        finally:
            connection.close()

    def _login(self) -> tuple[str, str]:
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                raise AssertionError(self.log_path.read_text(errors="replace"))
            try:
                status, body, _ = self.request("GET", "/api/health")
                if status == 200 and json.loads(body).get("status") == "ok":
                    break
            except OSError:
                pass
            time.sleep(0.05)
        else:
            raise AssertionError("server health did not become ready")
        status, body, headers = self.request("POST", "/api/auth/login", {"password": ""})
        check(status == 200, (status, body))
        return headers["set-cookie"].split(";", 1)[0], str(json.loads(body)["csrf_token"])

    def players(self) -> list[dict[str, Any]]:
        status, body, _ = self.request("GET", "/api/players")
        check(status == 200, (status, body))
        return json.loads(body)

    def wait_players(self, expected: int, timeout: float = 10) -> list[dict[str, Any]]:
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            players = self.players()
            if len(players) == expected:
                return players
            time.sleep(0.05)
        raise AssertionError(f"expected {expected} players, got {self.players()!r}")

    def stop(self) -> str:
        if self.process.poll() is None:
            self.process.send_signal(signal.SIGTERM)
            try:
                self.process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(timeout=5)
        self.log.close()
        return self.log_path.read_text(errors="replace")


class HttpFixture:
    def __init__(
        self,
        body: bytes,
        *,
        chunk_delay: float = 0.002,
        header_delay: float = 0.0,
    ) -> None:
        self.body = body
        self.chunk_delay = chunk_delay
        self.header_delay = header_delay
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.request = b""
        self.error: BaseException | None = None
        self.headers_sent_at: float | None = None

    @property
    def port(self) -> int:
        return int(self.listener.getsockname()[1])

    def serve(self) -> None:
        try:
            connection, _ = self.listener.accept()
            with connection:
                connection.settimeout(5)
                request = bytearray()
                while b"\r\n\r\n" not in request:
                    chunk = connection.recv(128)
                    if not chunk:
                        raise AssertionError("HTTP request ended before headers")
                    request.extend(chunk)
                self.request = bytes(request)
                header = (
                    b"HTTP/1.1 200 OK\r\nContent-Type: audio/pcm\r\n"
                    b"Transfer-Encoding: chunked\r\n\r\n"
                )
                if self.header_delay:
                    time.sleep(self.header_delay)
                connection.sendall(header[:9])
                time.sleep(0.02)
                connection.sendall(header[9:])
                self.headers_sent_at = time.monotonic()
                for offset in range(0, len(self.body), 2048):
                    chunk = self.body[offset : offset + 2048]
                    connection.sendall(f"{len(chunk):x}\r\n".encode())
                    connection.sendall(chunk[:17])
                    if self.chunk_delay:
                        time.sleep(self.chunk_delay)
                    connection.sendall(chunk[17:] + b"\r\n")
                connection.sendall(b"0\r\n\r\n")
        except BaseException as error:
            self.error = error

    def close(self) -> None:
        self.listener.close()


class HangingHttpFixture:
    """One valid chunk, then a body held open until the test stops it."""

    def __init__(self, body: bytes) -> None:
        self.body = body
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.request = b""
        self.error: BaseException | None = None
        self.connected = threading.Event()
        self.stop_event = threading.Event()
        self.connection: socket.socket | None = None

    @property
    def port(self) -> int:
        return int(self.listener.getsockname()[1])

    def serve(self) -> None:
        try:
            connection, _ = self.listener.accept()
            self.connection = connection
            with connection:
                connection.settimeout(5)
                request = bytearray()
                while b"\r\n\r\n" not in request:
                    chunk = connection.recv(128)
                    if not chunk:
                        raise AssertionError("HTTP request ended before headers")
                    request.extend(chunk)
                self.request = bytes(request)
                connection.sendall(
                    b"HTTP/1.1 200 OK\r\nContent-Type: audio/flac\r\n"
                    b"Transfer-Encoding: chunked\r\n\r\n"
                )
                connection.sendall(f"{len(self.body):x}\r\n".encode())
                connection.sendall(self.body + b"\r\n")
                self.connected.set()
                self.stop_event.wait(20)
        except BaseException as error:
            if not self.stop_event.is_set():
                self.error = error

    def close(self) -> None:
        self.stop_event.set()
        self.listener.close()
        if self.connection is not None:
            try:
                self.connection.close()
            except OSError:
                pass


class PartialHttpFixture:
    """Send only a valid prefix, then hold the encoded source open."""

    def __init__(self, body: bytes, prefix_bytes: int = 64) -> None:
        self.body = body
        self.prefix = body[:prefix_bytes]
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.request = b""
        self.error: BaseException | None = None
        self.connected = threading.Event()
        self.stop_event = threading.Event()
        self.connection: socket.socket | None = None

    @property
    def port(self) -> int:
        return int(self.listener.getsockname()[1])

    def serve(self) -> None:
        try:
            connection, _ = self.listener.accept()
            self.connection = connection
            with connection:
                connection.settimeout(5)
                request = bytearray()
                while b"\r\n\r\n" not in request:
                    chunk = connection.recv(128)
                    if not chunk:
                        raise AssertionError("HTTP request ended before headers")
                    request.extend(chunk)
                self.request = bytes(request)
                connection.sendall(
                    f"HTTP/1.1 200 OK\r\nContent-Type: audio/flac\r\nContent-Length: {len(self.body)}\r\n\r\n".encode()
                )
                connection.sendall(self.prefix)
                self.connected.set()
                self.stop_event.wait(20)
        except BaseException as error:
            if not self.stop_event.is_set():
                self.error = error

    def close(self) -> None:
        self.stop_event.set()
        self.listener.close()
        if self.connection is not None:
            try:
                self.connection.close()
            except OSError:
                pass


class FakePlayer:
    """A player that configures itself and otherwise behaves like LuxPlayer in middleware mode.

    Its output plays the accepted units at the epoch rate in real time. From
    `Start` it reports `PlaybackStatus` at every heartbeat interval, and at once
    on a state change, on the first played unit and when its buffer empties.
    With `buffer_seconds` it grants credit for that much audio ahead of its
    output; without, for everything it receives. `heard` holds the units each
    epoch had played when it was stopped or flushed.
    From the end-of-stream barrier it reports `draining`, also while it is paused,
    then `ended` once the output has drained, and nothing for the epoch after a
    terminal state.
    """

    def __init__(
        self,
        server: Server,
        player_id: str,
        expected_body: bytes,
        *,
        defer_attach: bool = False,
        formats: list[dict[str, Any]] | None = None,
        eos_targets: list[int] | None = None,
        report_audio_status: bool = False,
        audio_read_delay: float = 0.0,
        buffer_seconds: float | None = None,
        backend: Any = "stdout",
    ) -> None:
        self.server = server
        self.player_id = player_id
        self.expected_body = expected_body
        self.eos_targets = eos_targets or [len(expected_body)]
        self.eos_count = 0
        self.report_audio_status = report_audio_status
        self.audio_read_delay = audio_read_delay
        self.buffer_seconds = buffer_seconds
        self.granted = 0
        self.heard: dict[str, int] = {}
        self.control = PlayerSocket(server.http_port, CONTROL_PATH)
        self.formats = formats or [PCM]
        self.control.sendall(hello(player_id, self.formats, backend))
        welcome = read_control(self.control, "welcome")
        self.session = str(welcome["session"])
        self.token = str(welcome["audio_token"])
        self.heartbeat = int(welcome["heartbeat_interval_ms"]) / 1000
        self.audio: PlayerSocket | None = None
        self.send_lock = threading.Lock()
        self.received = bytearray()
        # Every audio block as (epoch, position, data).
        self.blocks: list[tuple[str, int, bytes]] = []
        self.messages: list[str] = []
        self.wire_messages: list[dict[str, Any]] = []
        # The server shows the path only while the player plays: here is
        # the one read right before each "ended".
        self.playing_paths: list[dict[str, Any] | None] = []
        self.sent_messages: list[str] = []
        self.error: BaseException | None = None
        self.stop_event = threading.Event()
        self.control_thread: threading.Thread | None = None
        self.audio_thread: threading.Thread | None = None
        # The output of the prepared epoch: `epoch` is None once it is stopped or flushed.
        self.output_lock = threading.RLock()
        self.epoch: str | None = None
        self.state = "buffering"
        self.unit_rate = 0
        self.unit_bytes = 1.0
        self.start_position = 0
        self.accepted_end = 0
        self.epoch_bytes = 0
        # The output played up to `played_base` when it last (re)started at `anchor`.
        self.played_base = 0
        self.anchor: float | None = None
        self.pending_end: tuple[str, int, int, float] | None = None
        self.last_report = 0.0
        self.last_state: str | None = None
        self.last_buffered: int | None = None
        self.reported_position = 0
        # The player keeps its position and its state to itself
        self.silent = False
        if defer_attach:
            return
        self.attach()

    def attach(self) -> None:
        self.audio = PlayerSocket(self.server.http_port, AUDIO_PATH)
        self.audio.sendall(
            control({"type": "attach_audio", "session": self.session, "audio_token": self.token})
        )
        check(read_control(self.audio, "audio_attached")["session"] == self.session, "AudioAttached")
        check(
            read_control_expected(self.control, "session_ready")["session"] == self.session,
            "SessionReady",
        )
        # The audio lane is silent while a full buffer plays
        self.audio.settimeout(5 + (self.buffer_seconds or 0))
        self.control.settimeout(5)
        self.control_thread = threading.Thread(target=self._control_loop, daemon=True)
        self.audio_thread = threading.Thread(target=self._audio_loop, daemon=True)
        self.control_thread.start()
        self.audio_thread.start()

    def _send(self, message: dict[str, Any]) -> None:
        self.sent_messages.append(str(message.get("type", "")))
        with self.send_lock:
            self.control.sendall(control(message))

    def report_volume(self, volume: int) -> None:
        """The application that owns the volume took `volume`, 0 to 100."""
        device = {"unit": "steps", "left": volume, "right": volume, "minimum": 0, "maximum": 100, "muted": False}
        self._send({"type": "device_volume_changed", "session": self.session, "neutral_volume": volume, "device": device})

    def _status(self, epoch: str, state: str, position: int, consumed: int, buffered: int = 0) -> None:
        with self.output_lock:
            self._send(
                {
                    "type": "playback_status",
                    "session": self.session,
                    "epoch": epoch,
                    "state": state,
                    "position": str(position),
                    "position_quality": "measured",
                    "buffered_units": str(buffered),
                    "total_consumed_bytes": str(consumed),
                    "underruns": "0",
                    "player_jiffies": jiffies(),
                    "observed_jiffies": jiffies(),
                }
            )
            if epoch == self.epoch:
                self.last_report = time.monotonic()
                self.last_state = state
                self.last_buffered = buffered
                self.reported_position = position

    def _played(self, now: float) -> int:
        """The units the output has played: it never passes what it accepted."""
        if self.anchor is None:
            return self.played_base
        return min(self.accepted_end, self.played_base + max(0, int((now - self.anchor) * self.unit_rate)))

    def _prepare_output(self, message: dict[str, Any]) -> None:
        transport = message["format"]
        with self.output_lock:
            self.epoch = str(message["epoch"])
            self.state = "buffering"
            if transport["format"] == "dsd":
                # A DSD unit is one bit per channel.
                self.unit_rate = int(transport["bit_rate_hz"])
                self.unit_bytes = int(transport["channels"]) / 8
            elif transport["format"] == "opus":
                # Opus bytes do not follow the units: a block counts as consumed when it arrives.
                self.unit_rate = int(transport["sample_rate_hz"])
                self.unit_bytes = 0
            else:
                self.unit_rate = int(transport["sample_rate_hz"])
                self.unit_bytes = -(-int(transport["valid_bits"]) // 8) * int(transport["channels"])
            self.start_position = int(message.get("start_position", 0))
            self.accepted_end = self.start_position
            self.played_base = self.start_position
            self.reported_position = self.start_position
            self.anchor = None
            self.epoch_bytes = 0
            self.pending_end = None
            self.last_state = None
            self.last_buffered = None
            self.granted = 0

    def _consumed(self, now: float) -> int:
        """The bytes of the epoch the output has played."""
        return max(0, self.epoch_bytes - int((self.accepted_end - self._played(now)) * self.unit_bytes))

    def _grant(self) -> None:
        """Credits a bounded buffer with what the output has played since the last credit."""
        if self.buffer_seconds is None:
            return
        with self.output_lock:
            if self.epoch is None:
                return
            total = self._consumed(time.monotonic()) + int(self.buffer_seconds * self.unit_rate * self.unit_bytes)
            if total <= self.granted:
                return
            self.granted = total
            self._credit(self.epoch, total)

    def _credit(self, epoch: str, total: int) -> None:
        self._send({"type": "credit", "session": self.session, "epoch": epoch, "total_granted_bytes": str(total)})

    def _set_running(self, epoch: str, running: bool, delay: float = 0.0) -> None:
        with self.output_lock:
            if epoch != self.epoch or self.state in ("buffering", "ended"):
                return
            now = time.monotonic()
            self.played_base = self._played(now)
            self.anchor = now + delay if running else None
            self.state = ("scheduled" if delay else "playing") if running else "paused"
        self._report()

    def _accept(self, epoch: str, position: int, units: int, length: int) -> None:
        """The output takes a block of the epoch; it resumes from an empty buffer."""
        with self.output_lock:
            if epoch != self.epoch:
                return
            now = time.monotonic()
            if self.anchor is not None:
                self.played_base = self._played(now)
                self.anchor = max(self.anchor, now)
            self.accepted_end = max(self.accepted_end, position + units)
            self.epoch_bytes += length

    def _report(self, *, event: bool = False) -> None:
        with self.output_lock:
            epoch = self.epoch
            if self.silent or epoch is None or self.state in ("buffering", "ended"):
                return
            now = time.monotonic()
            if self.state == "scheduled" and now >= (self.anchor or 0):
                self.state = "playing"
            played = self._played(now)
            buffered = self.accepted_end - played
            due = (
                event
                or self.state != self.last_state
                or (self.reported_position == self.start_position and played != self.start_position)
                or (buffered == 0 and bool(self.last_buffered))
                or now - self.last_report >= self.heartbeat
            )
            if not due:
                return
            self._status(epoch, self.state, played, self._consumed(now), buffered)

    def _end_when_drained(self) -> None:
        with self.output_lock:
            if self.pending_end is None:
                return
            epoch, end_position, target, deadline = self.pending_end
            now = time.monotonic()
            drained = (
                self.accepted_end >= end_position
                and len(self.received) >= target
                and self._played(now) >= self.accepted_end
            )
            if not drained and now < deadline:
                return
            self.pending_end = None
            self.state = "ended"
            consumed = self.epoch_bytes
        entry = next(item for item in self.server.players() if item["id"] == self.player_id)
        self.playing_paths.append(entry.get("signal_path"))
        self._status(epoch, "ended", end_position, consumed)

    def _close_output(self, epoch: str) -> None:
        with self.output_lock:
            if epoch == self.epoch:
                self.heard[epoch] = self._played(time.monotonic()) - self.start_position
                self.epoch = None
                self.pending_end = None

    def _control_loop(self) -> None:
        try:
            while not self.stop_event.is_set():
                self._end_when_drained()
                self._report()
                self._grant()
                if not self.control.readable(0.01):
                    continue
                message = read_control(self.control)
                kind = message["type"]
                self.messages.append(kind)
                self.wire_messages.append(message)
                if kind == "heartbeat":
                    self._send(message)
                elif kind == "prepare":
                    self._prepare_output(message)
                    self._send(
                        {
                            "type": "prepared",
                            "session": self.session,
                            "epoch": message["epoch"],
                            "format": message["format"],
                            "latency_units": message["latency_units"],
                            "output": opened_output(message["format"], volume_control(self.formats)),
                        }
                    )
                    if self.buffer_seconds is None:
                        self._credit(str(message["epoch"]), BLOCK_BYTES)
                elif kind == "start":
                    with self.output_lock:
                        if str(message["epoch"]) == self.epoch and self.state == "buffering":
                            self.state = "playing"
                            self.anchor = time.monotonic()
                    self._report()
                elif kind in ("pause", "pause_for"):
                    # The tests replace the epoch before a timed pause ends
                    self._set_running(str(message["epoch"]), False)
                elif kind == "resume":
                    self._set_running(str(message["epoch"]), True)
                elif kind == "resume_at":
                    # It starts a prepared epoch as well, at an instant of the player clock
                    with self.output_lock:
                        if str(message["epoch"]) == self.epoch and self.state == "buffering":
                            self.state = "paused"
                    ahead = (int(message["deadline_jiffies"]) - jiffies()) & 0xFFFF_FFFF
                    self._set_running(str(message["epoch"]), True, ahead / 1000 if ahead < 0x8000_0000 else 0.0)
                elif kind == "end_of_stream":
                    target = self.eos_targets[min(self.eos_count, len(self.eos_targets) - 1)]
                    self.eos_count += 1
                    with self.output_lock:
                        if str(message["epoch"]) == self.epoch:
                            self.pending_end = (
                                self.epoch,
                                int(message["end_position"]),
                                target,
                                time.monotonic() + 10,
                            )
                            if self.state not in ("buffering", "ended"):
                                self.state = "draining"
                    self._end_when_drained()
                elif kind == "stop":
                    self._close_output(str(message["epoch"]))
                    self._send(
                        {
                            "type": "stopped",
                            "session": self.session,
                            "epoch": message["epoch"],
                            "position": str(len(self.received) // 8),
                        }
                    )
                elif kind == "flush":
                    self._close_output(str(message["epoch"]))
                    self._send({"type": "flushed", "session": self.session, "epoch": message["epoch"]})
        except (OSError, AssertionError) as error:
            if not self.stop_event.is_set():
                self.error = error

    def _audio_loop(self) -> None:
        try:
            check(self.audio is not None, "audio socket was not attached")
            if self.audio_read_delay:
                time.sleep(self.audio_read_delay)
            granted = BLOCK_BYTES
            while not self.stop_event.is_set():
                kind, body = read_frame(self.audio)
                if kind == CONTROL:
                    message = json.loads(body.decode())
                    if message["type"] == "heartbeat":
                        self.audio.sendall(control(message))
                    continue
                check(kind == AUDIO and len(body) >= 44, f"unexpected audio frame {kind}/{len(body)}")
                check(body[:16].hex() == self.session, "audio session mismatch")
                data = body[44:]
                epoch = str(int.from_bytes(body[16:24], "big"))
                self.received.extend(data)
                self.blocks.append((epoch, int.from_bytes(body[32:40], "big"), data))
                self._accept(
                    epoch,
                    int.from_bytes(body[32:40], "big"),
                    int.from_bytes(body[40:44], "big"),
                    len(data),
                )
                granted += len(data)
                if self.report_audio_status:
                    self._report(event=True)
                if self.buffer_seconds is None:
                    self._credit(epoch, granted)
        except (OSError, AssertionError) as error:
            if not self.stop_event.is_set():
                self.error = error

    def close(self) -> None:
        self.stop_event.set()
        for sock in (self.control, self.audio):
            if sock is None:
                continue
            try:
                sock.close()
            except OSError:
                pass
        if self.control_thread is not None:
            self.control_thread.join(timeout=2)
        if self.audio_thread is not None:
            self.audio_thread.join(timeout=2)


def strm_start(
    http_port: int,
    codec: bytes = b"p3421",
    *,
    transition_period: int = 0,
    transition_type: bytes = b"0",
    replay_gain: int = 0,
    flags: int = 0,
) -> bytes:
    check(0 <= transition_period <= 255, transition_period)
    check(len(transition_type) == 1, transition_type)
    check(0 <= replay_gain <= 0xFFFFFFFF, replay_gain)
    check(0 <= flags <= 255, flags)
    request = (
        f"GET /test.pcm HTTP/1.1\r\nHost: 127.0.0.1:{http_port}\r\n"
        "Connection: close\r\n\r\n"
    ).encode()
    payload = (
        b"s"
        + b"1"
        + codec
        + bytes((1, 0, transition_period))
        + transition_type
        + bytes((flags, 0, 0))
        + struct.pack(">I", replay_gain)
        + struct.pack(">H", http_port)
        + socket.inet_aton("127.0.0.1")
        + request
    )
    return slim_frame(b"strm", payload)


def audg(left: int, right: int) -> bytes:
    """The LMS audg command with the new gains in Q16.16 and adjust set."""
    return slim_frame(b"audg", struct.pack(">IIBBII", 0, 0, 1, 0, left, right))


def strm_control(command: bytes, value: int = 0) -> bytes:
    return slim_frame(b"strm", command + bytes(13) + struct.pack(">I", value))


def strm_time(value: int) -> bytes:
    return strm_control(b"t", value)


def strm_quit() -> bytes:
    return slim_frame(b"strm", b"q")


def strm_flush() -> bytes:
    return slim_frame(b"strm", b"f")


def wait_until(predicate: Any, timeout: float, message: str) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.02)
    raise AssertionError(message)


def write_blocking_sox(path: Path, pid_path: Path, real_sox: Path) -> None:
    script = """#!/usr/bin/env python3
import os
import struct
import sys

if sys.argv[1:2] and sys.argv[1] in (\"--version\", \"--help\", \"--help-effect\", \"--help-format\"):
    os.execv(__SOX_PATH__, [__SOX_PATH__, *sys.argv[1:]])

pid_path = __PID_PATH__
with open(pid_path, \"w\", encoding=\"ascii\") as pid_file:
    pid_file.write(str(os.getpid()))
    pid_file.flush()

header = (
    b\"RIFF\" + struct.pack(\"<I\", 0xFFFFFFFF) + b\"WAVE\"
    + b\"fmt \" + struct.pack(\"<IHHIIHH\", 16, 3, 2, 48000, 48000 * 16, 16, 64)
    + b\"data\" + struct.pack(\"<I\", 0xFFFFFFFF)
)
sys.stdout.buffer.write(header)
sys.stdout.buffer.flush()
while True:
    data = sys.stdin.buffer.read(4096)
    if not data:
        break
""".replace("__PID_PATH__", repr(str(pid_path))).replace("__SOX_PATH__", repr(str(real_sox)))
    path.write_text(script, encoding="utf-8")
    path.chmod(0o755)


def write_recording_sox(path: Path, pid_path: Path, real_sox: Path) -> None:
    script = """#!/usr/bin/env python3
import json
import os
import sys

with open(__PID_PATH__, "a", encoding="ascii") as pid_file:
    pid_file.write(json.dumps({"pid": os.getpid(), "args": sys.argv[1:]}) + "\\n")
    pid_file.flush()
os.execv(__SOX_PATH__, [__SOX_PATH__, *sys.argv[1:]])
""".replace("__PID_PATH__", repr(str(pid_path))).replace("__SOX_PATH__", repr(str(real_sox)))
    path.write_text(script, encoding="utf-8")
    path.chmod(0o755)


def process_alive(pid: int) -> bool:
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except OSError as error:
        if error.errno == errno.ESRCH:
            return False
        raise
    return True


def dff_payload(payload: bytes, rate: int = 2_822_400) -> bytes:
    prop_body = b"SND "
    prop_body += b"FS  " + struct.pack(">Q", 4) + struct.pack(">I", rate)
    prop_body += b"CHNL" + struct.pack(">Q", 10) + struct.pack(">H", 2) + b"SLFTSRGT"
    prop_body += b"CMPR" + struct.pack(">Q", 4) + b"DSD "
    prop = b"PROP" + struct.pack(">Q", len(prop_body)) + prop_body
    data = b"DSD " + struct.pack(">Q", len(payload)) + payload
    body = b"DSD " + prop + data
    return b"FRM8" + struct.pack(">Q", len(body)) + body




def reverse_bits8(value: int) -> int:
    return int(f"{value:08b}"[::-1], 2)


def run_sox(sox: Path, args: list[str], body: bytes) -> bytes:
    result = subprocess.run(
        [str(sox), *args], input=body, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20
    )
    check(result.returncode == 0, (result.returncode, result.stderr[-1000:]))
    return result.stdout


def assign_profile(server: Server, player_id: str, profile_id: str) -> None:
    with sqlite3.connect(server.data_dir / "luxdsp.sqlite3") as connection:
        connection.execute(
            "INSERT INTO registered_players(player_key,mac,display_name,profile_id,bit_perfect,conversion_mode_id,log_level_id,self_configured) "
            "VALUES(?,?,?,(SELECT id FROM profiles WHERE profile_key=?),0,(SELECT id FROM conversion_modes WHERE name='automatic'),(SELECT id FROM player_log_levels WHERE name='info'),1) "
            "ON CONFLICT(player_key) DO UPDATE SET profile_id=excluded.profile_id",
            (player_id, lms_mac(player_id), player_id, profile_id),
        )
        connection.commit()


def set_conversion(server: Server, player_id: str, conversion: dict[str, Any]) -> None:
    """Writes the conversion in the columns of the player and, per source, in its sections."""
    mode = conversion["mode"]
    with sqlite3.connect(server.data_dir / "luxdsp.sqlite3") as connection:
        connection.execute("PRAGMA foreign_keys = ON")
        connection.execute(
            "INSERT INTO registered_players(player_key,mac,display_name,bit_perfect,conversion_mode_id,opus_bitrate_kbps,log_level_id,self_configured) "
            "VALUES(?,?,?,?,(SELECT id FROM conversion_modes WHERE name=?),?,(SELECT id FROM player_log_levels WHERE name='info'),1) "
            "ON CONFLICT(player_key) DO UPDATE SET bit_perfect=excluded.bit_perfect,"
            "conversion_mode_id=excluded.conversion_mode_id,opus_bitrate_kbps=excluded.opus_bitrate_kbps",
            (player_id, lms_mac(player_id), player_id, int(conversion["bit_perfect"]), mode["kind"], mode.get("bitrate_kbps")),
        )
        player = connection.execute("SELECT id FROM registered_players WHERE player_key=?", (player_id,)).fetchone()[0]
        connection.execute("DELETE FROM player_conversion_sections WHERE player_id=?", (player,))
        if mode["kind"] == "per_source":
            for source in ("pcm", "dsd"):
                section = mode[source]
                section_id = connection.execute(
                    "INSERT INTO player_conversion_sections(player_id,source_format_id,output_format_id,resampler_quality_id,resampler_phase_id) "
                    "VALUES(?,(SELECT id FROM audio_formats WHERE name=?),(SELECT id FROM audio_formats WHERE name=?),"
                    "(SELECT id FROM resampler_qualities WHERE name=?),(SELECT id FROM resampler_phases WHERE name=?)) RETURNING id",
                    (player, source, section["output"], section["resampler"]["quality"], section["resampler"]["phase"]),
                ).fetchone()[0]
                if section["output"] == "pcm":
                    dither = section["dither"]
                    connection.execute(
                        "INSERT INTO player_pcm_outputs(section_id,pcm_rate_mode_id,rate_hz,rate_limit_hz,depth_mode_id,depth_bits,"
                        "dither_kind_id,dither_when_needed,shaping_filter_id) "
                        "VALUES(?,(SELECT id FROM pcm_rate_modes WHERE name=?),?,?,(SELECT id FROM depth_modes WHERE name=?),?,"
                        "(SELECT id FROM dither_kinds WHERE name=?),?,(SELECT id FROM shaping_filters WHERE name=?))",
                        (
                            section_id,
                            section["rate"]["kind"],
                            section["rate"].get("hz"),
                            section.get("rate_limit_hz"),
                            section["depth"]["kind"],
                            section["depth"].get("bits"),
                            dither["kind"],
                            int(dither.get("when_needed", False)),
                            dither.get("filter"),
                        ),
                    )
                else:
                    modulator = section["modulator"]
                    trellis = modulator.get("trellis") or {}
                    connection.execute(
                        "INSERT INTO player_dsd_outputs(section_id,dsd_rate_mode_id,rate_hz,modulator_kind_id,sdm_filter_id,"
                        "trellis_order,trellis_paths,trellis_latency) "
                        "VALUES(?,(SELECT id FROM dsd_rate_modes WHERE name=?),?,(SELECT id FROM modulator_kinds WHERE name=?),"
                        "(SELECT id FROM sdm_filters WHERE name=?),?,?,?)",
                        (
                            section_id,
                            section["rate"]["kind"],
                            section["rate"].get("hz"),
                            modulator["kind"],
                            modulator["filter"],
                            trellis.get("order"),
                            trellis.get("paths"),
                            trellis.get("latency"),
                        ),
                    )
        connection.commit()


def fir_element(impulse_id: str) -> dict[str, Any]:
    """FIR element; a mono impulse filters every channel on its own."""
    return {"type": "fir", "impulse_id": impulse_id}


def create_impulse(server: Server, name: str, rate: int, body: bytes) -> dict[str, Any]:
    status, response, _ = server.request(
        "POST", f"/api/fir-impulses?name={name}&filename={name}.txt&format=text&sample_rate_hz={rate}", body
    )
    check(status == 201, (status, response))
    return json.loads(response)


def variant_file(data_dir: Path, impulse: dict[str, Any], rate: int) -> Path:
    """The stored coefficient file of one variant of a mono impulse."""
    taps = next(item["taps"] for item in impulse["variants"] if item["sample_rate_hz"] == rate)
    files = [path for path in (data_dir / "fir-impulses" / impulse["id"]).glob("*.txt") if len(path.read_text(encoding="utf-8").split()) == taps]
    check(len(files) == 1 and files[0].is_file() and not files[0].is_symlink(), files)
    return files[0]


def runtime_document(elements: list[dict[str, Any]] | None = None, name: str = "Runtime") -> dict[str, Any]:
    """Profile document whose elements get sequential ids, their type as name and no bypass."""
    return {
        "format": "luxhpa-dsp-profile",
        "version": 1,
        "name": name,
        "auto_headroom": False,
        "headroom_db": 0.0,
        "elements": [
            {"id": f"element-{index}", "name": element["type"], "bypass": False, **element}
            for index, element in enumerate(elements or [], start=1)
        ],
    }


def create_runtime_profile(
    server: Server,
    player_id: str,
    elements: list[dict[str, Any]] | None = None,
    document: dict[str, Any] | None = None,
) -> str:
    document = document or runtime_document(elements, f"Runtime {player_id}")
    status, body, _ = server.request("POST", "/api/profiles", document)
    check(status == 201, (status, body))
    profile_id = str(json.loads(body)["id"])
    assign_profile(server, player_id, profile_id)
    return profile_id


def run_runtime_case(
    root: Path,
    server_binary: Path,
    sox: Path,
    *,
    name: str,
    source_body: bytes,
    codec: bytes,
    expected: bytes | Callable[[Path], bytes],
    formats: list[dict[str, Any]],
    profile_builder: Callable[[Server, str], dict[str, Any]] | None = None,
    inspect_data: Callable[[Path, bytes], None] | None = None,
    repeat_runtime: Callable[[socket.socket, FakePlayer, bytes], None] | None = None,
    conversion: dict[str, Any] | None = None,
    matches: Callable[[bytes, bytes], bool] | None = None,
    replay_gain: int = 0,
    flags: int = 0,
) -> None:
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    player_id = f"runtime-{name}"
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http = HttpFixture(source_body)
    http_thread: threading.Thread | None = None
    temporary_context = tempfile.TemporaryDirectory(prefix=f"luxdsp-runtime-{name}-")
    temporary = temporary_context.name
    try:
        if True:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            if profile_builder is not None:
                create_runtime_profile(server, player_id, document=profile_builder(server, player_id))
            if conversion is not None:
                set_conversion(server, player_id, conversion)
            if callable(expected):
                expected = expected(Path(temporary))
            player = FakePlayer(server, player_id, expected, formats=formats)
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac(player_id), (opcode, payload[:16]))
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port, codec, replay_gain=replay_gain, flags=flags))
            events: list[bytes] = []
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline and b"STMu" not in events:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(f"LMS disconnected during {name}: {payload!r}")
            check(b"STMc" in events and b"STMs" in events and b"STMd" in events and b"STMu" in events, (name, events))
            received = bytes(player.received)
            check(
                received == expected if matches is None else matches(received, expected),
                (name, len(received), len(expected)),
            )
            check(http.error is None and player.error is None, (http.error, player.error))
            if inspect_data is not None:
                inspect_data(Path(temporary), bytes(player.received))
            if repeat_runtime is not None:
                repeat_runtime(lms, player, bytes(player.received))
            print(f"PASS runtime {name} {'exact' if matches is None else 'matching'} payload ({len(expected)} bytes)")
    except Exception as error:
        log = server.log_path.read_text(errors="replace") if server is not None else ""
        raise AssertionError(
            f"runtime {name} failed: {error}; player_error={player.error if player is not None else None!r}; "
            f"player_messages={player.messages if player is not None else None!r}; server_log_tail={log[-6000:]!r}"
        ) from error
    finally:
        http.close()
        if http_thread is not None:
            http_thread.join(timeout=5)
        lms_listener.close()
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


def run_writer_queue_case(root: Path, server_binary: Path, sox: Path) -> None:
    lms_listener = socket.socket()
    lms_listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    lms_listener.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1024)
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    temporary_context = tempfile.TemporaryDirectory(prefix="luxdsp-writer-queue-")
    temporary = temporary_context.name
    try:
        if True:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            player = FakePlayer(server, "writer-queue-player", b"")
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, _ = read_client(lms)
            check(opcode == b"HELO", opcode)
            lms.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1024)

            # Leave the LMS side unread while the actor produces STAT frames,
            # so that the bounded writer queue and socket deadline are hit.
            try:
                lms.sendall(b"".join(strm_time(index) for index in range(100_000)))
            except (BrokenPipeError, ConnectionResetError):
                # The bounded writer may close the peer while the flood is
                # still being sent; the log assertion below checks the failure.
                pass
            wait_until(
                lambda: any(
                    marker in server.log_path.read_text(errors="replace")
                    for marker in (
                        "server writer queue is full",
                        "server frame write timed out",
                        "server writer failed",
                        "session report backlog reached bounded capacity",
                    )
                ),
                20,
                f"writer backpressure did not fail boundedly; log_tail={server.log_path.read_text(errors='replace')[-4000:]!r}",
            )
            check(player.error is None, repr(player.error))

            # The bounded failure closes the LMS peer. Drain only now that the
            # backlog has been seen in the log.
            lms.settimeout(0.2)
            peer_closed = False
            close_deadline = time.monotonic() + 5
            while time.monotonic() < close_deadline:
                try:
                    peer_closed = lms.recv(64 * 1024) == b""
                except socket.timeout:
                    peer_closed = False
                except OSError:
                    peer_closed = True
                if peer_closed:
                    break
                time.sleep(0.02)
            check(peer_closed, "bounded LMS writer failure did not close the peer")
            print("PASS bounded LMS writer queue/backpressure teardown")
    finally:
        lms_listener.close()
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


def run_fair_select_case(root: Path, server_binary: Path, sox: Path) -> None:
    body = b"fair-select-source"
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http = HangingHttpFixture(body)
    http_thread: threading.Thread | None = None
    events: list[bytes] = []
    temporary_context = tempfile.TemporaryDirectory(prefix="luxdsp-fair-select-")
    temporary = temporary_context.name
    try:
        if True:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            player = FakePlayer(server, "fair-select-player", body)
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, _ = read_client(lms)
            check(opcode == b"HELO", opcode)

            def drain_lms() -> None:
                check(lms is not None, "LMS socket missing")
                try:
                    while True:
                        opcode, payload = read_client(lms)
                        events.append(payload[:4] if opcode == b"STAT" else opcode)
                except (AssertionError, OSError, socket.timeout):
                    # The actor may close/reset the LMS side after honoring
                    # Quit; the player stop receipt and bounded latency below
                    # are the lifecycle assertions for this case.
                    return

            lms.settimeout(None)
            reader_thread = threading.Thread(target=drain_lms, daemon=True)
            reader_thread.start()
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port))
            wait_until(lambda: player is not None and "prepare" in player.messages, 10, "fair case did not prepare")

            flood = b"".join(strm_time(index) for index in range(2_000))
            started = time.monotonic()
            lms.sendall(flood + strm_quit())
            wait_until(
                lambda: player is not None and "stop" in player.messages,
                10,
                "LMS quit starved behind the command flood",
            )
            check(time.monotonic() - started < 10, "fair-select cancellation exceeded bound")
            check(player is not None and player.error is None, repr(player.error if player else None))
            check(b"STMc" in events, events)
            print("PASS fair LMS flood still services player cancellation")
    finally:
        http.close()
        if http_thread is not None:
            http_thread.join(timeout=2)
        lms_listener.close()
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
        # The reader is a daemon thread; closing its socket above ends its
        # blocking read.


def run_cancel_reap_case(root: Path, server_binary: Path, sox: Path) -> None:
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    # The server reads the sample size from STREAMINFO before it starts the decoder.
    streaminfo = struct.pack(">HH3s3sQ16s", 4096, 4096, b"\0" * 3, b"\0" * 3, 48_000 << 44 | 1 << 41 | 15 << 36, b"\0" * 16)
    http = HangingHttpFixture(b"fLaC\x80\x00\x00\x22" + streaminfo)
    http_thread: threading.Thread | None = None
    temporary_context = tempfile.TemporaryDirectory(prefix="luxdsp-cancel-reap-")
    temporary = temporary_context.name
    try:
        if True:
            data_dir = Path(temporary)
            pid_path = data_dir / "sox.pid"
            wrapper = data_dir / "blocking-sox"
            write_blocking_sox(wrapper, pid_path, sox)
            server = Server(root, server_binary, data_dir, lms_port, wrapper)
            player = FakePlayer(server, "cancel-reap-player", b"")
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, _ = read_client(lms)
            check(opcode == b"HELO", opcode)
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port, b"f0000"))
            wait_until(pid_path.exists, 10, "blocking SoX child did not start")
            pid = int(pid_path.read_text(encoding="ascii"))
            try:
                wait_until(
                    lambda: player is not None and "prepare" in player.messages,
                    10,
                    "encoded cancellation never reached Prepare",
                )
            except AssertionError as error:
                log = server.log_path.read_text(errors="replace")
                raise AssertionError(
                    f"{error}; player_messages={player.messages!r}; "
                    f"http_error={http.error!r}; log_tail={log[-4000:]!r}"
                ) from error
            lms.sendall(strm_quit())
            wait_until(
                lambda: player is not None and "stop" in player.messages,
                10,
                "LMS Quit did not stop the active player epoch",
            )
            wait_until(lambda: not process_alive(pid), 10, f"SoX child {pid} was not reaped")
            check(player is not None and player.error is None, repr(player.error if player else None))
            print("PASS cancellation kills and reaps blocking SoX child")
    finally:
        http.close()
        if http_thread is not None:
            http_thread.join(timeout=2)
        lms_listener.close()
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


def run_happy_case(root: Path, server_binary: Path, sox: Path) -> None:
    body = pcm_body()
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    with tempfile.TemporaryDirectory(prefix="luxdsp-happy-") as temporary:
        server = Server(root, server_binary, Path(temporary), lms_port, sox)
        player = FakePlayer(server, "pipeline-player", body, defer_attach=True)
        http = HttpFixture(body)
        http_thread: threading.Thread | None = None
        lms: socket.socket | None = None
        try:
            server.wait_players(0)
            lms_listener.settimeout(0.5)
            try:
                lms_listener.accept()
            except socket.timeout:
                pass
            else:
                raise AssertionError("LMS connected before dual-channel player attach")
            player.attach()
            server.wait_players(1)
            lms_listener.settimeout(10)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO", opcode)
            check(payload[2:8] == lms_mac("pipeline-player"), payload[2:8].hex())
            check(b"pcm" in payload, "HELO omitted PCM capability")

            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port))

            events: list[bytes] = []
            deadline = time.monotonic() + 20
            while time.monotonic() < deadline and b"STMu" not in events:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(f"LMS disconnected during happy path: {payload!r}")
            check(b"STMc" in events, events)
            check(b"STMs" in events, events)
            check(b"STMd" in events, events)
            check(b"STMu" in events, events)
            check(bytes(player.received) == body, (len(player.received), len(body)))
            check(http.request.startswith(b"GET /test.pcm HTTP/1.1\r\n"), http.request[:64])
            if http_thread is not None:
                http_thread.join(timeout=5)
            check(http.error is None, repr(http.error))
            check(player.error is None, repr(player.error))
            print("PASS HELO/STRM chunked HTTP SoX exact PCM credit EOS STMc/STMs/STMd/STMu")
        except Exception as error:
            log = server.log_path.read_text(errors="replace")
            raise AssertionError(
                f"pipeline failed: {error}; player_error={player.error!r}; "
                f"player_messages={player.messages!r}; http_request={http.request[:256]!r}; "
                f"http_error={http.error!r}; server_log_tail={log[-4000:]!r}"
            ) from error
        finally:
            player.close()
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            http.close()
            server.stop()
    lms_listener.close()


def run_pcm_input_case(root: Path, server_binary: Path, sox: Path) -> None:
    """Every PCM source reaches the player as a direct SoX run of the same
    input arguments gives it, and the adjustments LMS asks for are ignored."""
    frames = 4096
    output = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-c", "2", "-L", "-"]

    def body(frame_bytes: int) -> bytes:
        return bytes((index * 73 + 11) % 256 for index in range(frames * frame_bytes))

    def reference(arguments: list[str], source: bytes, channels: int) -> bytes:
        return run_sox(sox, ["-D", *arguments, "-", *output, *(["channels", "2"] if channels != 2 else [])], source)

    # The codec hint is sample size, rate, channels and endianness.
    for bits, channels, endian in ((8, 1, "L"), (16, 2, "B"), (16, 2, "L"), (24, 1, "B"), (24, 2, "L"), (32, 2, "B")):
        source = body(bits // 8 * channels)
        size = b"0123"[bits // 8 - 1 : bits // 8]
        codec = b"p" + size + b"4" + str(channels).encode() + (b"1" if endian == "L" else b"0")
        arguments = ["-t", "raw", "-e", "signed-integer", "-b", str(bits), "-c", str(channels), "-r", "48000", f"-{endian}"]
        run_runtime_case(
            root,
            server_binary,
            sox,
            name=f"pcm-input-{bits}-{channels}-{endian}",
            source_body=source,
            codec=codec,
            expected=reference(arguments, source, channels),
            formats=[PCM],
        )
    raw = body(6)
    flac = run_sox(
        sox,
        ["-D", "-t", "raw", "-e", "signed-integer", "-b", "24", "-c", "2", "-r", "48000", "-L", "-", "-t", "flac", "-"],
        raw,
    )
    run_runtime_case(
        root,
        server_binary,
        sox,
        name="pcm-input-flac",
        source_body=flac,
        codec=b"f0000",
        expected=reference(["-t", "flac"], flac, 1),
        formats=[PCM],
    )
    # Replay gain, polarity and mono mix asked by LMS: the bytes of the plain run.
    source = body(4)
    run_runtime_case(
        root,
        server_binary,
        sox,
        name="pcm-input-adjustments-ignored",
        source_body=source,
        codec=b"p1421",
        expected=reference(
            ["-t", "raw", "-e", "signed-integer", "-b", "16", "-c", "2", "-r", "48000", "-L"], source, 2
        ),
        formats=[PCM],
        replay_gain=0x8000,
        flags=0x01 | 0x02 | 0x0C,
    )


BIT_PERFECT = {"bit_perfect": True, "mode": {"kind": "automatic"}}


def widened(source: bytes, width: int) -> bytes:
    """Little-endian samples of `width` bytes placed in the top bytes of 32 bits."""
    return b"".join(b"\0" * (4 - width) + source[index : index + width] for index in range(0, len(source), width))


def run_bit_perfect_case(root: Path, server_binary: Path, sox: Path) -> None:
    """In bit-perfect the player receives the source samples unchanged: a
    direct SoX run writes 16 and 24 bits in the top bits of 32, and 32 bits
    arrive as the source."""
    frames = 4096
    output = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-c", "2", "-L", "-"]
    for bits in (16, 24, 32):
        width = bits // 8
        source = bytes((index * 73 + 11) % 256 for index in range(frames * width * 2))
        arguments = ["-t", "raw", "-e", "signed-integer", "-b", str(bits), "-c", "2", "-r", "48000", "-L", "-"]
        reference = run_sox(sox, ["-D", *arguments, *output], source)
        check(reference == widened(source, width), f"SoX changed the {bits}-bit samples")
        run_runtime_case(
            root,
            server_binary,
            sox,
            name=f"bit-perfect-{bits}",
            source_body=source,
            codec=b"p" + b"0123"[width - 1 : width] + b"421",
            expected=reference,
            formats=[PCM],
            conversion=BIT_PERFECT,
        )


def run_bit_perfect_switch_case(root: Path, server_binary: Path, sox: Path) -> None:
    """Bit-perfect, a profile, then bit-perfect again during one track: every
    block of each epoch matches its direct SoX run at its position."""
    frames = 6 * 48_000
    source = bytes((index * 73 + 11) % 256 for index in range(frames * 4))
    exact = widened(source, 2)
    arguments = ["-t", "raw", "-e", "signed-integer", "-b", "16", "-c", "2", "-r", "48000", "-L", "-"]
    output = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-c", "2", "-L", "-"]
    check(run_sox(sox, ["-D", *arguments, *output], source) == exact, "SoX changed the 16-bit samples")
    attenuated = run_sox(sox, ["-D", "-R", *arguments, *output, "gain", "-6"], source)
    player_id = "bit-perfect-switch"
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    http = HttpFixture(source)
    http_thread: threading.Thread | None = None
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-bit-perfect-switch-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            status, body, _ = server.request(
                "POST", "/api/profiles", runtime_document([{"type": "gain", "channels": "all", "gain_db": -6.0}])
            )
            check(status == 201, (status, body))
            profile_id = str(json.loads(body)["id"])
            set_conversion(server, player_id, BIT_PERFECT)
            player = FakePlayer(server, player_id, exact, formats=[PCM])
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac(player_id), (opcode, payload[:16]))
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port, b"p1421"))
            wait_until(lambda: "start" in player.messages and len(player.blocks) > 0, 10, player.messages)

            def put(path: str, document: dict[str, Any]) -> None:
                status, body, _ = server.request("PUT", f"/api/players/{player_id}/{path}", document)
                check(status == 200, (path, status, body))

            def swapped(change: Callable[[], None]) -> str:
                """The epoch the player prepares after `change`, once it has a block."""
                prepares = player.messages.count("prepare")
                change()
                wait_until(lambda: player.messages.count("prepare") > prepares, 10, player.messages)
                epoch = str([message for message in player.wire_messages if message["type"] == "prepare"][-1]["epoch"])
                wait_until(lambda: any(block[0] == epoch for block in player.blocks), 10, f"no block in epoch {epoch}")
                return epoch

            time.sleep(0.5)
            put("conversion", {"bit_perfect": False, "mode": {"kind": "automatic"}})
            profile_epoch = swapped(lambda: put("profile", {"profile_id": profile_id}))
            time.sleep(0.5)
            final_epoch = swapped(lambda: put("profile", {"profile_id": None}))
            put("conversion", BIT_PERFECT)
            wait_until(
                lambda: (server.players()[0].get("signal_path") or {}).get("bit_perfect") is True,
                10,
                f"bit-perfect not back on the playing stream: {server.players()!r}",
            )
            deadline = time.monotonic() + 30
            events: list[bytes] = []
            while time.monotonic() < deadline and b"STMu" not in events:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
            check(b"STMu" in events, events)
            check(
                [message for message in player.wire_messages if message["type"] == "prepare"][-1]["epoch"]
                == final_epoch,
                "an epoch followed the return to bit-perfect",
            )
            for epoch, position, data in player.blocks:
                reference = attenuated if epoch == profile_epoch else exact
                check(data == reference[position * 8 : position * 8 + len(data)], (epoch, position, len(data)))
            final = [block for block in player.blocks if block[0] == final_epoch]
            check(final[-1][1] * 8 + len(final[-1][2]) == len(exact), "the last epoch did not reach the end")
            check(http.error is None and player.error is None, (http.error, player.error))
            print(f"PASS bit-perfect, profile, bit-perfect during a track ({len(player.blocks)} blocks)")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"bit-perfect switch failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http.close()
            if http_thread is not None:
                http_thread.join(timeout=5)
            lms_listener.close()
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def run_signal_path_args_case(root: Path, server_binary: Path, sox: Path) -> None:
    """The signal path shows the arguments of the SoX processes that run:
    the decode step those of the source reading, the write step those of
    the chain, and piping the source through both gives what the player
    receives."""
    frames = 44_100
    source = bytes((index * 73 + 11) % 256 for index in range(frames * 4))
    player_id = "signal-path-args"
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    http = HttpFixture(source)
    http_thread: threading.Thread | None = None
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-signal-path-args-") as temporary:
        try:
            record = Path(temporary) / "sox-runs.jsonl"
            wrapper = Path(temporary) / "recording-sox"
            write_recording_sox(wrapper, record, sox)
            server = Server(root, server_binary, Path(temporary), lms_port, wrapper)
            create_runtime_profile(
                server,
                player_id,
                [
                    {"type": "gain", "channels": "all", "gain_db": -3.0},
                    {"type": "eq", "channels": "all", "shape": "peak", "frequency_hz": 1000.0, "q": 0.7, "gain_db": -2.0},
                ],
            )
            player = FakePlayer(server, player_id, b"", formats=[PCM], eos_targets=[0])
            server.wait_players(1)
            started = len(record.read_text(encoding="utf-8").splitlines())
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac(player_id), (opcode, payload[:16]))
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port, b"p1321"))
            events: list[bytes] = []
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline and b"STMu" not in events:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
            check(b"STMu" in events, events)
            path = player.playing_paths[-1]
            check(path is not None, "no signal path while playing")
            steps = path["steps"]
            decode = next(step for step in steps if step["kind"] == "decode")
            chain = steps[path["chain"]["start"] : path["chain"]["end"]]
            write = chain[-1]
            check(write["kind"] == "write" and [step["kind"] for step in chain][:1] == ["resample"], [step["kind"] for step in chain])
            check(
                write["args"][-sum(len(effect) for step in chain for effect in step["effects"]) :]
                == [word for step in chain for effect in step["effects"] for word in effect],
                write["args"],
            )
            runs = [json.loads(line)["args"] for line in record.read_text(encoding="utf-8").splitlines()[started:]]
            check(len(runs) == 2, runs)
            check(runs[0][-len(decode["args"]) :] == decode["args"], (runs[0], decode["args"]))
            check(runs[1][-len(write["args"]) :] == write["args"], (runs[1], write["args"]))
            check(runs[0][: -len(decode["args"])] == runs[1][: -len(write["args"])], runs)
            expected = run_sox(sox, write["args"], run_sox(sox, decode["args"], source))
            check(bytes(player.received) == expected, (len(player.received), len(expected)))
            check(http.error is None and player.error is None, (http.error, player.error))
            print(f"PASS signal path arguments of the decoder and the chain ({len(write['args'])} chain arguments)")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"signal path arguments failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http.close()
            if http_thread is not None:
                http_thread.join(timeout=5)
            lms_listener.close()
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def run_dsd_passthrough_case(root: Path, server_binary: Path, sox: Path) -> None:
    payload = bytes.fromhex("963d1e72a4c83f51")
    run_runtime_case(
        root,
        server_binary,
        sox,
        name="dsd-passthrough",
        source_body=dff_payload(payload),
        codec=b"d0000",
        expected=payload,
        formats=[dsd_format("msb_first")],
    )


def run_dsd_to_pcm_case(root: Path, server_binary: Path, sox: Path) -> None:
    payload = bytes.fromhex("963d1e72a4c83f51")
    source = dff_payload(payload)
    expected = run_sox(
        sox,
        [
            "-t", "dff", "-", "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
            "rate", "-v", "352800", "rate", "-v", "48000",
        ],
        source,
    )
    run_runtime_case(
        root,
        server_binary,
        sox,
        name="dsd-to-pcm",
        source_body=source,
        codec=b"d0000",
        expected=expected,
        formats=[PCM],
    )


def opus_packet_units(packet: bytes) -> int:
    """The frames at 48 kHz an Opus packet decodes to, from its TOC (RFC 6716, section 3.1)."""
    toc = packet[0]
    if toc & 0x80:
        frame = 120 << ((toc >> 3) & 3)
    elif toc & 0x60 == 0x60:
        frame = 960 if toc & 0x08 else 480
    else:
        size = (toc >> 3) & 3
        frame = 2880 if size == 3 else 480 << size
    count = {0: 1, 1: 2, 2: 2}.get(toc & 3)
    return frame * (count if count is not None else packet[1] & 0x3F)


def ogg_opus(data: bytes) -> tuple[int, list[bytes], int]:
    """The pre-skip, the audio packets and the final granule position of an Ogg Opus stream."""
    packets: list[bytes] = []
    partial = b""
    granule = -1
    offset = 0
    while offset < len(data):
        check(data[offset : offset + 4] == b"OggS", f"no Ogg page at {offset}")
        granule = struct.unpack_from("<q", data, offset + 6)[0]
        segments = data[offset + 26]
        lacing = data[offset + 27 : offset + 27 + segments]
        body = offset + 27 + segments
        for size in lacing:
            partial += data[body : body + size]
            body += size
            if size < 255:
                packets.append(partial)
                partial = b""
        offset = body
    check(packets[0].startswith(b"OpusHead") and packets[1].startswith(b"OpusTags"), "Opus headers")
    return struct.unpack_from("<H", packets[0], 10)[0], packets[2:], granule


def run_opus_case(root: Path, server_binary: Path, sox: Path) -> None:
    """An Opus conversion delivers the packets of a direct sox_ng2 encode, each after its length, with the
    pre-skip in `prepare`, the units of their TOC and the padding of the last packet left out of the last block."""
    frames = 48_000
    source = b"".join(
        struct.pack("<hh", int(12_000 * math.sin(index * 0.0575)), int(9_000 * math.sin(index * 0.0311)))
        for index in range(frames)
    )
    arguments = ["-t", "raw", "-e", "signed-integer", "-b", "16", "-c", "2", "-r", "48000", "-L"]
    encoded = run_sox(sox, ["-D", *arguments, "-", "-t", "opus", "-C", "-192", "-r", "48000", "-c", "2", "-"], source)
    pre_skip, packets, granule = ogg_opus(encoded)
    check(pre_skip == 312 and granule == frames + pre_skip, (pre_skip, granule))
    expected = b"".join(struct.pack(">H", len(packet)) + packet for packet in packets)

    def inspect(_: socket.socket, player: FakePlayer, received: bytes) -> None:
        prepare = next(message for message in player.wire_messages if message["type"] == "prepare")
        check(prepare["format"] == OPUS and prepare["codec_delay_units"] == pre_skip, prepare)
        start = int(prepare["start_position"])
        position = start
        decoded = 0
        for index, (_, block_position, data) in enumerate(player.blocks):
            # Every block but the last declares what its packets decode to
            check(block_position == position + decoded, (index, block_position, position, decoded))
            position = block_position
            decoded = 0
            offset = 0
            while offset < len(data):
                length = struct.unpack_from(">H", data, offset)[0]
                decoded += opus_packet_units(data[offset + 2 : offset + 2 + length])
                offset += 2 + length
            check(offset == len(data), f"block {index} splits a packet")
        end = next(message for message in player.wire_messages if message["type"] == "end_of_stream")
        check(int(end["end_position"]) == start + granule, (end, start, granule))
        # The last block leaves out the padding of its last packet
        check(0 < start + granule - position < decoded, (start, granule, position, decoded))

    run_runtime_case(
        root,
        server_binary,
        sox,
        name="opus",
        source_body=source,
        codec=b"p1421",
        expected=expected,
        formats=[PCM, OPUS],
        conversion={"bit_perfect": False, "mode": {"kind": "opus", "bitrate_kbps": 192}},
        repeat_runtime=inspect,
    )


def run_opus_swap_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A profile set during an Opus track opens an epoch whose packets are those of a direct sox_ng2 encode of the
    profile from the content frame at its start position: the positions of both epochs are on one scale, the pre-skip
    included."""
    frames = 6 * 48_000
    source = b"".join(
        struct.pack("<hh", int(12_000 * math.sin(index * 0.0575)), int(9_000 * math.sin(index * 0.0311)))
        for index in range(frames)
    )
    arguments = ["-t", "raw", "-e", "signed-integer", "-b", "16", "-c", "2", "-r", "48000", "-L", "-"]
    opus = ["-t", "opus", "-C", "-192", "-r", "48000", "-c", "2", "-"]
    f64 = ["-t", "f64", "-r", "48000", "-c", "2", "-L", "-"]
    player_id = "opus-swap"
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    http = HttpFixture(source)
    http_thread: threading.Thread | None = None
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-opus-swap-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            status, body, _ = server.request(
                "POST", "/api/profiles", runtime_document([{"type": "gain", "channels": "all", "gain_db": -6.0}])
            )
            check(status == 201, (status, body))
            profile_id = str(json.loads(body)["id"])
            set_conversion(server, player_id, {"bit_perfect": False, "mode": {"kind": "opus", "bitrate_kbps": 192}})
            player = FakePlayer(server, player_id, b"", formats=[PCM, OPUS])
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac(player_id), (opcode, payload[:16]))
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port, b"p1421"))
            wait_until(lambda: "start" in player.messages and len(player.blocks) > 0, 10, player.messages)
            time.sleep(0.5)
            prepares = player.messages.count("prepare")
            status, body, _ = server.request("PUT", f"/api/players/{player_id}/profile", {"profile_id": profile_id})
            check(status == 200, (status, body))
            wait_until(lambda: player.messages.count("prepare") > prepares, 10, player.messages)
            deadline = time.monotonic() + 30
            events: list[bytes] = []
            while time.monotonic() < deadline and b"STMu" not in events:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
            check(b"STMu" in events, events)
            prepared = [message for message in player.wire_messages if message["type"] == "prepare"]
            check(len(prepared) == 2, prepared)
            swap = prepared[-1]
            epoch = str(swap["epoch"])
            start = int(swap["start_position"])
            check(swap["format"] == OPUS and swap["codec_delay_units"] == 312, swap)
            check(int(swap["latency_units"]) == 0, swap)
            check(0 < start < frames, swap)
            blocks = [block for block in player.blocks if block[0] == epoch]
            check(blocks and blocks[0][1] == start, (start, blocks[:1]))
            received = []
            for _, _, data in blocks:
                offset = 0
                while offset < len(data):
                    length = struct.unpack_from(">H", data, offset)[0]
                    received.append(data[offset + 2 : offset + 2 + length])
                    offset += 2 + length
            # The epoch plays the content frames from its start position on, after its own pre-skip: the chain of
            # the server takes the decoded samples as f64
            decoded = run_sox(sox, ["-D", *arguments, *f64], source)
            pre_skip, packets, granule = ogg_opus(
                run_sox(sox, ["-D", "-R", *f64, *opus, "gain", "-6", "trim", f"{start}s"], decoded)
            )
            check(pre_skip == 312 and granule == pre_skip + frames - start, (pre_skip, granule, start))
            check(received == packets, (len(received), len(packets)))
            end = [
                message for message in player.wire_messages if message["type"] == "end_of_stream" and str(message["epoch"]) == epoch
            ]
            check(end and int(end[0]["end_position"]) == frames + 312, (end, frames))
            check(http.error is None and player.error is None, (http.error, player.error))
            print(f"PASS Opus profile swap at {start}: {len(received)} packets on the scale of the first epoch")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"Opus swap failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http.close()
            if http_thread is not None:
                http_thread.join(timeout=5)
            lms_listener.close()
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def pcm_pattern(frame_count: int, left_start: int, right_start: int) -> bytes:
    return b"".join(
        struct.pack("<ii", left_start + index * 17, right_start - index * 13)
        for index in range(frame_count)
    )


def run_group_fir_gapless_case(root: Path, server_binary: Path, sox: Path) -> None:
    """Two same-format tracks join gaplessly through one FIR/SoX chain."""
    source_a = pcm_pattern(8192, 0x01000000, -0x02000000)
    source_b = pcm_pattern(8192, 0x12000000, -0x14000000)
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http_a = HttpFixture(source_a, chunk_delay=0.01)
    http_b = HttpFixture(source_b)
    http_a_thread: threading.Thread | None = None
    http_b_thread: threading.Thread | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-group-fir-") as temporary:
        data_dir = Path(temporary)
        try:
            server = Server(root, server_binary, data_dir, lms_port, sox)
            impulse = create_impulse(server, "group-impulse", 96_000, b"1\n0.5\n0\n0\n0\n0\n0\n0.25\n")
            profile = runtime_document([fir_element(impulse["id"])], "Group FIR")
            status, body, _ = server.request("POST", "/api/profiles", profile)
            check(status == 201, (status, body))
            assign_profile(server, "group-fir", str(json.loads(body)["id"]))
            player = FakePlayer(
                server,
                "group-fir",
                b"",
                formats=[{**PCM, "sample_rate_hz": 96_000}],
                report_audio_status=True,
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-fir"), payload[:16])

            http_a_thread = threading.Thread(target=http_a.serve, daemon=True)
            http_a_thread.start()
            lms.sendall(strm_start(http_a.port, b"p3421"))
            wait_until(
                lambda: "start" in player.messages,
                10,
                f"first group track did not start: {player.messages!r}",
            )
            http_b_thread = threading.Thread(target=http_b.serve, daemon=True)
            http_b_thread.start()
            lms.sendall(strm_start(http_b.port, b"p3421"))

            events: list[bytes] = []
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(payload)
                if (
                    events.count(b"STMd") >= 2
                    and events.count(b"STMu") >= 1
                    and len(player.received) > 0
                ):
                    # The final STMu is emitted only after the group EOS and
                    # the fake player's ended status, so the exact output is
                    # safe to inspect after this point.
                    break

            check(events.count(b"STMc") == 2, events)
            check(events.count(b"STMs") == 2, events)
            check(events.count(b"STMd") == 2, events)
            check(events.count(b"STMu") == 1, events)
            check(player.messages.count("prepare") == 1, player.messages)
            check(player.messages.count("start") == 1, player.messages)
            check(http_a.error is None and http_b.error is None and player.error is None, (http_a.error, http_b.error, player.error))
            codes = events
            check(codes.index(b"STMc") < codes.index(b"STMs"), codes)
            # As squeezelite-R2, only the end of the output is reported: after
            # every start and every completed source.
            end = codes.index(b"STMu")
            check(all(index < end for index, code in enumerate(codes) if code in (b"STMs", b"STMd")), codes)
            check(len(player.received) > 0, "group produced no audio")

            # A peak before the nominal centre is compensated by delaying the
            # filtered channels by its distance; silence past the end of the
            # stream lets out the taps past the centre, the last one included.
            peak = next(item["peak_offset_samples"] for item in impulse["variants"] if item["sample_rate_hz"] == 96_000)
            taps = 8

            def chain(source: bytes) -> list[tuple[int, int]]:
                output = run_sox(
                    sox,
                    [
                        "-D", "-R",
                        "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
                        "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "96000", "-c", "2", "-L", "-",
                        "rate", "-v", "96000",
                        "pad", "0", f"{max(peak, 0) + taps // 2}s",
                        *(["delay", f"{-peak}s", f"{-peak}s"] if peak < 0 else []),
                        "fir", str(variant_file(data_dir, impulse, 96_000)),
                    ],
                    source,
                )
                return list(struct.iter_unpack("<ii", output))

            # One SoX run on A and B back to back.
            expected = chain(source_a + source_b)
            check(len(expected) == 4 * 8192 + abs(peak) + taps // 2, len(expected))
            actual = list(struct.iter_unpack("<ii", bytes(player.received)))
            check(actual == expected, (len(actual), len(expected)))
            print(f"PASS group FIR gapless one chain ({len(actual) * 8} bytes)")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"group FIR failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"http_errors={(http_a.error, http_b.error)}; server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http_a.close()
            http_b.close()
            if http_a_thread is not None:
                http_a_thread.join(timeout=5)
            if http_b_thread is not None:
                http_b_thread.join(timeout=5)
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            lms_listener.close()
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def run_group_crossfade_src_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A crossfade and a replay gain LMS asks for are ignored: the tracks
    play back to back through one SoX pass."""
    input_rate = 48_000
    output_rate = 96_000
    frames_a = input_rate + 64
    frames_b = input_rate + 64
    source_a = pcm_pattern(frames_a, 0x01000000, -0x02000000)
    source_b = pcm_pattern(frames_b, 0x12000000, -0x14000000)

    # Independent golden: the tracks resampled back to back by one SoX pass.
    def resampled(source: bytes) -> list[tuple[int, int]]:
        output = run_sox(
            sox,
            [
                "-D", "-R",
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", str(input_rate), "-c", "2", "-L", "-",
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", str(output_rate), "-c", "2", "-L", "-",
                "rate", "-v", str(output_rate),
            ],
            source,
        )
        return list(struct.iter_unpack("<ii", output))

    output = resampled(source_a + source_b)
    check(len(output) == (frames_a + frames_b) * output_rate // input_rate, len(output))

    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http_a = HttpFixture(source_a, chunk_delay=0.005)
    http_b = HttpFixture(source_b)
    http_a_thread: threading.Thread | None = None
    http_b_thread: threading.Thread | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-group-crossfade-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            create_runtime_profile(server, "group-crossfade")
            # The player takes its first block late: the rest of A is still
            # unsent when B starts, as with a full player buffer.
            player = FakePlayer(
                server,
                "group-crossfade",
                b"",
                formats=[{**PCM, "sample_rate_hz": output_rate}],
                report_audio_status=True,
                audio_read_delay=3.0,
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-crossfade"), payload[:16])

            http_a_thread = threading.Thread(target=http_a.serve, daemon=True)
            http_a_thread.start()
            lms.sendall(
                strm_start(
                    http_a.port,
                    b"p3421",
                    transition_period=1,
                    transition_type=b"1",
                    replay_gain=0,
                )
            )
            wait_until(
                lambda: "start" in player.messages,
                10,
                f"crossfade first track did not start: {player.messages!r}",
            )
            http_b_thread = threading.Thread(target=http_b.serve, daemon=True)
            http_b_thread.start()
            lms.sendall(
                strm_start(
                    http_b.port,
                    b"p3421",
                    transition_period=1,
                    transition_type=b"1",
                    replay_gain=32_768,
                )
            )

            events: list[bytes] = []
            stat_records: list[tuple[bytes, int]] = []
            deadline = time.monotonic() + 45
            while time.monotonic() < deadline:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    event, elapsed_ms = stat_event(payload)
                    events.append(event)
                    stat_records.append((event, elapsed_ms))
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(payload)
                if events.count(b"STMd") == 2 and events.count(b"STMu") == 1:
                    break

            check(events.count(b"STMc") == 2, events)
            check(events.count(b"STMs") == 2, events)
            check(events.count(b"STMd") == 2, events)
            check(events.count(b"STMu") == 1, events)
            check(player.messages.count("prepare") == 1, player.messages)
            check(player.messages.count("start") == 1, player.messages)
            actual = bytes(player.received)
            expected = b"".join(struct.pack("<ii", *frame) for frame in output)
            if actual != expected:
                mismatch = next(
                    (index for index, (left, right) in enumerate(zip(actual, expected)) if left != right),
                    min(len(actual), len(expected)),
                )
                raise AssertionError(
                    f"crossfade output mismatch at byte {mismatch}: "
                    f"actual={actual[mismatch:mismatch + 32].hex()} expected={expected[mismatch:mismatch + 32].hex()} "
                    f"lengths={len(actual)}/{len(expected)}"
                )
            check(http_a.error is None and http_b.error is None and player.error is None, (http_a.error, http_b.error, player.error))

            codes = [event for event, _ in stat_records]
            ends = [elapsed for event, elapsed in stat_records if event == b"STMu"]
            check(codes.count(b"STMs") == 2 and len(ends) == 1, stat_records)
            # The only STMu is the end of the output, after B. Elapsed is the
            # audible time of the playing track and at the end it equals B's
            # whole duration.
            check(codes.index(b"STMu") > max(index for index, code in enumerate(codes) if code == b"STMs"), stat_records)
            b_ms = frames_b * 1000 // input_rate
            check(ends[0] == b_ms, (ends, b_ms, stat_records))
            print(f"PASS group SRC crossfade and replay gain ignored ({len(expected)} bytes)")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"group SRC crossfade failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"http_errors={(http_a.error, http_b.error)}; server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http_a.close()
            http_b.close()
            if http_a_thread is not None:
                http_a_thread.join(timeout=5)
            if http_b_thread is not None:
                http_b_thread.join(timeout=5)
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            lms_listener.close()
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def run_group_delayed_next_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A queued next source may take longer than the 500 ms idle grace."""
    source_a = pcm_pattern(4096, 0x01000000, -0x02000000)
    source_b = pcm_pattern(4096, 0x12000000, -0x14000000)
    expected = run_sox(
        sox,
        [
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
        ],
        source_a + source_b,
    )
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http_a = HttpFixture(source_a, chunk_delay=0.01)
    http_b = HttpFixture(source_b, header_delay=1.2)
    http_a_thread: threading.Thread | None = None
    http_b_thread: threading.Thread | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-group-delayed-next-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            create_runtime_profile(server, "group-delayed-next")
            player = FakePlayer(
                server,
                "group-delayed-next",
                b"",
                formats=[PCM],
                report_audio_status=True,
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-delayed-next"), payload[:16])

            http_a_thread = threading.Thread(target=http_a.serve, daemon=True)
            http_a_thread.start()
            lms.sendall(strm_start(http_a.port, b"p3421"))
            wait_until(
                lambda: "start" in player.messages,
                10,
                f"delayed-next first track did not start: {player.messages!r}",
            )
            http_b_thread = threading.Thread(target=http_b.serve, daemon=True)
            http_b_thread.start()
            second_sent_at = time.monotonic()
            lms.sendall(strm_start(http_b.port, b"p3421"))

            events: list[bytes] = []
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(payload)
                if events.count(b"STMd") == 2 and events.count(b"STMu") == 1:
                    break

            check(http_b.headers_sent_at is not None, "delayed next HTTP header was never sent")
            check(http_b.headers_sent_at - second_sent_at >= 1.0, (second_sent_at, http_b.headers_sent_at))
            check(events.count(b"STMc") == 2, events)
            check(events.count(b"STMs") == 2, events)
            check(events.count(b"STMd") == 2, events)
            check(events.count(b"STMu") == 1, events)
            check(player.messages.count("prepare") == 1, player.messages)
            check(player.messages.count("start") == 1, player.messages)
            check(bytes(player.received) == expected, (len(player.received), len(expected)))
            check(http_a.error is None and http_b.error is None and player.error is None, (http_a.error, http_b.error, player.error))
            print("PASS group delayed next preparation survives >500 ms")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"delayed next group failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"http_errors={(http_a.error, http_b.error)}; server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http_a.close()
            http_b.close()
            if http_a_thread is not None:
                http_a_thread.join(timeout=5)
            if http_b_thread is not None:
                http_b_thread.join(timeout=5)
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            lms_listener.close()
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def run_group_three_track_capacity_case(root: Path, server_binary: Path, sox: Path) -> None:
    """Three short tracks exercise the bounded two-boundary timeline queue."""
    source_a = pcm_pattern(1024, 0x01000000, -0x02000000)
    source_b = pcm_pattern(1024, 0x12000000, -0x14000000)
    source_c = pcm_pattern(1024, 0x23000000, -0x26000000)
    expected = run_sox(
        sox,
        [
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
        ],
        source_a + source_b + source_c,
    )
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http_a = HttpFixture(source_a)
    http_b = HttpFixture(source_b)
    http_c = HttpFixture(source_c)
    http_threads: list[threading.Thread] = []
    with tempfile.TemporaryDirectory(prefix="luxdsp-group-three-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            create_runtime_profile(server, "group-three")
            player = FakePlayer(
                server,
                "group-three",
                b"",
                formats=[PCM],
                report_audio_status=True,
                audio_read_delay=0.8,
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-three"), payload[:16])

            first_thread = threading.Thread(target=http_a.serve, daemon=True)
            first_thread.start()
            http_threads.append(first_thread)
            lms.sendall(strm_start(http_a.port, b"p3421"))
            wait_until(
                lambda: "start" in player.messages,
                10,
                f"three-track first track did not start: {player.messages!r}",
            )

            second_thread = threading.Thread(target=http_b.serve, daemon=True)
            second_thread.start()
            http_threads.append(second_thread)
            lms.sendall(strm_start(http_b.port, b"p3421"))
            wait_until(lambda: bool(http_b.request), 10, "second group source was not opened")
            # The HTTP fixture has completed its bounded body by this point;
            # allow the preparation event to publish before the third STRM.
            second_thread.join(timeout=5)
            check(not second_thread.is_alive(), "second source fixture did not finish")
            time.sleep(0.05)

            third_thread = threading.Thread(target=http_c.serve, daemon=True)
            third_thread.start()
            http_threads.append(third_thread)
            lms.sendall(strm_start(http_c.port, b"p3421"))

            events: list[bytes] = []
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(payload)
                if (
                    events.count(b"STMd") == 3
                    and events.count(b"STMu") == 1
                    and len(player.received) >= len(expected)
                ):
                    break

            check(events.count(b"STMc") == 3, events)
            check(events.count(b"STMs") == 3, events)
            check(events.count(b"STMd") == 3, events)
            check(events.count(b"STMu") == 1, events)
            check(player.messages.count("prepare") == 1, player.messages)
            check(player.messages.count("start") == 1, player.messages)
            check(bytes(player.received) == expected, (len(player.received), len(expected)))
            check(http_a.error is None and http_b.error is None and http_c.error is None and player.error is None, (http_a.error, http_b.error, http_c.error, player.error))
            print("PASS group three-track bounded capacity/presentation release")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"three-track group failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"http_errors={(http_a.error, http_b.error, http_c.error)}; server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http_a.close()
            http_b.close()
            http_c.close()
            for thread in http_threads:
                thread.join(timeout=5)
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            lms_listener.close()
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


class GroupSession:
    """A server whose fake LMS and fake player are connected: LMS plays fixtures and reads the events."""

    def __init__(self, server: Server, player: FakePlayer, lms: socket.socket) -> None:
        self.server = server
        self.player = player
        self.lms = lms
        self.events: list[bytes] = []
        self.fixtures: list[Any] = []
        self.threads: list[threading.Thread] = []

    def play(self, fixture: Any, codec: bytes) -> None:
        """Serves the fixture and asks the player for it."""
        thread = threading.Thread(target=fixture.serve, daemon=True)
        thread.start()
        self.fixtures.append(fixture)
        self.threads.append(thread)
        self.lms.sendall(strm_start(fixture.port, codec))

    def read_until(self, predicate: Callable[[], bool], timeout: float, message: str) -> None:
        """Reads what the server sends to LMS until the predicate holds."""
        deadline = time.monotonic() + timeout
        while not predicate():
            check(time.monotonic() < deadline, f"{message}: {self.events!r}")
            self.lms.settimeout(0.02)
            try:
                first = self.lms.recv(1, socket.MSG_PEEK)
            except socket.timeout:
                continue
            finally:
                self.lms.settimeout(5)
            check(bool(first), "the server closed the LMS connection")
            opcode, payload = read_client(self.lms)
            if opcode == b"STAT":
                self.events.append(payload[:4])
            elif opcode == b"DSCO":
                raise AssertionError(payload)


@contextmanager
def group_session(
    root: Path,
    server_binary: Path,
    sox: Path,
    name: str,
    formats: list[dict[str, Any]],
    *,
    max_pipelines: int | None = None,
    buffer_seconds: float | None = None,
) -> Iterator[GroupSession]:
    """A `GroupSession` on a new server; a failure inside it carries the messages of the player and the server log."""
    with tempfile.TemporaryDirectory(prefix=f"luxdsp-{name}-") as temporary, ExitStack() as cleanup:
        listener = socket.socket()
        cleanup.callback(listener.close)
        listener.bind(("127.0.0.1", 0))
        listener.listen(1)
        lms_port = int(listener.getsockname()[1])
        server = Server(root, server_binary, Path(temporary), lms_port, sox, max_pipelines=max_pipelines)
        cleanup.callback(server.stop)
        create_runtime_profile(server, name)
        player = FakePlayer(server, name, b"", formats=formats, buffer_seconds=buffer_seconds)
        cleanup.callback(player.close)
        server.wait_players(1)
        lms, _ = listener.accept()
        cleanup.callback(lms.close)
        lms.settimeout(5)
        opcode, payload = read_client(lms)
        check(opcode == b"HELO" and payload[2:8] == lms_mac(name), payload[:16])
        session = GroupSession(server, player, lms)
        try:
            yield session
        except Exception as error:
            log = server.log_path.read_text(errors="replace")
            raise AssertionError(
                f"{name} failed: {error}; events={session.events!r}; player_messages={player.messages!r}; "
                f"player_error={player.error!r}; http_errors={[fixture.error for fixture in session.fixtures]!r}; "
                f"server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            for fixture in session.fixtures:
                fixture.close()
            for thread in session.threads:
                thread.join(timeout=5)


def run_group_withdraw_next_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A Flush withdraws the track LMS sent ahead: the one being heard plays to its end, and the track sent
    instead follows it. In turn the withdrawn track is still opening, waits before the chain, has reached the
    player, has reached it when two Flush come together, and is on it to the end of the stream, which the player
    drains while it plays or is paused just before that track."""
    raw = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-"]
    noise = random.Random(1)
    tracks_pcm = [pcm_pattern(48_000 * 3, 0x01000000, -0x02000000), pcm_pattern(48_000 * 3, 0x12000000, -0x14000000),
                  pcm_pattern(48_000, 0x23000000, -0x26000000)]
    tracks_dsd = [noise.randbytes(705_600 * seconds) for seconds in (3, 3, 1)]
    # Name, player format, codec and source of each track, its output, an encoded source that opens slowly, units
    # per byte
    sources = [
        ("pcm", PCM, b"p3421", tracks_pcm, [run_sox(sox, [*raw, *raw], track) for track in tracks_pcm],
         (b"f0000", run_sox(sox, [*raw, "-t", "flac", "-"], tracks_pcm[1])), 1 / 8),
        ("dsd", dsd_format(), b"d0000", [dff_payload(track) for track in tracks_dsd], tracks_dsd,
         (b"d0000", dff_payload(tracks_dsd[1])), 4),
    ]
    for name, output_format, codec, tracks, (heard, withdrawn, replacement), (slow_codec, slow), units in sources:
        for moment in ("opening", "waiting", "sent", "twice", "drained", "paused"):
            with group_session(
                root, server_binary, sox, f"withdraw-{name}-{moment}", [output_format],
                buffer_seconds=10 if moment in ("drained", "paused") else 0.5
            ) as session:
                player = session.player
                events = session.events
                session.play(HttpFixture(tracks[0], chunk_delay=0), codec)
                session.read_until(lambda: b"STMd" in events, 10, "the first track was not read")
                if moment == "opening":
                    partial = PartialHttpFixture(slow)
                    session.play(partial, slow_codec)
                    session.read_until(partial.connected.is_set, 5, "the next track was not requested")
                else:
                    session.play(HttpFixture(tracks[1], chunk_delay=0), codec)
                    session.read_until(lambda: events.count(b"STMc") == 2, 5, "the next track did not connect")
                    if moment != "waiting":
                        session.read_until(
                            lambda: len(player.received) > len(heard) + BLOCK_BYTES,
                            10,
                            "the next track did not reach the player",
                        )
                check(events.count(b"STMs") == 1 and "stop" not in player.messages, (events, player.messages))
                if moment == "paused":
                    # Between two statuses the server estimates the position: the withdrawn track is due before the next
                    near = int(len(heard) * units - 0.75 * player.heartbeat * player.unit_rate)
                    session.read_until(lambda: player._played(time.monotonic()) >= near, 10, "the end did not come near")
                    session.lms.sendall(strm_control(b"p"))
                    session.read_until(lambda: player.state == "paused", 5, "the player did not pause")
                session.lms.sendall(strm_flush() * (2 if moment == "twice" else 1))
                session.play(HttpFixture(tracks[2], chunk_delay=0), codec)
                epochs = 1 if moment in ("opening", "waiting") else 2
                if moment == "paused":
                    session.read_until(lambda: player.state == "draining", 5, "the stream did not end")
                    resumed = time.monotonic() + 2 * player.heartbeat
                    session.read_until(lambda: time.monotonic() >= resumed, 10, "the pause did not last")
                    check(player.messages.count("prepare") == 1 and "stop" not in player.messages, player.messages)
                    session.lms.sendall(strm_control(b"u"))
                session.read_until(lambda: len(player.heard) == epochs, 20, "the replacement track did not end")

                check(player.error is None, player.error)
                check(player.messages.count("prepare") == epochs and "flush" not in player.messages, player.messages)
                check(events.count(b"STMs") == 2 and events.count(b"STMu") == epochs, events)
                first, *others = (
                    b"".join(data for epoch, _, data in player.blocks if epoch == number) for number in player.heard
                )
                if epochs == 2:
                    # What the player already held of the withdrawn track is dropped where that track begins
                    check((heard + withdrawn).startswith(first), len(first))
                    check(others == [replacement], len(others[0]))
                    past = next(iter(player.heard.values())) - int(len(heard) * units)
                    check(0 <= past < 0.15 * player.unit_rate, f"{past / player.unit_rate:.3f} s past the end")
                    print(f"PASS withdrawn next {name} {moment}: {past / player.unit_rate * 1000:.0f} ms of it heard")
                else:
                    check(first == heard + replacement, (len(first), len(heard) + len(replacement)))
                    print(f"PASS withdrawn next {name} {moment}: the replacement joins without a pause")


def run_resume_swap_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A profile changed just after LMS resumes a paused track, before the instant of a timed resume, or during a timed
    pause: the track goes on in the new epoch, at the instant LMS asked for."""
    source = pcm_pattern(48_000 * 3, 0x01000000, -0x02000000)
    for moment in ("resumed", "scheduled", "paused-for"):
        with group_session(
            root, server_binary, sox, f"resume-swap-{moment}", [PCM], buffer_seconds=0.5
        ) as session:
            player = session.player
            session.play(HttpFixture(source, chunk_delay=0), b"p3421")
            session.read_until(lambda: b"STMs" in session.events, 10, "the track did not start")
            instant = 0
            if moment == "paused-for":
                session.lms.sendall(strm_control(b"p", 60_000))
            else:
                session.lms.sendall(strm_control(b"p"))
            session.read_until(
                lambda: (session.server.players()[0].get("playback") or {}).get("state") == "paused",
                5,
                "the player did not pause",
            )
            if moment == "resumed":
                player.silent = True
                session.lms.sendall(strm_control(b"u"))
                session.read_until(lambda: "resume" in player.messages, 5, "the player did not resume")
            elif moment == "scheduled":
                instant = jiffies() + 3000
                session.lms.sendall(strm_control(b"u", instant))
                session.read_until(lambda: "resume_at" in player.messages, 5, "the player did not schedule the resume")
            status, body, _ = session.server.request(
                "PUT", f"/api/players/{player.player_id}/profile", {"profile_id": None}
            )
            check(status == 200, (status, body))
            session.read_until(lambda: player.messages.count("prepare") == 2, 10, "the profile did not change")
            player.silent = False
            session.read_until(lambda: player.anchor is not None, 5, "the track did not go on")
            if moment == "scheduled":
                early = instant / 1000 - player.anchor
                check(abs(early) < 0.1, f"the track went on {early:.3f} s before its instant")
            session.read_until(lambda: b"STMu" in session.events, 15, "the track did not end")
            check(player.error is None, player.error)
            print(f"PASS profile changed on a track {moment}")


def run_group_flush_encoded_reap_case(root: Path, server_binary: Path, sox: Path) -> None:
    """Flush must reap a slow encoded next decoder and leave the playing stream to the track sent instead."""
    source_pcm = pcm_pattern(48_000, 0x01000000, -0x02000000)
    encoded = run_sox(
        sox,
        [
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
            "-t", "flac", "-",
        ],
        source_pcm,
    )
    with tempfile.TemporaryDirectory(prefix="luxdsp-recording-sox-") as temporary:
        pid_log = Path(temporary) / "sox-pids.log"
        wrapper = Path(temporary) / "recording-sox"
        write_recording_sox(wrapper, pid_log, sox)

        def recorded_sox() -> list[dict[str, Any]]:
            return [json.loads(line) for line in pid_log.read_text(encoding="ascii").splitlines() if line]

        def encoded_decoder() -> dict[str, Any] | None:
            return next((entry for entry in recorded_sox() if entry["args"][:4] == ["-D", "-t", "flac", "-"]), None)

        with group_session(root, server_binary, wrapper, "group-flush-encoded", [PCM], max_pipelines=2) as session:
            player = session.player
            session.play(HttpFixture(source_pcm), b"p3421")
            session.read_until(lambda: b"STMs" in session.events, 10, "the first track did not start")
            partial = PartialHttpFixture(encoded)
            session.play(partial, b"f0000")
            session.read_until(partial.connected.is_set, 10, "encoded next HTTP did not send its prefix")
            # The startup checks of the engine may still be recording their own SoX runs: only the decoder counts.
            session.read_until(lambda: encoded_decoder() is not None, 10, "encoded next decoder was not recorded")
            decoder = encoded_decoder()
            check(decoder is not None, recorded_sox())
            decoder_pid = int(decoder["pid"])
            check(process_alive(decoder_pid), f"encoded decoder exited before Flush: {decoder}")

            session.lms.sendall(strm_flush())
            session.read_until(lambda: not process_alive(decoder_pid), 10, f"encoded decoder survived Flush: {decoder}")
            session.play(HttpFixture(source_pcm), b"p3421")
            session.read_until(lambda: session.events.count(b"STMs") == 2, 10, "the replacement did not start")
            check(player.messages.count("prepare") == 1 and "flush" not in player.messages, player.messages)
            session.lms.sendall(strm_quit())
            session.read_until(lambda: "stop" in player.messages, 10, "Quit did not stop the player")
            session.read_until(
                lambda: all(not process_alive(int(entry["pid"])) for entry in recorded_sox()),
                10,
                "owned SoX child survived Quit",
            )
            print("PASS Flush reaps encoded next decoder and the replacement joins the playing stream")


def run_group_rate_boundary_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A different source rate must start a fresh epoch, not join the group."""
    source_a = pcm_pattern(8192, 0x01000000, -0x02000000)
    source_b = pcm_pattern(8192, 0x12000000, -0x14000000)
    expected_a = run_sox(
        sox,
        ["-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
         "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-"],
        source_a,
    )
    expected_b = run_sox(
        sox,
        ["-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "96000", "-c", "2", "-L", "-",
         "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
         "rate", "-v", "48000"],
        source_b,
    )
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http_a = HttpFixture(source_a, chunk_delay=0.01)
    http_b = HttpFixture(source_b)
    http_a_thread: threading.Thread | None = None
    http_b_thread: threading.Thread | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-group-rate-") as temporary:
        try:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            create_runtime_profile(server, "group-rate")
            player = FakePlayer(
                server,
                "group-rate",
                b"",
                formats=[PCM],
                eos_targets=[len(expected_a), len(expected_a) + len(expected_b)],
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-rate"), payload[:16])

            http_a_thread = threading.Thread(target=http_a.serve, daemon=True)
            http_a_thread.start()
            lms.sendall(strm_start(http_a.port, b"p3421"))
            wait_until(
                lambda: "start" in player.messages,
                10,
                f"first rate-boundary track did not start: {player.messages!r}",
            )
            http_b_thread = threading.Thread(target=http_b.serve, daemon=True)
            http_b_thread.start()
            lms.sendall(strm_start(http_b.port, b"p3921"))

            events: list[bytes] = []
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline:
                opcode, payload = read_client(lms)
                if opcode == b"STAT":
                    events.append(payload[:4])
                elif opcode == b"RESP":
                    check(payload.startswith(b"HTTP/1.1 200 OK"), payload[:32])
                elif opcode == b"DSCO":
                    raise AssertionError(payload)
                if (
                    player.messages.count("prepare") >= 2
                    and player.messages.count("start") >= 2
                    and events.count(b"STMu") >= 2
                    and len(player.received) >= len(expected_a) + len(expected_b)
                ):
                    break

            prepare_epochs = [
                str(message["epoch"])
                for message in player.wire_messages
                if message.get("type") == "prepare"
            ]
            check(len(prepare_epochs) == 2 and prepare_epochs[0] != prepare_epochs[1], prepare_epochs)
            check(player.messages.count("start") == 2, player.messages)
            check(events.count(b"STMc") == 2, events)
            check(events.count(b"STMs") == 2, events)
            check(events.count(b"STMd") == 2, events)
            check(events.count(b"STMu") == 2, events)
            check(bytes(player.received) == expected_a + expected_b, (len(player.received), len(expected_a) + len(expected_b)))
            check(http_a.error is None and http_b.error is None and player.error is None, (http_a.error, http_b.error, player.error))
            starts = [index for index, code in enumerate(events) if code == b"STMs"]
            completes = [index for index, code in enumerate(events) if code == b"STMd"]
            ends = [index for index, code in enumerate(events) if code == b"STMu"]
            check(all(start < end for start, end in zip(starts, ends)), events)
            check(all(done < end for done, end in zip(completes, ends)), events)
            print("PASS group rate mismatch starts a fresh epoch (no group join)")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"group rate boundary failed: {error}; player_messages={player.messages if player is not None else None!r}; "
                f"http_errors={(http_a.error, http_b.error)}; server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            http_a.close()
            http_b.close()
            if http_a_thread is not None:
                http_a_thread.join(timeout=5)
            if http_b_thread is not None:
                http_b_thread.join(timeout=5)
            if lms is not None:
                try:
                    lms.close()
                except OSError:
                    pass
            lms_listener.close()
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def run_fir_generated_case(root: Path, server_binary: Path, sox: Path) -> None:
    """The stage at 96 kHz filters with the variant generated from the 48 kHz upload."""
    source = pcm_body(16)
    created: dict[str, Any] = {}

    def profile_builder(server: Server, player_id: str) -> dict[str, Any]:
        impulse = create_impulse(server, "impulse", 48_000, b"1\n0.5\n0\n0\n0\n0\n0\n0\n")
        status, body, _ = server.request("POST", f"/api/fir-impulses/{impulse['id']}/generate", {"sample_rates_hz": [96_000]})
        check(status == 200, (status, body))
        created["impulse"] = json.loads(body)
        generated = next(item for item in created["impulse"]["variants"] if item["sample_rate_hz"] == 96_000)
        check(generated["origin"] == {"kind": "generated", "from_sample_rate_hz": 48_000}, generated)
        return runtime_document([fir_element(impulse["id"])])

    def expected(data_dir: Path) -> bytes:
        coefficients = variant_file(data_dir, created["impulse"], 96_000)
        values = [float(token) for token in coefficients.read_text(encoding="utf-8").split()]
        # The generated variant keeps the DC gain of the upload (1.5).
        check(all(math.isfinite(value) for value in values) and abs(sum(values) - 1.5) < 1e-9, sum(values))
        peak = next(item["peak_offset_samples"] for item in created["impulse"]["variants"] if item["sample_rate_hz"] == 96_000)
        return run_sox(
            sox,
            [
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
                "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "96000", "-c", "2", "-L", "-",
                "rate", "-v", "96000",
                # An early peak is delayed back onto the origin; the stream grows
                # by a late peak and by the taps past the centre.
                "pad", "0", f"{max(peak, 0) + len(values) // 2}s",
                *(["delay", f"{-peak}s", f"{-peak}s"] if peak < 0 else []),
                "fir", str(coefficients),
            ],
            source,
        )

    run_runtime_case(
        root,
        server_binary,
        sox,
        name="fir-generated-96",
        source_body=source,
        codec=b"p3421",
        expected=expected,
        formats=[{**PCM, "sample_rate_hz": 96_000}],
        profile_builder=profile_builder,
    )


def run_fir_symlink_case(root: Path, server_binary: Path, sox: Path) -> None:
    """A variant file replaced by a symlink is refused, never followed."""
    source = pcm_body(16)
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    server: Server | None = None
    player: FakePlayer | None = None
    lms: socket.socket | None = None
    http = HttpFixture(source)
    http_thread: threading.Thread | None = None
    with tempfile.TemporaryDirectory(prefix="luxdsp-fir-symlink-") as temporary:
        data_dir = Path(temporary)
        outside = data_dir / "outside-target"
        outside.mkdir()
        sentinel = outside / "sentinel"
        sentinel.write_bytes(b"unchanged")
        try:
            server = Server(root, server_binary, data_dir, lms_port, sox)
            player_id = "fir-symlink"
            impulse = create_impulse(server, "impulse", 96_000, b"1\n0\n0\n0\n0\n0\n0\n0\n")
            document = runtime_document([fir_element(impulse["id"])], "symlink")
            status, body, _ = server.request("POST", "/api/profiles", document)
            check(status == 201, (status, body))
            assign_profile(server, player_id, str(json.loads(body)["id"]))
            stored = variant_file(data_dir, impulse, 96_000)
            sentinel_copy = outside / "coefficients.txt"
            sentinel_copy.write_text(stored.read_text(encoding="utf-8"), encoding="utf-8")
            stored.unlink()
            stored.symlink_to(sentinel_copy)
            check(stored.is_symlink(), stored)
            player = FakePlayer(server, player_id, b"", formats=[{**PCM, "sample_rate_hz": 96_000}])
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac(player_id), (opcode, payload[:16]))
            http_thread = threading.Thread(target=http.serve, daemon=True)
            http_thread.start()
            lms.sendall(strm_start(http.port))
            disconnected = False
            deadline = time.monotonic() + 15
            while time.monotonic() < deadline:
                try:
                    opcode, payload = read_client(lms)
                except (AssertionError, OSError, socket.timeout):
                    disconnected = True
                    break
                if opcode == b"DSCO":
                    disconnected = True
                    break
                check(opcode not in {b"STMd", b"STMu"}, (opcode, payload[:32]))
            check(disconnected, "symlink FIR failure did not tear down LMS connection")
            check(sorted(outside.iterdir()) == sorted([sentinel, sentinel_copy]) and sentinel.read_bytes() == b"unchanged", list(outside.iterdir()))
            print("PASS FIR variant symlink rejected")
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
            if player is not None:
                player.close()
            if server is not None:
                server.stop()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path)
    parser.add_argument("--sox", type=Path, required=True)
    parser.add_argument(
        "--case",
        choices=(
            "happy",
            "pcm-input",
            "bit-perfect",
            "bit-perfect-switch",
            "signal-path-args",
            "writer-queue",
            "fair-select",
            "cancel-reap",
            "dsd-passthrough",
            "dsd-to-pcm",
            "group-fir-gapless",
            "group-crossfade-src",
            "group-delayed-next",
            "group-three-track",
            "group-withdraw-next",
            "resume-swap",
            "group-flush-encoded-reap",
            "group-rate-boundary",
            "fir-generated",
            "fir-symlink",
            "opus",
            "opus-swap",
        ),
        default="happy",
    )
    args = parser.parse_args()
    root = args.cwd.resolve()
    server_binary = (args.server or root / "publish/luxdsp").resolve()
    check(server_binary.is_file() and os.access(server_binary, os.X_OK), server_binary)
    check(args.sox.is_file() and os.access(args.sox, os.X_OK), args.sox)
    if args.case == "pcm-input":
        run_pcm_input_case(root, server_binary, args.sox.resolve())
    elif args.case == "bit-perfect":
        run_bit_perfect_case(root, server_binary, args.sox.resolve())
    elif args.case == "bit-perfect-switch":
        run_bit_perfect_switch_case(root, server_binary, args.sox.resolve())
    elif args.case == "signal-path-args":
        run_signal_path_args_case(root, server_binary, args.sox.resolve())
    elif args.case == "writer-queue":
        run_writer_queue_case(root, server_binary, args.sox.resolve())
    elif args.case == "fair-select":
        run_fair_select_case(root, server_binary, args.sox.resolve())
    elif args.case == "cancel-reap":
        run_cancel_reap_case(root, server_binary, args.sox.resolve())
    elif args.case == "dsd-passthrough":
        run_dsd_passthrough_case(root, server_binary, args.sox.resolve())
    elif args.case == "dsd-to-pcm":
        run_dsd_to_pcm_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-fir-gapless":
        run_group_fir_gapless_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-crossfade-src":
        run_group_crossfade_src_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-delayed-next":
        run_group_delayed_next_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-three-track":
        run_group_three_track_capacity_case(root, server_binary, args.sox.resolve())
    elif args.case == "resume-swap":
        run_resume_swap_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-withdraw-next":
        run_group_withdraw_next_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-flush-encoded-reap":
        run_group_flush_encoded_reap_case(root, server_binary, args.sox.resolve())
    elif args.case == "group-rate-boundary":
        run_group_rate_boundary_case(root, server_binary, args.sox.resolve())
    elif args.case == "fir-generated":
        run_fir_generated_case(root, server_binary, args.sox.resolve())
    elif args.case == "fir-symlink":
        run_fir_symlink_case(root, server_binary, args.sox.resolve())
    elif args.case == "opus":
        run_opus_case(root, server_binary, args.sox.resolve())
    elif args.case == "opus-swap":
        run_opus_swap_case(root, server_binary, args.sox.resolve())
    else:
        run_happy_case(root, server_binary, args.sox.resolve())


if __name__ == "__main__":
    main()
