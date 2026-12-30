#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""LMS controls arriving while a track is still before player Prepare, and the volume of a new output: 0 until LMS is
set to another level than the one it held."""

from __future__ import annotations

import argparse
from pathlib import Path
import socket
import struct
import tempfile
import threading
import time

from lms_pipeline import (
    FakePlayer,
    HttpFixture,
    Server,
    audg,
    check,
    lms_mac,
    pcm_body,
    read_client,
    strm_start,
)


class LmsSocket:
    def __init__(self) -> None:
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.listener.settimeout(5)
        self.port = int(self.listener.getsockname()[1])
        self.connection: socket.socket | None = None
        self.identity: bytes | None = None
        self.read_error: BaseException | None = None
        self.events: list[bytes] = []
        self._reader: threading.Thread | None = None

    def accept(self) -> None:
        connection, _ = self.listener.accept()
        connection.settimeout(0.2)
        opcode, payload = read_client(connection)
        check(opcode == b"HELO", (opcode, payload[:32]))
        self.connection = connection
        self.identity = payload[2:8]

        def drain() -> None:
            try:
                while True:
                    try:
                        opcode, payload = read_client(connection)
                    except socket.timeout:
                        continue
                    self.events.append(payload[:4] if opcode == b"STAT" else opcode)
            except (OSError, AssertionError) as error:
                self.read_error = error

        self._reader = threading.Thread(target=drain, daemon=True)
        self._reader.start()

    def send(self, data: bytes) -> None:
        check(self.connection is not None, "LMS connection is not accepted")
        self.connection.sendall(data)

    def close(self) -> None:
        self.listener.close()
        if self.connection is not None:
            try:
                self.connection.close()
            except OSError:
                pass
        if self._reader is not None:
            self._reader.join(timeout=2)


def wait_until(predicate, timeout: float, message: str) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.02)
    raise AssertionError(message)


def run(root: Path, binary: Path, sox: Path) -> None:
    temporary = tempfile.TemporaryDirectory(prefix="luxdsp-pre-prepare-controls-")
    data_dir = Path(temporary.name)
    lms = LmsSocket()
    server: Server | None = None
    player: FakePlayer | None = None
    http = HttpFixture(pcm_body(8192), header_delay=1.5)
    http_thread: threading.Thread | None = None
    second_http: HttpFixture | None = None
    second_http_thread: threading.Thread | None = None
    third_http: HttpFixture | None = None
    third_http_thread: threading.Thread | None = None
    try:
        server = Server(root, binary, data_dir, lms.port, sox)
        player = FakePlayer(server, "pre-prepare-controls", b"")
        server.wait_players(1)
        lms.accept()
        check(lms.identity == lms_mac("pre-prepare-controls"), lms.identity)

        http_thread = threading.Thread(target=http.serve, daemon=True)
        http_thread.start()
        lms.send(strm_start(http.port, b"p3421"))
        # The delayed HTTP headers leave the actor with a current track but no
        # Prepare sent to the player. This is the exact window in which LMS
        # sends its initial audg command in the real server.
        time.sleep(0.15)
        check("prepare" not in player.messages, player.messages)
        gain = 37 * 65536 // 100
        lms.send(audg(gain, gain))

        wait_until(lambda: "prepare" in player.messages, 15, "track never reached Prepare")
        wait_until(lambda: "start" in player.messages, 15, "track never reached Start")
        wait_until(lambda: any(message.get("type") == "volume" for message in player.wire_messages), 5, "the volume of the new output was not sent")
        prepare_messages = [message for message in player.wire_messages if message.get("type") == "prepare"]
        volume = [message for message in player.wire_messages if message.get("type") == "volume"]
        start_messages = [message for message in player.wire_messages if message.get("type") == "start"]
        check(len(prepare_messages) == 1 and len(volume) == 1 and len(start_messages) == 1, player.wire_messages)
        check(
            [message["type"] for message in player.wire_messages if message.get("type") in {"prepare", "volume", "start"}]
            == ["prepare", "volume", "start"],
            player.wire_messages,
        )
        check(prepare_messages[0]["epoch"] == volume[0]["epoch"] == start_messages[0]["epoch"], player.wire_messages)
        check(volume[-1]["left_gain_q16_16"] == volume[-1]["right_gain_q16_16"] == 0, volume)
        check(lms.read_error is None, lms.read_error)
        check(player.error is None, player.error)
        server.wait_players(1)
        wait_until(lambda: player.messages.count("stop") >= 1, 10, "first track did not reach terminal stop")

        # The next tracks play at the level LMS is set to from here on, once it has stood
        gain = 21 * 65536 // 100
        lms.send(audg(gain, gain))
        time.sleep(1.2)

        # Quit during the same pre-Prepare window must cancel the source
        # without sending a terminal command for an epoch the player never saw.
        second_http = HttpFixture(pcm_body(8192), header_delay=1.5)
        second_http_thread = threading.Thread(target=second_http.serve, daemon=True)
        second_http_thread.start()
        stop_count = player.messages.count("stop")
        lms.send(strm_start(second_http.port, b"p3421"))
        time.sleep(0.15)
        check(player.messages.count("prepare") == 1, player.messages)
        lms.send(struct.pack(">H", 5) + b"strmq")
        time.sleep(0.4)
        check(player.messages.count("stop") == stop_count, player.messages)
        check(lms.read_error is None, lms.read_error)

        third_http = HttpFixture(pcm_body(8192))
        third_http_thread = threading.Thread(target=third_http.serve, daemon=True)
        third_http_thread.start()
        lms.send(strm_start(third_http.port, b"p3421"))
        wait_until(lambda: player.messages.count("prepare") == 2, 15, "new Start did not work after pre-Prepare Quit")
        wait_until(lambda: player.messages.count("start") == 2, 15, "new Start did not reach player")
        volume = [message for message in player.wire_messages if message.get("type") == "volume"]
        check(volume[-1]["left_gain_q16_16"] == volume[-1]["right_gain_q16_16"] == gain, volume)
        check(lms.read_error is None, lms.read_error)
        print("PASS LMS audg before Prepare is queued without reconnect; a new output starts at 0 and takes the next level")
    except Exception as error:
        log = server.log_path.read_text(errors="replace") if server is not None else ""
        raise AssertionError(
            f"pre-Prepare LMS control failed: {error}; player_messages={player.messages if player else None!r}; "
            f"player_wire={player.wire_messages if player else None!r}; lms_events={lms.events!r}; "
            f"server_log_tail={log[-6000:]!r}"
        ) from error
    finally:
        http.close()
        if http_thread is not None:
            http_thread.join(timeout=3)
        if second_http is not None:
            second_http.close()
        if second_http_thread is not None:
            second_http_thread.join(timeout=3)
        if third_http is not None:
            third_http.close()
        if third_http_thread is not None:
            third_http_thread.join(timeout=3)
        if player is not None:
            player.close()
        if server is not None:
            server.stop()
        lms.close()
        temporary.cleanup()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, required=True)
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    run(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
