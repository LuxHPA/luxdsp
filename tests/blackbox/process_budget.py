#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box liveness check for encoded continuations with a single pipeline."""

from __future__ import annotations

import argparse
from pathlib import Path
import socket
import struct
import sys
import tempfile
import threading
import time

TEST_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(TEST_DIR))

from lms_pipeline import (  # noqa: E402
    AUDIO_PATH,
    FakePlayer,
    HttpFixture,
    PCM,
    PlayerSocket,
    Server,
    check,
    control,
    create_runtime_profile,
    lms_mac,
    read_client,
    read_control,
    read_control_expected,
    run_sox,
    strm_start,
    wait_until,
)


class GatedHttpFixture:
    """Real encoded HTTP source that pauses after a valid decoder prefix."""

    def __init__(self, body: bytes, prefix_bytes: int = 8192) -> None:
        self.body = body
        self.prefix = body[:prefix_bytes]
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.request = b""
        self.error: BaseException | None = None
        self.release = threading.Event()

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
                connection.sendall(
                    b"HTTP/1.1 200 OK\r\nContent-Type: audio/flac\r\n"
                    b"Transfer-Encoding: chunked\r\n\r\n"
                )
                connection.sendall(f"{len(self.prefix):x}\r\n".encode())
                connection.sendall(self.prefix + b"\r\n")
                self.release.wait(20)
                remainder = self.body[len(self.prefix) :]
                if remainder:
                    connection.sendall(f"{len(remainder):x}\r\n".encode())
                    connection.sendall(remainder + b"\r\n")
                connection.sendall(b"0\r\n\r\n")
        except BaseException as error:
            if not self.release.is_set():
                self.error = error

    def close(self) -> None:
        self.release.set()
        self.listener.close()


class BudgetFakePlayer(FakePlayer):
    """Keep the player reader alive while a valid budget waiter is queued."""

    SOCKET_TIMEOUT = 30

    def attach(self) -> None:
        self.audio = PlayerSocket(self.server.http_port, AUDIO_PATH, self.SOCKET_TIMEOUT)
        self.audio.sendall(
            control({"type": "attach_audio", "session": self.session, "audio_token": self.token})
        )
        check(read_control(self.audio, "audio_attached")["session"] == self.session, "AudioAttached")
        check(
            read_control_expected(self.control, "session_ready")["session"] == self.session,
            "SessionReady",
        )
        self.audio.settimeout(self.SOCKET_TIMEOUT)
        self.control.settimeout(self.SOCKET_TIMEOUT)
        self.control_thread = threading.Thread(target=self._control_loop, daemon=True)
        self.audio_thread = threading.Thread(target=self._audio_loop, daemon=True)
        self.control_thread.start()
        self.audio_thread.start()


def encoded_source(sox: Path, body: bytes) -> bytes:
    return run_sox(
        sox,
        [
            "-t",
            "raw",
            "-e",
            "signed-integer",
            "-b",
            "32",
            "-r",
            "48000",
            "-c",
            "2",
            "-L",
            "-",
            "-t",
            "flac",
            "-",
        ],
        body,
    )


def codec_safe_pcm_pattern(frame_count: int, left_start: int, right_start: int) -> bytes:
    return b"".join(
        struct.pack("<ii", left_start + index * 0x100, right_start - index * 0x300)
        for index in range(frame_count)
    )


def capacity_waiting(server: Server, player_id: str) -> bool:
    players = {player["id"]: player for player in server.players()}
    return players.get(player_id, {}).get("capacity_wait") is True


