#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Client of the live hub (/hubs/live) of the C# server, with the standard library only.

It speaks the JSON protocol of SignalR over a WebSocket: negotiation, handshake and
messages separated by 0x1E. Not a test by itself: control_plane.py uses it.
"""

from __future__ import annotations

import base64
import http.client
import json
import os
import socket
import struct
from typing import Any

RECORD_SEPARATOR = b"\x1e"
INVOCATION = 1
COMPLETION = 3
PING = 6
CLOSE = 7


class HubRefused(Exception):
    """The server answered the negotiation with a status other than 200."""

    def __init__(self, status: int, body: bytes) -> None:
        super().__init__(f"negotiate answered {status}: {body[:200]!r}")
        self.status = status


class HubConnection:
    """One connection to the hub, authenticated by the session cookie."""

    def __init__(self, port: int, cookie: str, timeout: float = 5) -> None:
        negotiate = http.client.HTTPConnection("127.0.0.1", port, timeout=timeout)
        try:
            negotiate.request("POST", "/hubs/live/negotiate?negotiateVersion=1", body=b"", headers={"Cookie": cookie})
            response = negotiate.getresponse()
            body = response.read()
        finally:
            negotiate.close()
        if response.status != 200:
            raise HubRefused(response.status, body)
        token = json.loads(body)["connectionToken"]

        self.socket = socket.create_connection(("127.0.0.1", port), timeout=timeout)
        key = base64.b64encode(os.urandom(16)).decode()
        self.socket.sendall(
            (
                f"GET /hubs/live?id={token} HTTP/1.1\r\n"
                f"Host: 127.0.0.1:{port}\r\n"
                "Upgrade: websocket\r\n"
                "Connection: Upgrade\r\n"
                f"Sec-WebSocket-Key: {key}\r\n"
                "Sec-WebSocket-Version: 13\r\n"
                f"Cookie: {cookie}\r\n\r\n"
            ).encode()
        )
        head = b""
        while b"\r\n\r\n" not in head:
            chunk = self.socket.recv(4096)
            if not chunk:
                raise ConnectionError(f"WebSocket upgrade closed: {head!r}")
            head += chunk
        head, self._buffer = head.split(b"\r\n\r\n", 1)
        if not head.startswith(b"HTTP/1.1 101"):
            raise ConnectionError(f"WebSocket upgrade refused: {head!r}")
        self._records: list[bytes] = []
        self._text = b""
        self._invocations = 0
        self.closed = False
        self.close_error: str | None = None

        self._send_text(json.dumps({"protocol": "json", "version": 1}).encode() + RECORD_SEPARATOR)
        handshake = self._next_record()
        if handshake is None or json.loads(handshake).get("error"):
            raise ConnectionError(f"handshake failed: {handshake!r}")

    def snapshot(self) -> dict[str, Any]:
        """Invokes Snapshot() and returns its result; Changed messages received meanwhile are dropped."""
        self._invocations += 1
        invocation = str(self._invocations)
        self._send_text(
            json.dumps({"type": INVOCATION, "invocationId": invocation, "target": "Snapshot", "arguments": []}).encode()
            + RECORD_SEPARATOR
        )
        while True:
            message = self.next_message()
            if message is None:
                raise ConnectionError("connection closed before the Snapshot result")
            if message.get("type") == COMPLETION and message.get("invocationId") == invocation:
                if "error" in message:
                    raise ConnectionError(message["error"])
                return message["result"]

    def next_changed(self) -> tuple[dict[str, Any], int] | None:
        """The next Changed(snapshot, revision), or None once the connection is closed."""
        while True:
            message = self.next_message()
            if message is None:
                return None
            if message.get("type") == INVOCATION and message.get("target") == "Changed":
                snapshot, revision = message["arguments"]
                return snapshot, revision

    def next_message(self) -> dict[str, Any] | None:
        """The next hub message other than a ping, or None once the connection is closed."""
        while True:
            record = self._next_record()
            if record is None:
                return None
            message = json.loads(record)
            if message.get("type") == PING:
                continue
            if message.get("type") == CLOSE:
                self.close_error = message.get("error")
                self.closed = True
                return None
            return message

    def wait_closed(self, timeout: float) -> bool:
        """Reads until the server closes the connection; whether it did within timeout seconds."""
        self.socket.settimeout(timeout)
        try:
            while self.next_message() is not None:
                pass
        except (TimeoutError, socket.timeout):
            return False
        return True

    def close(self) -> None:
        self.socket.close()

    def _next_record(self) -> bytes | None:
        while not self._records:
            if self.closed:
                return None
            text = self._next_text()
            if text is None:
                self.closed = True
                return None
            self._text += text
            *records, self._text = self._text.split(RECORD_SEPARATOR)
            self._records.extend(records)
        return self._records.pop(0)

    def _next_text(self) -> bytes | None:
        """The payload of the next text message, or None at a close frame or the end of the stream."""
        message = b""
        while True:
            header = self._read(2)
            if header is None:
                return None
            final = header[0] & 0x80
            opcode = header[0] & 0x0F
            length = header[1] & 0x7F
            if length == 126:
                extended = self._read(2)
                if extended is None:
                    return None
                length = struct.unpack("!H", extended)[0]
            elif length == 127:
                extended = self._read(8)
                if extended is None:
                    return None
                length = struct.unpack("!Q", extended)[0]
            payload = self._read(length) if length else b""
            if payload is None:
                return None
            if opcode == 0x8:
                return None
            if opcode == 0x9:
                self._send(0xA, payload)
                continue
            if opcode == 0xA:
                continue
            message += payload
            if final:
                return message

    def _read(self, size: int) -> bytes | None:
        while len(self._buffer) < size:
            try:
                chunk = self.socket.recv(65536)
            except (ConnectionResetError, BrokenPipeError):
                return None
            if not chunk:
                return None
            self._buffer += chunk
        data, self._buffer = self._buffer[:size], self._buffer[size:]
        return data

    def _send_text(self, payload: bytes) -> None:
        self._send(0x1, payload)

    def _send(self, opcode: int, payload: bytes) -> None:
        mask = os.urandom(4)
        length = len(payload)
        if length < 126:
            header = struct.pack("!BB", 0x80 | opcode, 0x80 | length)
        elif length < 1 << 16:
            header = struct.pack("!BBH", 0x80 | opcode, 0x80 | 126, length)
        else:
            header = struct.pack("!BBQ", 0x80 | opcode, 0x80 | 127, length)
        masked = bytes(byte ^ mask[index % 4] for index, byte in enumerate(payload))
        self.socket.sendall(header + mask + masked)
