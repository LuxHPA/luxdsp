#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Stress logical group notifications while the LMS reader is slow."""

from __future__ import annotations

import argparse
from pathlib import Path
import socket
import tempfile
import threading
import time

from lms_pipeline import (
    BLOCK_BYTES,
    PCM,
    FakePlayer,
    HttpFixture,
    Server,
    check,
    create_runtime_profile,
    lms_mac,
    pcm_pattern,
    read_client,
    read_frame,
    run_sox,
    strm_flush,
    strm_start,
    wait_until,
)


class RetainedPositionPlayer(FakePlayer):
    """Report one early position, then one jump past every group boundary."""

    def __init__(self, *args: object, low_position: int, **kwargs: object) -> None:
        self.low_position = low_position
        self.low_sent = threading.Event()
        self.jumped = False
        super().__init__(*args, **kwargs)

    def _played(self, now: float) -> int:
        # The output holds what it accepted and plays only up to the scripted
        # position; after the jump it plays whatever it accepts at once.
        if self.jumped:
            return self.accepted_end
        return min(self.accepted_end, self.reported_position)

    def _report(self, *, event: bool = False) -> None:
        # Nothing to report before the first block: the output is still filling.
        with self.output_lock:
            if self.accepted_end == self.start_position:
                return
        super()._report(event=event)

    def jump(self) -> None:
        """Play everything accepted so far: one position update over many boundaries."""
        with self.output_lock:
            self.jumped = True
            epoch = self.epoch
            position = self.accepted_end
        check(epoch is not None, "jump without a prepared epoch")
        self._status(epoch, "playing", position, len(self.received))

    def _audio_loop(self) -> None:
        try:
            check(self.audio is not None, "audio socket was not attached")
            self.audio.settimeout(30)
            granted = BLOCK_BYTES
            low_sent = False
            while not self.stop_event.is_set():
                kind, body = read_frame(self.audio)
                if kind == 1:
                    continue
                check(kind == 2 and len(body) >= 44, f"unexpected audio frame {kind}/{len(body)}")
                check(body[:16].hex() == self.session, "audio session mismatch")
                data = body[44:]
                epoch = str(int.from_bytes(body[16:24], "big"))
                self.received.extend(data)
                self._accept(
                    epoch,
                    int.from_bytes(body[32:40], "big"),
                    int.from_bytes(body[40:44], "big"),
                    len(data),
                )
                if not low_sent and self.accepted_end > self.low_position:
                    buffered = self.accepted_end - self.low_position
                    self._status(
                        epoch,
                        "playing",
                        self.low_position,
                        self.epoch_bytes - int(buffered * self.unit_bytes),
                        buffered,
                    )
                    low_sent = True
                    self.low_sent.set()
                granted += len(data)
                self._send(
                    {
                        "type": "credit",
                        "session": self.session,
                        "epoch": epoch,
                        "total_granted_bytes": str(granted),
                    }
                )
        except (OSError, AssertionError) as error:
            if not self.stop_event.is_set():
                self.error = error