def run_encoded_continuation_case(root: Path, server_binary: Path, sox: Path) -> None:
    first_a = codec_safe_pcm_pattern(32768, 0x01000000, -0x02000000)
    second_a = codec_safe_pcm_pattern(2048, 0x03000000, -0x04000000)
    first_b = codec_safe_pcm_pattern(32768, 0x11000000, -0x12000000)
    second_b = codec_safe_pcm_pattern(2048, 0x13000000, -0x14000000)
    encoded_a1 = encoded_source(sox, first_a)
    encoded_a2 = encoded_source(sox, second_a)
    encoded_b1 = encoded_source(sox, first_b)
    encoded_b2 = encoded_source(sox, second_b)

    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(4)
    lms_port = int(lms_listener.getsockname()[1])
    fixtures = [
        GatedHttpFixture(encoded_a1),
        HttpFixture(encoded_a2),
        GatedHttpFixture(encoded_b1),
        HttpFixture(encoded_b2),
    ]
    threads: list[threading.Thread] = []
    server: Server | None = None
    players: list[BudgetFakePlayer] = []
    lms_sockets: list[socket.socket] = []
    with tempfile.TemporaryDirectory(prefix="luxdsp-process-budget-") as temporary:
        try:
            server = Server(
                root,
                server_binary,
                Path(temporary),
                lms_port,
                sox,
                max_pipelines=1,
            )
            by_player: dict[bytes, socket.socket] = {}
            lms_listener.settimeout(10)
            for player_index, player_id in enumerate(("budget-a", "budget-b"), start=1):
                create_runtime_profile(server, player_id)
                players.append(
                    BudgetFakePlayer(
                        server,
                        player_id,
                        b"",
                        formats=[PCM],
                        eos_targets=[len(first_a) + len(second_a)],
                    )
                )
                connection, _ = lms_listener.accept()
                connection.settimeout(5)
                opcode, payload = read_client(connection)
                check(opcode == b"HELO", (opcode, payload[:32]))
                by_player[payload[2:8]] = connection
                lms_sockets.append(connection)
                server.wait_players(player_index)
            check(set(by_player) == {lms_mac("budget-a"), lms_mac("budget-b")}, by_player)
            lms_a = by_player[lms_mac("budget-a")]
            lms_b = by_player[lms_mac("budget-b")]

            for fixture in fixtures:
                thread = threading.Thread(target=fixture.serve, daemon=True)
                thread.start()
                threads.append(thread)

            # Establish A's first decoder before submitting B: simultaneous
            # STRM starts do not define which player reaches the FIFO first.
            lms_a.sendall(strm_start(fixtures[0].port, b"f0000"))
            wait_until(lambda: players[0].messages.count("start") >= 1, 10, players[0].messages)
            wait_until(lambda: bool(fixtures[0].request), 10, "A first encoded source was not opened")
            check(players[0].error is None, players[0].error)
            check(threads[0].is_alive(), "A first source completed before the FIFO barrier")

            # B must be visibly waiting before A's continuation is submitted.
            lms_b.sendall(strm_start(fixtures[2].port, b"f0000"))
            wait_until(lambda: bool(fixtures[2].request), 10, "B first encoded source was not opened")
            wait_until(
                lambda: capacity_waiting(server, "budget-b"),
                10,
                "B queued capacity diagnostic was not published",
            )
            check(players[1].messages.count("start") == 0, players[1].messages)
            check(players[1].error is None, players[1].error)
            check(threads[0].is_alive(), "A first source completed before A continuation")
            check(threads[2].is_alive(), "B first source completed before the FIFO barrier")

            # A's continuation must join A's stream while B is still queued
            # for the only pipeline.
            lms_a.sendall(strm_start(fixtures[1].port, b"f0000"))
            fixtures[0].release.set()
            wait_until(lambda: bool(fixtures[1].request), 10, "A continuation source was not opened")
            check(players[1].messages.count("start") == 0, players[1].messages)
            check(threads[2].is_alive(), "B first source completed before A continuation progressed")
            wait_until(
                lambda: len(players[0].received) >= len(first_a) + len(second_a),
                15,
                len(players[0].received),
            )
            check(players[0].error is None, players[0].error)
            check(players[1].error is None, players[1].error)
            wait_until(lambda: players[0].messages.count("end_of_stream") >= 1, 30, players[0].messages)
            wait_until(lambda: players[1].messages.count("start") >= 1, 30, players[1].messages)
            wait_until(
                lambda: not capacity_waiting(server, "budget-b"),
                10,
                "B capacity diagnostic did not clear after Start",
            )
            lms_b.sendall(strm_start(fixtures[3].port, b"f0000"))
            fixtures[2].release.set()

            deadline = time.monotonic() + 30
            while time.monotonic() < deadline:
                if all(player.messages.count("end_of_stream") >= 1 for player in players):
                    break
                time.sleep(0.05)
            check(
                all(player.messages.count("start") == 1 for player in players),
                [player.messages for player in players],
            )
            check(
                all(player.messages.count("end_of_stream") == 1 for player in players),
                [player.messages for player in players],
            )
            check(
                bytes(players[0].received) == first_a + second_a,
                (
                    len(players[0].received),
                    next(
                        (
                            index
                            for index, (actual, expected) in enumerate(
                                zip(players[0].received, first_a + second_a)
                            )
                            if actual != expected
                        ),
                        None,
                    ),
                ),
            )
            check(
                bytes(players[1].received) == first_b + second_b,
                (
                    len(players[1].received),
                    next(
                        (
                            index
                            for index, (actual, expected) in enumerate(
                                zip(players[1].received, first_b + second_b)
                            )
                            if actual != expected
                        ),
                        None,
                    ),
                ),
            )
            check(all(fixture.error is None for fixture in fixtures), [fixture.error for fixture in fixtures])
            check(all(player.error is None for player in players), [player.error for player in players])
            print("PASS encoded multiplayer continuations remain live and preserve PCM")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(
                f"encoded continuation failed: {error}; "
                f"player_messages={[player.messages for player in players]!r}; "
                f"player_errors={[player.error for player in players]!r}; "
                f"player_received={[len(player.received) for player in players]!r}; "
                f"fixture_threads={[thread.is_alive() for thread in threads]!r}; "
                f"server_log_tail={log[-6000:]!r}"
            ) from error
        finally:
            for fixture in fixtures:
                fixture.close()
            for thread in threads:
                thread.join(timeout=5)
            for connection in lms_sockets:
                try:
                    connection.close()
                except OSError:
                    pass
            lms_listener.close()
            for player in players:
                player.close()
            if server is not None:
                server.stop()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    root = args.cwd.resolve()
    server_binary = (args.server or root / "publish/luxdsp").resolve()
    check(server_binary.is_file() and server_binary.stat().st_mode & 0o111, server_binary)
    check(args.sox.is_file() and args.sox.stat().st_mode & 0o111, args.sox)
    run_encoded_continuation_case(root, server_binary, args.sox.resolve())


if __name__ == "__main__":
    main()
