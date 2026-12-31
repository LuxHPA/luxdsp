#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""The queue LuxDSP keeps for a music server that only gives files: what the player shows is what it plays."""

from __future__ import annotations

import argparse
from collections.abc import Iterator
from contextlib import ExitStack, contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import struct
import tempfile
import threading
import time
from typing import Any
from urllib.parse import parse_qs

from lms_pipeline import (
    BIT_PERFECT,
    PCM,
    FakePlayer,
    Server,
    check,
    free_port,
    pcm_pattern,
    run_sox,
    set_conversion,
    wait_until,
)

RATE = 48_000
FRAME_BYTES = 8


class Song:
    """A song named by a letter, which its samples carry: `held` seconds of audio out of the `declared` ones."""

    def __init__(self, letter: str, held: float, declared: float | None = None) -> None:
        self.letter = letter
        self.duration = declared or held
        self.pcm = pcm_pattern(int(held * RATE), ord(letter) << 24, 0)
        size = int(self.duration * RATE) * FRAME_BYTES
        self.suffix = "wav"
        self.file = (
            b"RIFF" + struct.pack("<I", 36 + size) + b"WAVEfmt "
            + struct.pack("<IHHIIHH", 16, 1, 2, RATE, RATE * FRAME_BYTES, FRAME_BYTES, 32)
            + b"data" + struct.pack("<I", size) + self.pcm
        )


def flac_song(letter: str, seconds: float, sox: Path, kept: float, zeros: float = 0) -> Song:
    """A song whose FLAC file keeps the first `kept` of its bytes, then holds zeros for the share `zeros`."""
    song = Song(letter, seconds)
    raw = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-r", str(RATE), "-c", "2", "-L", "-"]
    flac = run_sox(sox, [*raw, "-b", "16", "-t", "flac", "-"], song.pcm)
    song.suffix = "flac"
    song.file = flac[: int(len(flac) * kept)] + bytes(int(len(flac) * zeros))
    return song


class MusicServer(ThreadingHTTPServer):
    """A server with the OpenSubsonic interface and one album."""

    daemon_threads = True

    def __init__(self, songs: list[Song]) -> None:
        self.songs = {song.letter: song for song in songs}
        super().__init__(("127.0.0.1", 0), MusicServerHandler)


class MusicServerHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *_: object) -> None:
        pass

    def do_POST(self) -> None:
        form = parse_qs(self.rfile.read(int(self.headers["Content-Length"])).decode())
        method = self.path.rsplit("/", 1)[1]
        songs: dict[str, Song] = self.server.songs  # type: ignore[attr-defined]
        if method == "stream":
            self._send_file(songs[form["id"][0]])
            return
        answer: dict[str, Any] = {"status": "ok"}
        if method == "getAlbum":
            answer["album"] = {"id": "album", "name": "Album", "song": [self._song(song) for song in songs.values()]}
        elif method == "getSong":
            answer["song"] = self._song(songs[form["id"][0]])
        self._answer(200, "application/json", json.dumps({"subsonic-response": answer}).encode())

    @staticmethod
    def _song(song: Song) -> dict[str, Any]:
        return {"id": song.letter, "title": song.letter, "duration": song.duration, "suffix": song.suffix}

    def _send_file(self, song: Song) -> None:
        asked = self.headers.get("Range")
        if asked is None:
            self._answer(200, "audio/x-wav", song.file)
            return
        first = int(asked.removeprefix("bytes=").removesuffix("-"))
        size = len(song.file)
        if first < size:
            self._answer(206, "audio/x-wav", song.file[first:], f"bytes {first}-{size - 1}/{size}")
        else:
            self._answer(416, "audio/x-wav", b"", f"bytes */{size}")

    def _answer(self, status: int, kind: str, body: bytes, content_range: str | None = None) -> None:
        try:
            self.send_response(status)
            self.send_header("Content-Type", kind)
            self.send_header("Content-Length", str(len(body)))
            if content_range is not None:
                self.send_header("Content-Range", content_range)
            self.end_headers()
            self.wfile.write(body)
        except OSError:
            # LuxDSP closes a file it no longer reads
            self.close_connection = True