def run_group_notification_stress(root: Path, server_binary: Path, sox: Path) -> None:
    track_count = 140
    frames_per_track = 1024
    sources = [
        pcm_pattern(frames_per_track, 0x01000000 + index * 0x00100000, -0x02000000 - index * 0x00110000)
        for index in range(track_count)
    ]
    expected = run_sox(
        sox,
        [
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
        ],
        b"".join(sources),
    )
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    fixtures = [HttpFixture(source, chunk_delay=0.01) for source in sources]
    threads: list[threading.Thread] = []
    server: Server | None = None
    player: RetainedPositionPlayer | None = None
    lms: socket.socket | None = None
    events: list[bytes] = []
    events_lock = threading.Lock()
    reader_error: BaseException | None = None
    reader_stop = threading.Event()
    try:
        with tempfile.TemporaryDirectory(prefix="luxdsp-group-notifications-") as temporary:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            create_runtime_profile(server, "group-notifications")
            player = RetainedPositionPlayer(
                server,
                "group-notifications",
                expected,
                formats=[PCM],
                low_position=frames_per_track,
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-notifications"), payload[:16])

            def drain_lms() -> None:
                nonlocal reader_error
                try:
                    while not reader_stop.is_set():
                        opcode, payload = read_client(lms)  # type: ignore[arg-type]
                        if opcode == b"STAT":
                            with events_lock:
                                events.append(payload[:4])
                        elif opcode == b"DSCO":
                            raise AssertionError(payload)
                        time.sleep(0.05)
                except (OSError, AssertionError, TypeError) as error:
                    if not reader_stop.is_set():
                        reader_error = error

            lms.settimeout(None)
            reader = threading.Thread(target=drain_lms, daemon=True)
            reader.start()

            for index, fixture in enumerate(fixtures):
                thread = threading.Thread(target=fixture.serve, daemon=True)
                thread.start()
                threads.append(thread)
                lms.sendall(strm_start(fixture.port, b"p3421"))
                wait_until(
                    lambda fixture=fixture: bool(fixture.request),
                    10,
                    f"group source {index} was not opened",
                )
                if index == 0:
                    wait_until(
                        lambda: player is not None and "start" in player.messages,
                        10,
                        f"group first track did not start: {player.messages if player is not None else None!r}",
                    )
                    continue
                # Keep the next STRM inside the actor's group continuation
                # window while letting each real SoX source finish.
                thread.join(timeout=5)
                check(not thread.is_alive(), f"group source {index} fixture did not finish")
                time.sleep(0.05)

            # Every source is read: the stream closes once the player has
            # played what it holds, and the chain flushes the rest.
            check(player is not None, "player missing")
            player.jump()
            # As squeezelite-R2, the output ends once, after the last track.
            wait_until(
                lambda: all(
                    events.count(code) == track_count
                    for code in (b"STMc", b"STMs", b"STMd")
                )
                and events.count(b"STMu") == 1,
                30,
                f"group notifications incomplete: {events!r}; reader_error={reader_error!r}",
            )
            with events_lock:
                observed = list(events)
            check(reader_error is None, reader_error)
            for code in (b"STMc", b"STMs", b"STMd"):
                check(observed.count(code) == track_count, (code, observed.count(code)))
            check(player is not None and bytes(player.received) == expected, (len(player.received), len(expected)))
            check(player is not None and player.error is None, repr(player.error if player else None))
            check(observed.count(b"STMu") == 1, observed.count(b"STMu"))
            last_start = max(index for index, code in enumerate(observed) if code == b"STMs")
            check(observed.index(b"STMu") > last_start, observed)

            # Flush is checked on a fresh epoch once the group has ended, so
            # it leaves the group notification counts above untouched.
            wait_until(lambda: player is not None and "stop" in player.messages, 10, player.messages)
            flush_source = HttpFixture(pcm_pattern(frames_per_track, 0x5A000000, -0x6A000000))
            flush_thread = threading.Thread(target=flush_source.serve, daemon=True)
            flush_thread.start()
            threads.append(flush_thread)
            before_prepare = player.messages.count("prepare") if player is not None else 0
            lms.sendall(strm_start(flush_source.port, b"p3421"))
            wait_until(lambda: bool(flush_source.request), 10, "flush responsiveness source was not opened")
            wait_until(
                lambda: player is not None and player.messages.count("prepare") > before_prepare,
                10,
                f"replacement Prepare missing after group stress: {player.messages if player is not None else None!r}",
            )
            before_flush = player.messages.count("flush") if player is not None else 0
            lms.sendall(strm_flush())
            wait_until(
                lambda: player is not None and player.messages.count("flush") > before_flush,
                10,
                f"Flush was not forwarded after group stress: {player.messages if player is not None else None!r}",
            )
            wait_until(lambda: player is not None and "flushed" in player.sent_messages, 10, player.sent_messages)
            print(f"PASS group notifications {track_count} tracks exact STMs, one STMu and Flush responsiveness")
    except Exception as error:
        if server is not None and server.log_path.exists():
            print(f"server_log_tail={server.log_path.read_text(errors='replace')[-8000:]}")
        raise error
    finally:
        reader_stop.set()
        lms_listener.close()
        if lms is not None:
            try:
                lms.close()
            except OSError:
                pass
        for fixture in fixtures:
            fixture.close()
        for thread in threads:
            thread.join(timeout=5)
        if player is not None:
            player.close()
        if server is not None:
            try:
                server.stop()
            except FileNotFoundError:
                pass


def run_flush_with_pending_stat_case(root: Path, server_binary: Path, sox: Path) -> None:
    """Flush must reach the player before a slow LMS STAT reader drains old events."""
    track_count = 100
    frames_per_track = 1024
    sources = [
        pcm_pattern(frames_per_track, 0x31000000 + index * 0x00080000, -0x42000000 - index * 0x00090000)
        for index in range(track_count)
    ]
    expected = run_sox(
        sox,
        [
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
            "-t", "raw", "-e", "signed-integer", "-b", "32", "-r", "48000", "-c", "2", "-L", "-",
        ],
        b"".join(sources),
    )
    lms_listener = socket.socket()
    lms_listener.bind(("127.0.0.1", 0))
    lms_listener.listen(1)
    lms_port = int(lms_listener.getsockname()[1])
    fixtures = [HttpFixture(source, chunk_delay=0.01) for source in sources]
    threads: list[threading.Thread] = []
    server: Server | None = None
    player: RetainedPositionPlayer | None = None
    lms: socket.socket | None = None
    events: list[bytes] = []
    events_lock = threading.Lock()
    reader_error: BaseException | None = None
    reader_stop = threading.Event()
    try:
        with tempfile.TemporaryDirectory(prefix="luxdsp-group-flush-pending-") as temporary:
            server = Server(root, server_binary, Path(temporary), lms_port, sox)
            create_runtime_profile(server, "group-flush-pending")
            player = RetainedPositionPlayer(
                server,
                "group-flush-pending",
                expected,
                formats=[PCM],
                low_position=frames_per_track,
            )
            server.wait_players(1)
            lms, _ = lms_listener.accept()
            lms.settimeout(5)
            lms.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1024)
            opcode, payload = read_client(lms)
            check(opcode == b"HELO" and payload[2:8] == lms_mac("group-flush-pending"), payload[:16])

            def drain_lms() -> None:
                nonlocal reader_error
                try:
                    while not reader_stop.is_set():
                        opcode, payload = read_client(lms)  # type: ignore[arg-type]
                        if opcode == b"STAT":
                            with events_lock:
                                events.append(payload[:4])
                        elif opcode == b"DSCO":
                            raise AssertionError(payload)
                        time.sleep(0.2)
                except (OSError, AssertionError, TypeError) as error:
                    if not reader_stop.is_set():
                        reader_error = error

            lms.settimeout(None)
            reader = threading.Thread(target=drain_lms, daemon=True)
            reader.start()
            for index, fixture in enumerate(fixtures):
                thread = threading.Thread(target=fixture.serve, daemon=True)
                thread.start()
                threads.append(thread)
                lms.sendall(strm_start(fixture.port, b"p3421"))
                wait_until(
                    lambda fixture=fixture: bool(fixture.request),
                    10,
                    f"pending-STAT group source {index} was not opened",
                )
                if index == 0:
                    wait_until(
                        lambda: player is not None and "start" in player.messages,
                        10,
                        f"pending-STAT first track did not start: {player.messages if player is not None else None!r}",
                    )
                    continue
                thread.join(timeout=5)
                check(not thread.is_alive(), f"pending-STAT source {index} fixture did not finish")
                time.sleep(0.05)

            check(player is not None, "player missing")
            player.jump()

            def pending_snapshot() -> tuple[int, int, int, int]:
                with events_lock:
                    return tuple(events.count(code) for code in (b"STMc", b"STMs", b"STMd", b"STMu"))

            wait_until(
                lambda: pending_snapshot()[0] > 0
                and pending_snapshot()[3] < track_count
                and "session report backlog reached bounded capacity" not in server.log_path.read_text(errors="replace"),
                10,
                f"STAT delivery never showed a live pending backlog: {pending_snapshot()!r}",
            )
            pending_at_flush = pending_snapshot()
            check(pending_at_flush[3] < track_count, pending_at_flush)
            check(reader_error is None, reader_error)

            replacement = HttpFixture(pcm_pattern(frames_per_track, 0x5A000000, -0x6A000000))
            replacement_thread = threading.Thread(target=replacement.serve, daemon=True)
            replacement_thread.start()
            threads.append(replacement_thread)
            before_flush = player.messages.count("flush") if player is not None else 0
            before_prepare = player.messages.count("prepare") if player is not None else 0
            started = time.monotonic()
            lms.sendall(strm_flush() + strm_start(replacement.port, b"p3421"))
            wait_until(
                lambda: player is not None and player.messages.count("flush") > before_flush,
                10,
                f"Flush was not forwarded with pending STATs: {player.messages if player is not None else None!r}",
            )
            wait_until(
                lambda: player is not None and player.messages.count("prepare") > before_prepare,
                10,
                f"replacement Prepare was not forwarded with pending STATs: {player.messages if player is not None else None!r}",
            )
            elapsed = time.monotonic() - started
            check(elapsed < 10, elapsed)
            check(replacement.request, "replacement source was not opened")
            check(player is not None and player.error is None, repr(player.error if player else None))
            print(
                f"PASS Flush with pending STAT backlog ({pending_at_flush[3]}/{track_count} STMu observed; {elapsed:.2f}s)"
            )
    except Exception as error:
        if server is not None and server.log_path.exists():
            print(f"pending_flush_server_log_tail={server.log_path.read_text(errors='replace')[-8000:]}")
        raise error
    finally:
        reader_stop.set()
        lms_listener.close()
        if lms is not None:
            try:
                lms.close()
            except OSError:
                pass
        for fixture in fixtures:
            fixture.close()
        for thread in threads:
            thread.join(timeout=5)
        if player is not None:
            player.close()
        if server is not None:
            try:
                server.stop()
            except FileNotFoundError:
                pass


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    run_group_notification_stress(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())
    run_flush_with_pending_stat_case(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
