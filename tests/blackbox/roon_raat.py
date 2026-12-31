#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Fake Roon Core -> RAAT endpoint of a real LuxDSP -> LuxPlayer middleware -> stdout acceptance case. DSD goes to fake
players: one that takes the bitstream and one that takes PCM.

The fake Core sends the endpoint script of the luxroonbroker tests. On macOS the server runs in a sandbox without
outgoing UDP, so that no Roon of the network hears of the endpoint."""

from __future__ import annotations

import argparse
import bisect
import json
import os
from pathlib import Path
import random
import re
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time

TESTS = Path(__file__).resolve().parent
sys.path.insert(0, str(TESTS))

from lms_pipeline import PCM, FakePlayer, Server, check, dff_payload, dsd_format, run_sox, wait_until  # noqa: E402
from server_player_e2e import OutputCapture, configure_player, spawn_player, stop_player  # noqa: E402

FRAME_BYTES = 8
SCRIPT = TESTS.parents[2] / "luxroonbroker/LuxHPA.RoonBroker.Tests/Fixtures/endpoint.lua"
WORDS = (
    "local words = {} function words.split(text) local list = {} "
    "for word in text:gmatch('%S+') do list[#list + 1] = word end return list end return words"
)
STREAM_SECONDS = 20
DSD_RATES = [2_822_400 << power for power in range(5)]
DSD_SILENCE = b"\x69"


class CoreLink:
    """A connection of the Core: requests and responses in JSON, commands and answers of the script in words."""

    def __init__(self, port: int) -> None:
        self.socket = socket.create_connection(("127.0.0.1", port), timeout=15)
        self.last_id = 0

    def send(self, kind: int, body: bytes) -> None:
        self.socket.sendall(struct.pack(">II", 8 + len(body), kind) + body)

    def receive(self) -> tuple[int, bytes]:
        size, kind = struct.unpack(">II", self._exactly(8))
        return kind, self._exactly(size - 8)

    def _exactly(self, size: int) -> bytes:
        data = b""
        while len(data) < size:
            chunk = self.socket.recv(size - len(data))
            if not chunk:
                raise EOFError("the endpoint closed the connection")
            data += chunk
        return data

    def request(self, **fields: object) -> None:
        self.last_id += 1
        self.send(0x80000001, struct.pack(">I", self.last_id) + json.dumps(fields).encode())

    def response(self) -> dict[str, object]:
        kind, body = self.receive()
        check(kind == 0x80000002, (hex(kind), body[:200]))
        return json.loads(body[5:])

    def command(self, text: str) -> None:
        self.send(1, text.encode())

    def answer(self, expected: str) -> list[str]:
        """The words after `expected` in its next answer; the signal path and the volume come on their own."""
        while True:
            kind, body = self.receive()
            check(kind == 2, (hex(kind), body[:200]))
            words = body.decode().split(" ")
            if words[0] == expected:
                return words[1:]
            check(words[0] in ("path", "volume", "closed"), (expected, body))

    def close(self) -> None:
        self.socket.close()


class PacedOutput(OutputCapture):
    """Reads the stdout of the player at the pace of a DAC and gives its frames that are not silence, as left and right,
    each with its index and the instant at which it was read."""

    def __init__(self, player: subprocess.Popen[bytes], rate: int) -> None:
        super().__init__()
        self.player = player
        self.rate = rate
        self.reads: list[tuple[int, float]] = []
        self.thread = threading.Thread(target=self._drain, daemon=True)
        self.thread.start()

    def _drain(self) -> None:
        stdout = self.player.stdout
        check(stdout is not None, "player stdout pipe missing")
        due = time.monotonic()
        while chunk := os.read(stdout.fileno(), 4096):
            now = time.monotonic()
            self.reads.append((self.frame_count, now))
            self.append(chunk)
            due = max(due, now - 0.05) + len(chunk) / FRAME_BYTES / self.rate
            time.sleep(max(0.0, due - time.monotonic()))

    def heard(self, index: int) -> float:
        """The instant of a frame: that of the read it came with."""
        return self.reads[bisect.bisect_right(self.reads, (index, float("inf"))) - 1][1]

    def take(self) -> list[tuple[int, float, int, int]]:
        """The frames heard since the last call."""
        with self.lock:
            frames, self.frames = self.frames, []
        return [(index, self.heard(index), *struct.unpack("<ii", frame)) for index, frame in frames]

    def wait(self, count: int, timeout: float, why: str) -> None:
        wait_until(lambda: len(self.frames) >= count, timeout, why)


class Feed:
    """The audio connection of a stream. `send` makes the samples of a PCM one, whose sample n is n + `base` on the left
    and its opposite on the right."""

    def __init__(self, port: int, bits: int, channels: int, base: int) -> None:
        self.socket = socket.create_connection(("127.0.0.1", port), timeout=15)
        self.bits, self.channels, self.base = bits, channels, base
        self.sample = 0
        self.socket.sendall(struct.pack(">Bq", 3, 0))

    def send(self, count: int) -> None:
        size = self.bits // 8
        data = bytearray()
        for value in range(self.sample + self.base, self.sample + self.base + count):
            data += value.to_bytes(size, "little", signed=True)
            if self.channels == 2:
                data += (-value).to_bytes(size, "little", signed=True)
        self.write(count, data)

    def write(self, count: int, data: bytes) -> None:
        self.socket.sendall(struct.pack(">BII", 0, count, len(data)) + data)
        self.sample += count

    def send_dsd(self, data: bytes) -> None:
        """Stereo DSD in the pieces of the Core, whose scripts have little memory."""
        for piece in range(0, len(data), 60_000):
            part = data[piece : piece + 60_000]
            self.write(len(part) * 4, part)


def endpoint_port(server: Server) -> int:
    """The port of the manager, which only this server's process tells: the discovery stays silent."""
    ports: list[str] = []

    def listening() -> bool:
        listed = subprocess.run(
            ["lsof", "-a", "-nP", "-p", str(server.process.pid), "-iTCP:9200-9250", "-sTCP:LISTEN", "-Fn"],
            capture_output=True, text=True, check=False,
        ).stdout
        ports[:] = re.findall(r"^n.*:(\d+)$", listed, re.MULTILINE)
        return bool(ports)

    wait_until(listening, 10, "the endpoint did not open")
    check(len(ports) == 1, ports)
    return int(ports[0])