class QueuePlayer(FakePlayer):
    """A player that knows which song it plays, and that can keep its position to itself. As LuxPlayer, it reports
    `buffering` until it has audio."""

    silent = False

    def _report(self, *, event: bool = False) -> None:
        with self.output_lock:
            if self.silent:
                return
            if self.state != "playing" or self.accepted_end > self.start_position:
                super()._report(event=event)
            elif time.monotonic() - self.last_report >= self.heartbeat:
                self._status(self.epoch, "buffering", self.start_position, 0)

    def playing(self) -> str | None:
        """The letter of the sample the output plays now."""
        with self.output_lock:
            if self.state not in ("playing", "draining"):
                return None
            last = self._played(time.monotonic()) - 1
            for epoch, position, data in reversed(self.blocks):
                if epoch == self.epoch and position <= last < position + len(data) // FRAME_BYTES:
                    return chr(data[(last - position) * FRAME_BYTES + 3])
        return None


class QueueRun:
    """A player that plays the album, and what it played and showed."""

    def __init__(self, server: Server, player: QueuePlayer) -> None:
        self.server = server
        self.player = player
        self.seen: list[tuple[str, str | None, str | None]] = []
        self.route = f"/api/player/{player.player_id}"

    def send(self, kind: str, **values: Any) -> None:
        status, body, _ = self.server.request("POST", f"{self.route}/command", {"kind": kind, **values})
        check(status == 204, (status, body))

    def play(self) -> None:
        album = {"ref": "album:album", "action": "play_now"}
        status, body, _ = self.server.request("POST", f"{self.route}/play", album)
        check(status == 200, (status, body))

    def snapshot(self) -> dict[str, Any]:
        status, body, _ = self.server.request("GET", self.route)
        check(status == 200, (status, body))
        return json.loads(body)

    def look(self) -> tuple[str, str | None, str | None]:
        """What the player does and shows, and the song it plays; `seen` keeps each change."""
        shown = self.snapshot()
        now = shown["now_playing"]
        look = (shown["player"]["state"], now and now["line1"], self.player.playing())
        if not self.seen or self.seen[-1] != look:
            self.seen.append(look)
        return look

    def until(self, state: str, shown: str, played: str | None, timeout: float = 15) -> None:
        deadline = time.monotonic() + timeout
        while self.look() != (state, shown, played):
            check(time.monotonic() < deadline, f"no {(state, shown, played)}: {self.seen}")
            time.sleep(0.02)

    def check_shown(self, late: float) -> None:
        """Looks at the queue to its end: a song may show under the title of another for `late` seconds."""
        wrong: float | None = None
        deadline = time.monotonic() + 30
        while True:
            state, shown, played = self.look()
            if state == "stopped":
                return
            now = time.monotonic()
            check(now < deadline, f"the queue did not end: {self.seen}")
            wrong = None if played in (None, shown) else wrong or now
            check(wrong is None or now - wrong < late, f"{played} plays as {shown}: {self.seen}")
            time.sleep(0.02)


@contextmanager
def queue_run(root: Path, server_binary: Path, sox: Path, name: str, songs: list[Song]) -> Iterator[QueueRun]:
    """A `QueueRun` of an album of `songs`, playing its first one."""
    with tempfile.TemporaryDirectory(prefix=f"luxdsp-queue-{name}-") as temporary, ExitStack() as cleanup:
        music = MusicServer(songs)
        cleanup.callback(music.server_close)
        threading.Thread(target=music.serve_forever, daemon=True).start()
        cleanup.callback(music.shutdown)
        server = Server(root, server_binary, Path(temporary), free_port(), sox)
        cleanup.callback(server.stop)
        status, body, _ = server.request("GET", "/api/settings")
        source = {
            "kind": "opensubsonic",
            "address": f"http://127.0.0.1:{music.server_port}/",
            "credentials": {"username": "user", "password": "test"},
            "accepted_certificate": None,
            "libraries": [],
        }
        status, body, _ = server.request("PUT", "/api/settings", {**json.loads(body), "source": source})
        check(status == 200, (status, body))
        set_conversion(server, name, BIT_PERFECT)
        player = QueuePlayer(server, name, b"", formats=[PCM], buffer_seconds=2)
        cleanup.callback(player.close)
        run = QueueRun(server, player)
        wait_until(lambda: server.request("GET", run.route)[0] == 200, 10, "the player has no queue")
        try:
            run.play()
            run.until("playing", songs[0].letter, songs[0].letter)
            yield run
            check(player.error is None, player.error)
        except Exception as error:
            log = server.log_path.read_text(errors="replace")
            raise AssertionError(f"{name}: {error}; log={log[-6000:]}") from error


def received(run: QueueRun) -> list[bytes]:
    """The samples the player received, by epoch."""
    epochs: dict[str, bytes] = {}
    for epoch, _, data in run.player.blocks:
        epochs[epoch] = epochs.get(epoch, b"") + data
    return list(epochs.values())


