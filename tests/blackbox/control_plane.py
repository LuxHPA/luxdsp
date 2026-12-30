#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box checks for the control-plane API.

The fixture runs the built server executable with a real SoX probe and
loopback-only fake LMS endpoints, without a browser or a real LMS/player.
All readers and subprocess cleanup are bounded.
"""

from __future__ import annotations

import argparse
import http.client
import json
from pathlib import Path
import socket
import sys
import tempfile
import threading
import time
from typing import Any, Callable

TEST_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(TEST_DIR))

from live_hub import HubConnection  # noqa: E402
from lms_pipeline import (  # noqa: E402
    FakePlayer,
    HangingHttpFixture,
    Server,
    read_client,
    lms_mac,
    runtime_document,
    strm_start,
)


def gain_document(gain_db: float, name: str = "control-profile") -> dict[str, Any]:
    return runtime_document([{"type": "gain", "channels": "all", "gain_db": gain_db}], name)


def check(condition: bool, message: object) -> None:
    if not condition:
        raise AssertionError(message)


def error_code(body: bytes) -> str:
    payload = json.loads(body.decode())
    check(isinstance(payload, dict) and isinstance(payload.get("error"), dict), payload)
    return str(payload["error"].get("code"))


class SlimFixture:
    """Accepts HELO and keeps the fake LMS socket alive for an active player."""

    def __init__(self) -> None:
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(4)
        self.listener.settimeout(0.5)
        self.port = int(self.listener.getsockname()[1])
        self.stop = threading.Event()
        self.connections: list[socket.socket] = []
        self.hellos: list[bytes] = []
        self.errors: list[BaseException] = []
        self.thread = threading.Thread(target=self._serve, daemon=True)
        self.thread.start()

    def _serve(self) -> None:
        while not self.stop.is_set():
            try:
                connection, _ = self.listener.accept()
            except socket.timeout:
                continue
            except OSError:
                return
            connection.settimeout(0.5)
            self.connections.append(connection)
            threading.Thread(target=self._client, args=(connection,), daemon=True).start()

    def _client(self, connection: socket.socket) -> None:
        try:
            opcode, payload = read_client(connection)
            check(opcode == b"HELO", (opcode, payload[:32]))
            self.hellos.append(payload)
            while not self.stop.is_set():
                try:
                    read_client(connection)
                except socket.timeout:
                    continue
                except (OSError, AssertionError):
                    return
        except (OSError, AssertionError) as error:
            if not self.stop.is_set():
                self.errors.append(error)

    def close(self) -> None:
        self.stop.set()
        self.listener.close()
        for connection in self.connections:
            try:
                connection.close()
            except OSError:
                pass
        self.thread.join(timeout=2)


def request(
    server: Server,
    method: str,
    path: str,
    body: Any | None = None,
    *,
    cookie: str | None = None,
    csrf: str | None = None,
    timeout: float = 4,
) -> tuple[int, bytes, dict[str, str]]:
    connection = http.client.HTTPConnection("127.0.0.1", server.http_port, timeout=timeout)
    headers = {"Accept": "application/json"}
    payload = None
    if body is not None:
        payload = json.dumps(body, separators=(",", ":")).encode()
        headers["Content-Type"] = "application/json"
    if cookie is not None:
        headers["Cookie"] = cookie
    if csrf is not None:
        headers["X-CSRF-Token"] = csrf
    try:
        connection.request(method, path, body=payload, headers=headers)
        response = connection.getresponse()
        return response.status, response.read(), {k.lower(): v for k, v in response.getheaders()}
    finally:
        connection.close()


def wait_active(server: Server, count: int) -> list[dict[str, Any]]:
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        players = server.players()
        if len(players) == count:
            return players
        time.sleep(0.05)
    raise AssertionError(f"expected {count} active players, got {server.players()!r}")


def wait_for(predicate: Any, timeout: float, message: str) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.05)
    raise AssertionError(message)


def open_live_channel(server: Server) -> Callable[[float], bool]:
    """Opens the live hub with the session. Reads the first state and returns a function that waits, for at most the
    given seconds, until the server closes the hub; it returns whether it did."""
    hub = HubConnection(server.http_port, server.cookie)
    state = hub.snapshot()
    check(set(state["snapshot"]) == {"players", "rejected_players", "settings", "profiles_version", "control"}, state)

    def wait_hub_closed(timeout: float) -> bool:
        try:
            return hub.wait_closed(timeout)
        finally:
            hub.close()

    return wait_hub_closed


def run(root: Path, binary: Path, sox: Path) -> None:
    slim = SlimFixture()
    player: FakePlayer | None = None
    player2: FakePlayer | None = None
    server: Server | None = None
    server2: Server | None = None
    stream_http: HangingHttpFixture | None = None
    stream_thread: threading.Thread | None = None
    temporary = tempfile.TemporaryDirectory(prefix="luxdsp-control-")
    data_dir = Path(temporary.name)
    try:
        server = Server(root, binary, data_dir, slim.port, sox)
        status, body, _ = request(server, "GET", "/api/health")
        check(status == 200 and json.loads(body) == {"status": "ok", "audio_ready": True}, body)

        # Session and CSRF boundaries are checked independently for every
        # mutating control-plane route.
        csrf_settings_probe = {
            "revision": 1,
            "source": {
                "kind": "lms",
                "host": "127.0.0.1",
                "transport": {"kind": "slimproto", "port": slim.port},
                "control": {"port": 9000, "credentials": None},
            },
            "max_pipelines": 4,
            "engine": {"multi_threaded": False, "buffer_samples": None, "backend": {"kind": "cpu"}},
        }
        for method, path, body in (
            ("PUT", "/api/settings", csrf_settings_probe),
            ("POST", "/api/profiles", gain_document(-1.0, "csrf-probe")),
            ("PUT", "/api/players/control-plane/profile", {"profile_id": None}),
            ("POST", "/api/auth/logout", None),
        ):
            status, response, _ = request(server, method, path, body, cookie=server.cookie)
            check(status == 403 and error_code(response) == "forbidden", (method, path, status, response))

        player = FakePlayer(server, "control-plane", b"")
        wait_active(server, 1)
        deadline = time.monotonic() + 5
        while not slim.hellos and time.monotonic() < deadline:
            time.sleep(0.02)
        hellos = list(slim.hellos)
        check(
            bool(hellos) and hellos[0][2:8] == lms_mac("control-plane"),
            (hellos, hellos[0][2:8].hex() if hellos else None, lms_mac("control-plane").hex()),
        )
        players = server.players()
        check(players[0]["info"]["version"]["version"] and players[0]["info"]["device"]["id"], players)
        check(players[0]["profile"] is None and players[0]["profile_revision"] is None, players)

        status, body, _ = request(server, "GET", "/api/settings", cookie=server.cookie)
        check(status == 200, body)
        settings = json.loads(body)
        original_revision = int(settings["revision"])
        updated = dict(settings)
        updated["max_pipelines"] = 5
        status, body, _ = request(server, "PUT", "/api/settings", updated, cookie=server.cookie, csrf=server.csrf)
        check(status == 200, body)
        changed = json.loads(body)
        check(changed["revision"] == original_revision + 1 and changed["max_pipelines"] == 5, changed)
        status, body, _ = request(server, "PUT", "/api/settings", updated, cookie=server.cookie, csrf=server.csrf)
        check(status == 409 and error_code(body) == "revision_conflict", (status, body))
        status, body, _ = request(server, "GET", "/api/settings", cookie=server.cookie)
        check(json.loads(body)["revision"] == changed["revision"] and json.loads(body)["max_pipelines"] == 5, body)
        invalid = dict(changed)
        invalid["max_pipelines"] = 0
        status, body, _ = request(server, "PUT", "/api/settings", invalid, cookie=server.cookie, csrf=server.csrf)
        check(status == 422 and error_code(body) == "invalid_settings", (status, body))
        status, body, _ = request(server, "GET", "/api/settings", cookie=server.cookie)
        check(json.loads(body)["revision"] == changed["revision"], body)

        # The source is the music server with its stream and its control: the system lists the sources it takes, a
        # source or a transport of an unknown kind is refused, and without a control the player routes answer
        # control_inactive.
        status, body, _ = request(server, "GET", "/api/system", cookie=server.cookie)
        check(
            status == 200
            and json.loads(body)["sources"] == [
                {"kind": "lms", "name": "LMS", "transports": ["slimproto"]},
                {"kind": "roon", "name": "Roon", "transports": ["slimproto", "raat"]},
                {"kind": "opensubsonic", "name": "Navidrome / OpenSubsonic", "transports": []},
                {"kind": "jellyfin", "name": "Jellyfin", "transports": []},
                {"kind": "plex", "name": "Plex", "transports": []},
            ],
            body,
        )
        check(
            changed["source"] == {
                "kind": "lms",
                "host": "127.0.0.1",
                "transport": {"kind": "slimproto", "port": slim.port},
                "control": {"port": 9000, "credentials": None},
            },
            changed,
        )
        unknown = json.loads(json.dumps(changed))
        unknown["source"]["kind"] = "upnp"
        status, body, _ = request(server, "PUT", "/api/settings", unknown, cookie=server.cookie, csrf=server.csrf)
        check(status == 422 and error_code(body) == "invalid_request", (status, body))
        unknown_transport = json.loads(json.dumps(changed))
        unknown_transport["source"]["transport"] = {"kind": "upnp", "port": 1400}
        status, body, _ = request(server, "PUT", "/api/settings", unknown_transport, cookie=server.cookie, csrf=server.csrf)
        check(status == 422 and error_code(body) == "invalid_request", (status, body))
        for field in ("transport", "control"):
            no_port = json.loads(json.dumps(changed))
            no_port["source"][field]["port"] = 0
            status, body, _ = request(server, "PUT", "/api/settings", no_port, cookie=server.cookie, csrf=server.csrf)
            check(status == 422 and error_code(body) == "invalid_settings", (field, status, body))
        stale = json.loads(json.dumps(changed))
        stale["revision"] = changed["revision"] - 1
        status, body, _ = request(server, "PUT", "/api/settings", stale, cookie=server.cookie, csrf=server.csrf)
        check(status == 409 and error_code(body) == "revision_conflict", (status, body))
        status, body, _ = request(server, "GET", "/api/settings", cookie=server.cookie)
        check(json.loads(body)["revision"] == changed["revision"], body)
        # A change of source starts the new one at once: Roon with its control on a host without a Core stays
        # unreachable.
        roon = json.loads(json.dumps(changed))
        roon["source"] = {
            "kind": "roon",
            "host": "127.0.0.1",
            "transport": {"kind": "slimproto", "port": slim.port},
            "control": {"profile_id": "0a1b"},
        }
        status, body, _ = request(server, "PUT", "/api/settings", roon, cookie=server.cookie, csrf=server.csrf)
        check(status == 200 and json.loads(body)["source"] == roon["source"], (status, body))
        changed = json.loads(body)
        status, body, _ = request(server, "GET", "/api/player", cookie=server.cookie)
        described = json.loads(body)
        check(status == 200 and described["server_name"] == "Roon" and described["zone_name"] is True
              and described["state"] == "unreachable"
              and described["artist_image"] is True and described["editable_queue"] is True
              and described["services"] is True and described["radio"] is True, (status, body))
        status, body, _ = request(server, "GET", "/api/player/players", cookie=server.cookie)
        check(status == 200 and json.loads(body) == [], (status, body))
        no_control = json.loads(json.dumps(changed))
        no_control["source"]["control"] = None
        status, body, _ = request(server, "PUT", "/api/settings", no_control, cookie=server.cookie, csrf=server.csrf)
        check(status == 200 and json.loads(body)["source"]["control"] is None, (status, body))
        changed = json.loads(body)
        for method, path, payload in (
            ("GET", "/api/player", None),
            ("GET", "/api/player/players", None),
            ("GET", "/api/player/aa:bb", None),
            ("POST", "/api/player/aa:bb/command", {"kind": "play"}),
            ("GET", "/api/library/artists", None),
            ("GET", "/api/images/dTox?size=300", None),
        ):
            status, body, _ = request(server, method, path, payload, cookie=server.cookie, csrf=server.csrf)
            check(status == 409 and error_code(body) == "control_inactive", (method, path, status, body))
        status, body, _ = request(server, "POST", "/api/player/aa:bb/command", {"kind": "play"}, cookie=server.cookie)
        check(status == 403 and error_code(body) == "forbidden", (status, body))

        profile_doc = gain_document(-3.0)
        status, body, _ = request(server, "POST", "/api/profiles", profile_doc, cookie=server.cookie, csrf=server.csrf)
        check(status == 201, body)
        profile = json.loads(body)
        profile_id = str(profile["id"])
        profile_revision = int(profile["revision"])
        status, body, _ = request(server, "PUT", "/api/players/control-plane/profile", {"profile_id": profile_id}, cookie=server.cookie, csrf=server.csrf)
        assignment = json.loads(body)
        check(status == 200 and assignment["status"] == "pending_apply" and assignment["desired_revision"] == profile_revision, assignment)
        players = server.players()
        check(players[0]["profile"] == profile_id and players[0]["profile_revision"]["desired"] == profile_revision, players)

        updated_doc = gain_document(-6.0, "control-profile-updated")
        status, body, _ = request(server, "PUT", f"/api/profiles/{profile_id}", {"revision": profile_revision, "document": updated_doc}, cookie=server.cookie, csrf=server.csrf)
        check(status == 200, body)
        changed_profile = json.loads(body)
        check(changed_profile["revision"] == profile_revision + 1, changed_profile)
        status, body, _ = request(server, "PUT", f"/api/profiles/{profile_id}", {"revision": profile_revision, "document": profile_doc}, cookie=server.cookie, csrf=server.csrf)
        check(status == 409, (status, body))

        # Save a new revision while a real track is active.  The source remains
        # open so the update cannot be mistaken for an after-Ended update.
        stream_http = HangingHttpFixture(b"\x04\x03\x02\x01" * 16_384)
        stream_thread = threading.Thread(target=stream_http.serve, daemon=True)
        stream_thread.start()
        # The settings save above restarted the LMS session; the track must be
        # sent on the reconnected socket.
        wait_for(lambda: len(slim.hellos) >= 2, 5, f"LMS session did not reconnect: {len(slim.hellos)} HELO")
        slim.connections[-1].sendall(strm_start(stream_http.port))
        wait_for(lambda: "start" in player.messages and len(player.received) > 0, 15, f"track never started: {player.messages!r}")
        playing_document = gain_document(-4.0, "control-profile-playing")
        prepares_before = player.messages.count("prepare")
        starts_before = player.messages.count("start")
        status, body, _ = request(
            server,
            "PUT",
            f"/api/profiles/{profile_id}",
            {"revision": changed_profile["revision"], "document": playing_document},
            cookie=server.cookie,
            csrf=server.csrf,
        )
        check(status == 200, body)
        playing_profile = json.loads(body)
        check(playing_profile["revision"] == changed_profile["revision"] + 1, playing_profile)
        # The new revision applies to the active track: its chain is swapped
        # in a new epoch and the track goes on.
        wait_for(
            lambda: player.messages.count("prepare") > prepares_before and player.messages.count("start") > starts_before,
            10,
            f"profile update did not swap the active chain: {player.messages!r}",
        )
        check("end_of_stream" not in player.messages and "flush" not in player.messages, player.messages)
        wait_for(
            lambda: server.players()[0]["profile_revision"]["applied"] == playing_profile["revision"],
            10,
            f"swapped chain did not apply the new revision: {server.players()!r}",
        )
        players = server.players()
        check(players[0]["profile_revision"]["desired"] == playing_profile["revision"], players)

        wait_live_closed = open_live_channel(server)
        logout_status, _, _ = request(server, "POST", "/api/auth/logout", cookie=server.cookie, csrf=server.csrf)
        check(logout_status == 204, logout_status)
        # Revocation must close the live channel on its next bounded session
        # check; no live connection is left open across test teardown.
        check(wait_live_closed(5), "live channel did not close within 5s after logout")
        status, body, _ = request(server, "GET", "/api/settings", cookie=server.cookie)
        check(status == 401 and error_code(body) == "unauthorized", (status, body))

        # A second active player receives the same profile through the
        # assignment API.
        player2 = FakePlayer(server, "control-plane-2", b"")
        # The session above was revoked: log in again.
        server.cookie, server.csrf = server._login()
        wait_active(server, 2)
        status, body, _ = request(server, "PUT", "/api/players/control-plane-2/profile", {"profile_id": profile_id}, cookie=server.cookie, csrf=server.csrf)
        check(status == 200, body)
        players = server.players()
        check({item["profile"] for item in players} == {profile_id}, players)
        status, body, _ = request(server, "PUT", "/api/players/control-plane-2/profile", {"profile_id": None}, cookie=server.cookie, csrf=server.csrf)
        check(status == 200 and json.loads(body)["profile_id"] is None and json.loads(body)["desired_revision"] is None, body)
        unassigned = next(item for item in server.players() if item["id"] == "control-plane-2")
        check(unassigned["profile"] is None and unassigned["profile_revision"] is None, unassigned)
        # Deleting the profile still assigned to the first player leaves it without a profile at once.
        status, body, _ = request(server, "DELETE", f"/api/profiles/{profile_id}", cookie=server.cookie, csrf=server.csrf)
        check(status == 204, (status, body))
        check(all(item["profile"] is None and item["profile_revision"] is None for item in server.players()), server.players())
        status, body, _ = request(server, "POST", "/api/profiles", gain_document(-2.0, "control-profile-kept"), cookie=server.cookie, csrf=server.csrf)
        check(status == 201, (status, body))
        kept = json.loads(body)
        kept_update = {"revision": kept["revision"], "document": gain_document(-5.0, "control-profile-kept")}
        status, body, _ = request(server, "PUT", f"/api/profiles/{kept['id']}", kept_update, cookie=server.cookie, csrf=server.csrf)
        check(status == 200 and json.loads(body)["revision"] == kept["revision"] + 1, body)

        player2.close()
        player.close()
        server.stop()
        server = None
        server2 = Server(root, binary, data_dir, slim.port, sox)
        status, body, _ = request(server2, "GET", "/api/settings", cookie=server2.cookie)
        persisted = json.loads(body)
        check(status == 200 and persisted["revision"] == changed["revision"] and persisted["max_pipelines"] == 5, persisted)
        status, body, _ = request(server2, "GET", f"/api/profiles/{profile_id}", cookie=server2.cookie)
        check(status == 404 and json.loads(body)["error"]["code"] == "not_found", (status, body))
        status, body, _ = request(server2, "GET", f"/api/profiles/{kept['id']}", cookie=server2.cookie)
        check(status == 200 and json.loads(body)["revision"] == kept["revision"] + 1, body)
        print("PASS control-plane auth/CSRF settings-CAS SoX-health profile-CAS/live-update assignment live-channel logout restart")
    except Exception as error:
        log = server.log_path.read_text(errors="replace") if server is not None else ""
        raise AssertionError(
            f"control-plane failed: {error}; player_messages={player.messages if player is not None else None!r}; "
            f"server_log_tail={log[-6000:]!r}"
        ) from error
    finally:
        if stream_http is not None:
            stream_http.close()
        if stream_thread is not None:
            stream_thread.join(timeout=5)
        for item in (player2, player):
            if item is not None:
                item.close()
        if server2 is not None:
            server2.stop()
        if server is not None:
            server.stop()
        temporary.cleanup()
        slim.close()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, required=True)
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    run(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