def open_device(manager: CoreLink, listed: dict[str, object]) -> int:
    """Enables the device and returns its port."""
    manager.request(request="enable_device", subscription_id="enable", device_id=listed["device_id"])
    port = 0
    while True:
        response = manager.response()
        if response["status"] == "DeviceChanged":
            port = response["device"]["discovery_data"]["tcp_port"]
        else:
            check(response["status"] == "Success" and port, response)
            return port


def open_session(port: int) -> CoreLink:
    device = CoreLink(port)
    for name, module, script in (("words", "words", WORDS), ("endpoint", None, SCRIPT.read_text())):
        device.request(request="load_script", script=script, name=name, module=module)
        loaded = device.response()
        check(loaded["status"] == "Success", loaded)
    return device


def set_up(device: CoreLink, rate: int, bits: int, channels: int, base: int) -> Feed:
    device.command(f"setup {'dsd' if bits == 1 else 'pcm'} {rate} {bits} {channels} {rate * STREAM_SECONDS}")
    _, port = device.answer("ready")
    return Feed(int(port), bits, channels, base)


def consecutive(frames: list[tuple[int, float, int, int]], first: int, bits: int, channels: int) -> int:
    """Checks that `frames` hold every value from `first` on, exact and without a hole, and returns the last one."""
    shift = 32 - bits
    start = frames[0][0]
    for offset, (index, _, left, right) in enumerate(frames):
        value = first + offset
        expected = (value << shift, (value if channels == 1 else -value) << shift)
        check(
            index == start + offset and (left, right) == expected,
            (offset, index - start, (left >> shift, right >> shift), value),
        )
    return first + len(frames) - 1