def run_gapless(root: Path, server_binary: Path, sox: Path) -> None:
    songs = [Song("A", 3), Song("B", 2), Song("C", 2)]
    with queue_run(root, server_binary, sox, "gapless", songs) as run:
        run.check_shown(0.6)
        check(received(run) == [b"".join(song.pcm for song in songs)], "the samples of the songs changed")
        states = [state for state, _, _ in run.seen]
        check("loading" not in states[states.index("playing") :], run.seen)
    print("PASS queue gapless: one stream with the exact samples of three songs, each under its title")


def run_seek(root: Path, server_binary: Path, sox: Path, name: str, first: Song, seconds: float) -> None:
    """A seek past the audio of the first song goes on to the next one, which then ends."""
    songs = [first, Song("B", 3), Song("C", 2)]
    with queue_run(root, server_binary, sox, name, songs) as run:
        run.send("seek", seconds=seconds)
        run.until("playing", "B", "B")
        run.check_shown(0.6)
        check(received(run)[-1] == songs[1].pcm + songs[2].pcm, "the samples of the next songs changed")
    print(f"PASS queue {name}: the next songs play under their titles")


def run_seek_end(root: Path, server_binary: Path, sox: Path) -> None:
    run_seek(root, server_binary, sox, "seek-end", Song("A", 20), 20)


def run_seek_last_sample(root: Path, server_binary: Path, sox: Path) -> None:
    run_seek(root, server_binary, sox, "seek-last-sample", Song("A", 20), 19.99999)


def run_seek_cut_wav(root: Path, server_binary: Path, sox: Path) -> None:
    run_seek(root, server_binary, sox, "seek-cut-wav", Song("A", 6, 20), 17)


def run_seek_cut_flac(root: Path, server_binary: Path, sox: Path) -> None:
    run_seek(root, server_binary, sox, "seek-cut-flac", flac_song("A", 20, sox, 0.3), 17)


def run_seek_last_song(root: Path, server_binary: Path, sox: Path) -> None:
    """A seek past the audio of the last song, of a file cut short and to its end, stops the queue."""
    with queue_run(root, server_binary, sox, "seek-last", [Song("A", 6, 20), Song("B", 6, 20)]) as run:
        run.send("next")
        run.until("playing", "B", "B")
        run.send("seek", seconds=17)
        run.until("stopped", "B", None)
        run.send("play")
        run.until("playing", "B", "B")
        run.send("seek", seconds=20)
        run.until("stopped", "B", None)
    print("PASS queue seek past the audio of the last song: the queue stops")


def run_removed_as_it_starts(root: Path, server_binary: Path, sox: Path) -> None:
    """A song removed after the player entered it, and before its position tells so, gives way to the next one."""
    with queue_run(root, server_binary, sox, "removed", [Song("A", 3), Song("B", 8), Song("C", 2)]) as run:
        player = run.player
        wait_until(lambda: player._played(time.monotonic()) >= 2.7 * RATE, 10, "the first song did not go on")
        player.silent = True
        wait_until(lambda: player.playing() == "B", 5, "the player did not enter the next song")
        run.send("remove_from_queue", index=1)
        time.sleep(0.1)
        player.silent = False
        run.until("playing", "C", "C", 3)
        run.check_shown(0.6)
    print("PASS queue song removed as it starts: the next one takes its place")


def run_next_fails(root: Path, server_binary: Path, sox: Path) -> None:
    """A song that cannot be decoded is told by its own title, once, and the one after it plays."""
    songs = [Song("A", 4), flac_song("B", 3, sox, 0.01, 0.5), Song("C", 2)]
    with queue_run(root, server_binary, sox, "failed", songs) as run:
        run.until("playing", "C", "C")
        failed = run.snapshot()["failed"]
        check((failed["id"], failed["title"]) == (1, "B"), failed)
        run.check_shown(0.6)
    print("PASS queue song that fails: told once by its title, and the next one plays")


CASES = {
    "gapless": run_gapless,
    "seek-end": run_seek_end,
    "seek-last-sample": run_seek_last_sample,
    "seek-cut-wav": run_seek_cut_wav,
    "seek-cut-flac": run_seek_cut_flac,
    "seek-last-song": run_seek_last_song,
    "removed": run_removed_as_it_starts,
    "failed": run_next_fails,
}


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    parser.add_argument("--case", choices=CASES, action="append", help="a case to run, all by default")
    args = parser.parse_args()
    for case in args.case or CASES:
        CASES[case](args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