def attach(
    manager: CoreLink, server: Server, name: str, formats: list[dict[str, object]], backend: object = "stdout"
) -> tuple[FakePlayer, CoreLink]:
    """A fake player with `formats` on `backend`, and the session of its device with the volume up."""
    player = FakePlayer(server, name, b"", formats=formats, backend=backend)
    while (added := manager.response())["status"] != "DeviceAdded":
        pass
    device = open_session(open_device(manager, added["device"]))
    device.command("volume 100")
    check(device.answer("volume") == ["100"], "volume")
    return player, device


def run_volume(manager: CoreLink, server: Server, delay: int) -> None:
    """The levels of an application that owns its volume, whose player has no zone to take them: the device takes them."""
    player, device = attach(manager, server, "raat-volume", [PCM], {"external": {"provider": "application"}})

    def wait_volume(volume: int, reported: bool, silent: bool = False) -> None:
        def held() -> bool:
            sent = [message for message in list(player.wire_messages) if message["type"] == "volume"]
            return bool(sent) and (sent[-1]["neutral_volume"], sent[-1]["reported"], sent[-1]["left_gain_q16_16"] == 0) == (
                volume, reported, silent
            )

        wait_until(held, 10, f"the player did not get volume {volume}, reported {reported}, silent {silent}")

    try:
        # The level of the player, which it may repeat, takes the place of the one the device held, before a track and
        # in it
        for _ in range(2):
            player.report_volume(20)
            check(device.answer("volume") == ["20"], "the device did not take the level of the player")
        feed = set_up(device, 48_000, 24, 2, 1)
        feed.send(48_000 * 6)
        device.command(f"start 0 {delay}")
        device.answer("started")
        wait_volume(20, True)

        # A muted device takes the level in silence, and the player plays at it once the Core unmutes
        device.command("mute true")
        wait_volume(20, False, silent=True)
        player.report_volume(10)
        wait_volume(10, False, silent=True)
        device.command("mute false")
        wait_volume(10, False)

        # A volume of the Core goes over a level the device holds, also one the player repeats. The level the player takes
        # next is the last volume of the track, which a resumed player gets again.
        player.report_volume(10)
        wait_volume(10, True)
        device.command("volume 60")
        wait_volume(60, False)
        player.report_volume(30)
        wait_volume(30, True)
        check(player.error is None, player.error)
    finally:
        device.close()
        player.close()


def run_dsd(manager: CoreLink, server: Server, sox: Path, delay: int) -> None:
    """DSD as the Core sends it, one byte per channel interleaved, with other bits on the left and on the right."""
    noise = random.Random(1)
    players: list[FakePlayer] = []
    links: list[CoreLink] = []

    def last_epoch(player: FakePlayer) -> bytes:
        epoch = player.blocks[-1][0]
        return b"".join(data for number, _, data in list(player.blocks) if number == epoch)

    def wait_bytes(player: FakePlayer, count: int, why: str) -> None:
        wait_until(lambda: len(player.received) >= count, 15, why)

    try:
        player, device = attach(manager, server, "raat-dsd", [PCM] + [dsd_format() | {"bit_rate_hz": rate} for rate in DSD_RATES])
        players.append(player)
        links.append(device)

        # Every rate reaches a player that takes it bit for bit; the change of rate is a change of format
        for rate in DSD_RATES:
            second = rate // 4
            payload = noise.randbytes(second * 3)
            feed = set_up(device, rate, 1, 2, 0)
            feed.send_dsd(payload)
            before = len(player.received)
            device.command(f"start {rate // 2 + 4} {delay}")
            device.answer("started")
            wait_bytes(player, before + second, f"DSD at {rate} Hz did not play")
            played = bytes(player.received[before:])[: second * 2]
            check(played == payload[second // 2 :][: len(played)], f"DSD at {rate} Hz is not the bitstream of the Core")
            device.command("stop")
            device.answer("stopped")

        # A pause inside a byte goes on without a hole, and audio the Core sends late is DSD silence until its place
        rate = DSD_RATES[0]
        second = rate // 4
        payload = noise.randbytes(second * 3)
        feed = set_up(device, rate, 1, 2, 0)
        feed.send_dsd(payload)
        epoch = player.blocks[-1][0]
        asked = time.monotonic()
        device.command(f"start 0 {delay}")
        device.answer("started")
        wait_until(lambda: player.blocks[-1][0] != epoch and player.state == "playing", 10, "DSD did not play")
        time.sleep(delay / 1e9 + 0.5)
        device.command("stop")
        heard = int((time.monotonic() - asked - delay / 1e9) * rate) // 8 * 8 + 4
        device.answer("stopped")
        wait_until(lambda: player.state == "paused", 5, "DSD did not pause")
        epoch = player.blocks[-1][0]
        device.command(f"start {heard} {delay}")
        device.answer("started")
        wait_until(lambda: len(last_epoch(player)) >= second * 4, 15, "nothing after the audio of the Core")
        played = last_epoch(player)
        check(player.blocks[-1][0] == epoch, "the resume started the track again")
        check(played[: len(payload)] == payload, "the resume is not the bitstream of the Core")
        check(played[len(payload) :].strip(DSD_SILENCE) == b"", "missing DSD is not silence")
        late = noise.randbytes(second * 8)
        feed.send_dsd(late)
        wait_until(lambda: last_epoch(player)[-1:] not in (b"", DSD_SILENCE), 10, "the late audio did not play")
        time.sleep(0.5)
        played = last_epoch(player)[len(payload) :]
        lost = next(place for place in range(0, len(played) - 64, 2) if played[place : place + 64] == late[place : place + 64])
        check(played == DSD_SILENCE * lost + late[lost : len(played)], "the late audio is not at its place")
        device.command("mute true")
        wait_until(
            lambda: [message for message in list(player.wire_messages) if message["type"] == "volume"][-1]["left_gain_q16_16"] == 0,
            5,
            "DSD is not muted",
        )
        device.command("stop")
        dropped = int(device.answer("stopped")[0])
        check(dropped == lost * 4, ("dropout", dropped, lost * 4))

        # PCM in the same session, then the same DSD through the conversion of a player without DSD
        feed = set_up(device, 48_000, 24, 2, 1)
        feed.send(48_000 * 3)
        epoch = player.blocks[-1][0]
        device.command(f"start 0 {delay}")
        device.answer("started")
        wait_until(lambda: player.blocks[-1][0] != epoch and len(last_epoch(player)) >= 48_000 * 8, 10, "PCM did not play after DSD")
        frames = [(index, 0.0, *frame) for index, frame in enumerate(struct.iter_unpack("<ii", last_epoch(player)[: 48_000 * 8]))]
        consecutive(frames, 1, 24, 2)

        player, device = attach(manager, server, "raat-dsd-pcm", [PCM])
        players.append(player)
        links.append(device)
        expected = run_sox(
            sox,
            ["-t", "dff", "-", "-t", "raw", "-e", "signed-integer", "-b", "32", "-c", "2", "-L", "-", "rate", "-v", "352800", "rate", "-v", "48000"],
            dff_payload(payload),
        )
        feed = set_up(device, rate, 1, 2, 0)
        feed.send_dsd(payload)
        device.command(f"start 0 {delay}")
        device.answer("started")
        compared = 48_000 * 8 * 2
        wait_bytes(player, compared, "DSD did not play through the conversion")
        check(bytes(player.received[:compared]) == expected[:compared], "the conversion is not that of the DSD of the Core")
        for item, link in zip(players, links):
            link.command("stop")
            link.answer("stopped")
            check(item.error is None, item.error)
    finally:
        for link in links:
            link.close()
        for item in players:
            item.close()


def run_case(root: Path, server_binary: Path, player_binary: Path, sox: Path) -> None:
    server: Server | None = None
    player = None
    output: PacedOutput | None = None
    links: list[CoreLink] = []
    with tempfile.TemporaryDirectory(prefix="luxdsp-roon-raat-") as temporary:
        directory = Path(temporary)
        binary = server_binary
        if sys.platform == "darwin":
            binary = directory / "luxdsp-without-udp"
            binary.write_text(
                "#!/bin/sh\nexec sandbox-exec -p '(version 1)(allow default)(deny network-outbound (remote udp))' "
                f'"{server_binary}"\n'
            )
            binary.chmod(0o755)
        try:
            server = Server(root, binary, directory, 9, sox)
            status, body, _ = server.request("GET", "/api/settings")
            check(status == 200, (status, body))
            settings = json.loads(body)
            # No Core answers the control: the players have no zone
            settings["source"] = {
                "kind": "roon", "host": "127.0.0.1", "transport": {"kind": "raat"}, "control": {"profile_id": "00"}
            }
            status, body, _ = server.request("PUT", "/api/settings", settings)
            check(status == 200, (status, body))
            status, body, _ = server.request("GET", "/api/settings")
            check(json.loads(body)["source"]["transport"] == {"kind": "raat"}, body)

            player = spawn_player(player_binary, server.http_port, directory / "player")
            output = PacedOutput(player, 48_000)
            player_id = str(server.wait_players(1)[0]["id"])
            configure_player(server, player_id, [48_000, 96_000])

            manager = CoreLink(endpoint_port(server))
            links.append(manager)
            manager.request(request="enumerate_devices", subscription_id="list")
            devices = manager.response()["devices"]
            while not devices:
                devices = [manager.response()["device"]]
            check([item["name"] for item in devices] == ["E2E player"], devices)
            port = open_device(manager, devices[0])
            device = open_session(port)
            links.append(device)
            device.command("volume 100")
            check(device.answer("volume") == ["100"], "volume")

            # Playback starts from the sample of the Core, at its instant
            feed = set_up(device, 48_000, 24, 2, 1)
            device.command("delay")
            delay = int(device.answer("delay")[0])
            feed.send(48_000 * 6)
            output.take()
            asked = time.monotonic()
            device.command(f"start 4800 {delay}")
            device.answer("started")
            output.wait(1, delay / 1e9 + 10, "nothing was played")
            offset = output.heard(output.frames[0][0]) - asked - delay / 1e9
            print(f"start: heard {offset * 1000:+.0f} ms from the instant of the Core")
            check(abs(offset) < 0.5, offset)
            time.sleep(1.5)

            # A pause holds the audio, and the resume goes on without a hole
            stopped = time.monotonic()
            device.command("stop")
            device.answer("stopped")
            time.sleep(1)
            before = output.take()
            last = consecutive(before, 4801, 24, 2)
            check(before[-1][1] - stopped < 0.5, before[-1][1] - stopped)
            heard = 4800 + int((stopped - asked - delay / 1e9) * 48_000)
            device.command(f"start {heard} {delay}")
            device.answer("started")
            output.wait(24_000, delay / 1e9 + 10, "the playback did not resume")
            device.command("stop")
            device.answer("stopped")
            time.sleep(0.5)
            consecutive(output.take(), last + 1, 24, 2)

            # From another sample the track starts again, exactly there
            device.command(f"start 9600 {delay}")
            device.answer("started")
            output.wait(24_000, delay / 1e9 + 10, "the seek did not play")
            device.command("mute true")
            time.sleep(1)
            output.take()
            time.sleep(0.5)
            check(output.take() == [], "muted playback is not silent")
            device.command("mute false")
            output.wait(4_800, 5, "nothing after the mute")
            device.command("stop")
            device.answer("stopped")
            time.sleep(0.5)
            output.take()
            device.command(f"start 9600 {delay}")
            device.answer("started")
            output.wait(24_000, delay / 1e9 + 10, "the seek did not play")

            # Another format in the middle of the playback, with less audio than the output the engine wants ready:
            # all of it is heard though the Core never says it ends
            device.command("stop")
            device.answer("stopped")
            time.sleep(0.5)
            consecutive(output.take(), 9601, 24, 2)
            output.rate = 96_000
            feed = set_up(device, 96_000, 16, 1, 1)
            feed.send(32_000)
            device.command(f"start 0 {delay}")
            device.answer("started")
            output.wait(32_000, delay / 1e9 + 10, "the second format did not play")
            consecutive(output.take(), 1, 16, 1)

            # The Core goes away: the playback stops and a new session plays
            device.close()

            def idle() -> bool:
                playback = {item["id"]: item for item in server.players()}[player_id].get("playback")
                return not isinstance(playback, dict) or playback.get("state") == "idle"

            wait_until(idle, 10, "the playback did not stop with its session")
            output.rate = 48_000
            device = open_session(port)
            links.append(device)
            feed = set_up(device, 48_000, 24, 2, 1)
            output.take()
            # The audio comes after the start
            device.command(f"start 0 {delay}")
            device.answer("started")
            time.sleep(0.2)
            feed.send(48_000 * 2)
            output.wait(48_000, delay / 1e9 + 10, "the new session did not play")
            device.command("stop")
            device.answer("stopped")
            time.sleep(0.5)
            consecutive(output.take(), 1, 24, 2)

            # A pause before the first sample is heard: the Core resumes from a negative sample, half a second before it
            device.command(f"start 0 {delay}")
            device.answer("started")
            time.sleep(0.5)
            device.command("stop")
            device.answer("stopped")
            time.sleep(0.5)
            check(output.take() == [], "audio before its instant")
            asked = time.monotonic()
            device.command(f"start -24000 {delay}")
            device.answer("started")
            output.wait(24_000, delay / 1e9 + 10, "the resume from a negative sample did not play")
            frames = output.take()
            offset = frames[0][1] - asked - delay / 1e9 - 0.5
            check(abs(offset) < 0.4, offset)
            consecutive(frames, 1, 24, 2)
            device.command("stop")
            device.answer("stopped")
            time.sleep(0.5)
            output.take()

            # Changed settings of the source: the endpoint opens again once the one before is closed
            settings = json.loads(server.request("GET", "/api/settings")[1])
            settings["source"]["host"] = "localhost"
            status, body, _ = server.request("PUT", "/api/settings", settings)
            check(status == 200, (status, body))
            try:
                while True:
                    manager.receive()
            except (EOFError, ConnectionResetError):
                pass
            manager = CoreLink(endpoint_port(server))
            links.append(manager)
            manager.request(request="enumerate_devices", subscription_id="list")
            again = manager.response()["devices"]
            while not again:
                again = [manager.response()["device"]]
            check([item["device_id"] for item in again] == [devices[0]["device_id"]], again)

            run_volume(manager, server, delay)
            run_dsd(manager, server, sox, delay)

            # A player that leaves takes its device away
            stop_player(player, output.thread)
            while (left := manager.response())["status"] != "DeviceRemoved" or left["device"]["device_id"] != devices[0]["device_id"]:
                pass

            print("PASS fake Core -> RAAT -> LuxPlayer exact PCM and DSD/start/pause/seek/mute/volume/format/session/source/leave")
        except Exception as error:
            log = server.log_path.read_text(errors="replace") if server is not None else ""
            raise AssertionError(f"roon raat failed: {error!r}; server_log_tail={log[-6000:]}") from error
        finally:
            for link in links:
                link.close()
            if player is not None:
                stop_player(player, None)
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
    run_case(root, server_binary, args.player.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
