#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box profile and FIR impulse checks against the real server binary.

The fixture uses the real SoX executable for compiler validation and goes
through the HTTP API, except for one SQLite insert of a registered player: the
assignment endpoint needs one to exercise the profile-in-use delete guard.
"""

from __future__ import annotations

import argparse
import http.client
import json
import os
from pathlib import Path
import signal
import socket
import sqlite3
import struct
import subprocess
import tempfile
import time
from typing import Any

from lms_pipeline import fir_element, lms_settings, runtime_document


def check(condition: bool, message: object) -> None:
    if not condition:
        raise AssertionError(message)


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def json_body(body: bytes) -> Any:
    try:
        return json.loads(body.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise AssertionError(f"response is not JSON: {body[:300]!r}") from error


def error_code(body: bytes) -> str:
    payload = json_body(body)
    check(isinstance(payload, dict) and isinstance(payload.get("error"), dict), payload)
    return str(payload["error"].get("code"))


class Server:
    def __init__(self, root: Path, binary: Path, sox: Path, data_dir: Path) -> None:
        self.root = root
        self.binary = binary
        self.data_dir = data_dir
        self.port = free_port()
        self.log_path = data_dir / "profiles.log"
        self.log = self.log_path.open("w", encoding="utf-8")
        env = os.environ.copy()
        env.update(
            {
                "LUXDSP_BIND": f"127.0.0.1:{self.port}",
                "LUXDSP_DATA_DIR": str(data_dir),
                "LUXDSP_SOX_PATH": str(sox),
                "LUXDSP_LOG_LEVEL": "info",
            }
        )
        self.process = subprocess.Popen(
            [str(binary)], cwd=root, env=env, stdout=self.log, stderr=subprocess.STDOUT
        )
        try:
            self.wait_ready()
            self.cookie, self.csrf = self.login()
            # A port where no LMS listens, so the server never reaches a real one.
            status, _, body = self.request("GET", "/api/settings", cookie=self.cookie)
            check(status == 200, (status, body))
            settings = lms_settings(json_body(body), free_port())
            if settings is not None:
                status, _, body = self.request("PUT", "/api/settings", settings, cookie=self.cookie, csrf=self.csrf)
                check(status == 200, (status, body))
        except BaseException:
            # The caller only stops a server it received.
            self.stop()
            raise

    def request(
        self,
        method: str,
        path: str,
        body: Any | None = None,
        *,
        cookie: str | None = None,
        csrf: str | None = None,
    ) -> tuple[int, dict[str, str], bytes]:
        payload: bytes | None = None
        headers = {"Accept": "application/json"}
        if body is not None:
            payload = body if isinstance(body, bytes) else json.dumps(body, separators=(",", ":")).encode()
            headers["Content-Type"] = "application/json"
        if cookie is not None:
            headers["Cookie"] = cookie
        if csrf is not None:
            headers["X-CSRF-Token"] = csrf
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=8)
        try:
            connection.request(method, path, body=payload, headers=headers)
            response = connection.getresponse()
            return response.status, {k.lower(): v for k, v in response.getheaders()}, response.read()
        finally:
            connection.close()

    def wait_ready(self) -> None:
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                raise AssertionError(self.log_path.read_text(errors="replace"))
            try:
                status, _, body = self.request("GET", "/api/health")
                if status == 200 and json_body(body).get("status") == "ok":
                    return
            except OSError:
                pass
            time.sleep(0.05)
        raise AssertionError("server health timeout")

    def login(self) -> tuple[str, str]:
        status, headers, body = self.request("POST", "/api/auth/login", {"password": ""})
        check(status == 200, (status, body))
        payload = json_body(body)
        cookie = headers.get("set-cookie", "").split(";", 1)[0]
        csrf = str(payload.get("csrf_token", ""))
        check(cookie.startswith("luxhpa_session=") and csrf, (headers, payload))
        return cookie, csrf

    def stop(self) -> str:
        if self.process.poll() is None:
            self.process.send_signal(signal.SIGTERM)
            try:
                self.process.wait(timeout=8)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(timeout=5)
        self.log.close()
        return self.log_path.read_text(errors="replace")


def assert_error(server: Server, method: str, path: str, body: Any, status: int, code: str) -> None:
    actual, _, response = server.request(method, path, body, cookie=server.cookie, csrf=server.csrf)
    check(actual == status and error_code(response) == code, (actual, response))


def upload_text(server: Server, name: str, rate: int, body: bytes) -> dict[str, Any]:
    """A new impulse whose first variant holds the text coefficients."""
    query = f"/api/fir-impulses?name={name}&filename={name}.txt&format=text&sample_rate_hz={rate}"
    status, _, response = server.request("POST", query, body, cookie=server.cookie, csrf=server.csrf)
    check(status == 201, (status, response))
    impulse = json_body(response)
    check("path" not in json.dumps(impulse) and len(impulse["variants"]) == 1, impulse)
    return impulse


def wav_pcm(rate: int = 48_000, channels: int = 1) -> bytes:
    samples = [0.25, -0.5, 0.75, -1.0]
    sample_bytes = b"".join(struct.pack("<h", int(value * 32767)) for value in samples)
    if channels == 2:
        sample_bytes = b"".join(sample_bytes[index : index + 2] * 2 for index in range(0, len(sample_bytes), 2))
    fmt = struct.pack("<HHIIHH", 1, channels, rate, rate * channels * 2, channels * 2, 16)
    return b"RIFF" + struct.pack("<I", 36 + len(sample_bytes)) + b"WAVEfmt " + struct.pack("<I", 16) + fmt + b"data" + struct.pack("<I", len(sample_bytes)) + sample_bytes


def run(root: Path, binary: Path, sox: Path) -> list[str]:
    failures: list[str] = []
    with tempfile.TemporaryDirectory(prefix="luxdsp-profile-api-") as temporary:
        server = Server(root, binary, sox, Path(temporary))
        try:
            # Authentication and catalog boundary.
            status, _, body = server.request("GET", "/api/profiles/catalog")
            check(status == 401 and error_code(body) == "unauthorized", body)
            status, _, body = server.request("GET", "/api/profiles/catalog", cookie=server.cookie)
            catalog = json_body(body)
            check(status == 200 and catalog["format"] == "luxhpa-dsp-profile" and catalog["version"] == 1, catalog)
            check([item["type"] for item in catalog["elements"]] == ["eq", "fir", "gain", "delay", "crossfeed", "firfit", "biquad"], catalog)
            check(catalog["elements"][0]["shapes"] == ["peak", "low_shelf", "high_shelf", "high_pass", "low_pass", "notch", "all_pass"], catalog)

            # CAS and failed-update preservation.
            create = runtime_document([{"type": "gain", "channels": "all", "gain_db": -2.0}], "CAS")
            status, _, response = server.request("POST", "/api/profiles", create, cookie=server.cookie, csrf=server.csrf)
            check(status == 201, (status, response))
            profile = json_body(response)
            profile_id = profile["id"]
            invalid = {"revision": 1, "document": runtime_document([{"type": "gain", "channels": "all", "gain_db": 100.0}], "should-not-save")}
            assert_error(server, "PUT", f"/api/profiles/{profile_id}", invalid, 422, "invalid_profile")
            status, _, response = server.request("GET", f"/api/profiles/{profile_id}", cookie=server.cookie)
            check(status == 200 and json_body(response)["revision"] == 1, response)
            valid_update = {"revision": 1, "document": runtime_document([{"type": "gain", "channels": "all", "gain_db": -1.0}], "CAS updated")}
            status, _, response = server.request("PUT", f"/api/profiles/{profile_id}", valid_update, cookie=server.cookie, csrf=server.csrf)
            check(status == 200 and json_body(response)["revision"] == 2, response)
            assert_error(server, "PUT", f"/api/profiles/{profile_id}", valid_update, 409, "revision_conflict")

            # Text impulses: one column per channel, default channel description,
            # canonical hash and no filesystem path disclosure.
            mono = upload_text(server, "mono", 48_000, b"0.25\n-0.5\n# comment\n")
            stereo = upload_text(server, "stereo", 44_100, b"0.25 -0.25\n-0.5 0.5\n")
            check(mono["channels"] == 1 and mono["variants"][0]["taps"] == 2, mono)
            check(mono["channel_map"] == [{"kind": "every_channel"}], mono)
            check(stereo["channels"] == 2 and stereo["variants"][0]["taps"] == 2, stereo)
            check(stereo["channel_map"] == [
                {"kind": "route", "input_channel": 1, "output_channel": 1},
                {"kind": "route", "input_channel": 2, "output_channel": 2},
            ], stereo)
            same = upload_text(server, "mono-again", 48_000, b"0.25\n-0.5\n")
            check(same["variants"][0]["sha256"] == mono["variants"][0]["sha256"], (same, mono))
            for bad in (b"0.1 0.2\n0.3\n", b"nan\n", b"1000001\n", b"0.1 0.2 0.3\n"):
                assert_error(server, "POST", "/api/fir-impulses?name=bad&filename=bad.txt&format=text&sample_rate_hz=48000", bad, 422, "invalid_impulse")
            assert_error(server, "POST", "/api/fir-impulses?name=bad&filename=bad.txt&format=text", b"0.1\n", 422, "invalid_impulse")
            assert_error(server, "POST", "/api/fir-impulses?name=%20&filename=bad.txt&format=text&sample_rate_hz=48000", b"0.1\n", 422, "invalid_impulse")

            # Real SoX WAV import obtains rate/channels from file metadata; a
            # second WAV becomes a variant of the same impulse.
            wav = wav_pcm(channels=1)
            status, _, response = server.request("POST", "/api/fir-impulses?name=imp&filename=imp.wav&format=wav", wav, cookie=server.cookie, csrf=server.csrf)
            check(status == 201, (status, response))
            wav_impulse = json_body(response)
            check(wav_impulse["channels"] == 1 and wav_impulse["variants"][0]["sample_rate_hz"] == 48_000, wav_impulse)
            status, _, response = server.request("POST", f"/api/fir-impulses/{wav_impulse['id']}/variants?filename=imp96.wav&format=wav", wav_pcm(rate=96_000), cookie=server.cookie, csrf=server.csrf)
            check(status == 201 and [item["sample_rate_hz"] for item in json_body(response)["variants"]] == [48_000, 96_000], response)
            assert_error(server, "POST", f"/api/fir-impulses/{wav_impulse['id']}/variants?filename=imp.wav&format=wav", wav, 409, "variant_exists")
            assert_error(server, "POST", f"/api/fir-impulses/{wav_impulse['id']}/variants?filename=st.wav&format=wav", wav_pcm(rate=44_100, channels=2), 422, "invalid_impulse")
            assert_error(server, "POST", "/api/fir-impulses?name=bad&filename=bad.wav&format=wav&sample_rate_hz=48000", wav, 422, "invalid_impulse")

            # The channel description is editable and validated.
            swapped = [{"kind": "route", "input_channel": 1, "output_channel": 2}, {"kind": "route", "input_channel": 2, "output_channel": 1}]
            status, _, response = server.request("PATCH", f"/api/fir-impulses/{stereo['id']}", {"channel_map": swapped}, cookie=server.cookie, csrf=server.csrf)
            check(status == 200 and json_body(response)["channel_map"] == swapped, response)
            assert_error(server, "PATCH", f"/api/fir-impulses/{stereo['id']}", {"channel_map": swapped[:1]}, 422, "invalid_impulse")

            fir_doc = runtime_document([fir_element(mono["id"])], "FIR ref")

            # A referenced impulse is protected from deletion; an assigned profile is deleted and leaves its
            # player without a profile.
            status, _, response = server.request("POST", "/api/profiles", fir_doc, cookie=server.cookie, csrf=server.csrf)
            check(status == 201, response)
            fir_profile_id = json_body(response)["id"]
            assert_error(server, "DELETE", f"/api/fir-impulses/{mono['id']}", None, 409, "impulse_in_use")
            assigned = "assigned-player"
            with sqlite3.connect(Path(temporary) / "luxdsp.sqlite3") as connection:
                connection.execute("INSERT INTO registered_players(player_key,mac,display_name,profile_id,bit_perfect,conversion_mode_id,log_level_id,self_configured) VALUES(?,?,?,(SELECT id FROM profiles WHERE profile_key = ?),0,(SELECT id FROM conversion_modes WHERE name = 'automatic'),(SELECT id FROM player_log_levels WHERE name='info'),1)", (assigned, b"\x02\x11\x22\x33\x44\x55", "Assigned player", profile_id))
                connection.commit()
            status, _, response = server.request("DELETE", f"/api/profiles/{profile_id}", cookie=server.cookie, csrf=server.csrf)
            check(status == 204, response)
            with sqlite3.connect(Path(temporary) / "luxdsp.sqlite3") as connection:
                row = connection.execute("SELECT profile_id FROM registered_players WHERE player_key = ?", (assigned,)).fetchone()
                check(row == (None,), row)
                connection.execute("DELETE FROM registered_players WHERE player_key = ?", (assigned,))
                connection.commit()
            status, _, response = server.request("DELETE", f"/api/profiles/{fir_profile_id}", cookie=server.cookie, csrf=server.csrf)
            check(status == 204, response)
            for impulse_id in (mono["id"], stereo["id"], same["id"], wav_impulse["id"]):
                status, _, response = server.request("DELETE", f"/api/fir-impulses/{impulse_id}", cookie=server.cookie, csrf=server.csrf)
                check(status == 204, response)
            status, _, response = server.request("GET", "/api/fir-impulses", cookie=server.cookie)
            check(status == 200 and json_body(response) == [], response)
            check(not any((Path(temporary) / "fir-impulses").iterdir()), list((Path(temporary) / "fir-impulses").iterdir()))

            oversized = b"0\n" * (16 * 1024 * 1024 + 1)
            status, _, response = server.request(
                "POST",
                "/api/fir-impulses?name=oversized&filename=oversized.txt&format=text&sample_rate_hz=48000",
                oversized,
                cookie=server.cookie,
                csrf=server.csrf,
            )
            check(status == 413, (status, response[:200]))

            # A filename with a path traversal is refused.
            assert_error(server, "POST", "/api/fir-impulses?name=escape&filename=../escape.txt&format=text&sample_rate_hz=48000", b"0.1\n", 422, "invalid_impulse")
        except AssertionError as error:
            failures.append(str(error))
        finally:
            server.stop()
    return failures


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    root = args.cwd.resolve()
    binary = (args.server or root / "publish/luxdsp").resolve()
    sox = args.sox.resolve()
    check(binary.is_file() and os.access(binary, os.X_OK), binary)
    check(sox.is_file() and os.access(sox, os.X_OK), sox)
    failures = run(root, binary, sox)
    if failures:
        raise AssertionError("profile_api_harness failures:\n" + "\n".join(failures))
    print("profile_api_harness: PASS")


if __name__ == "__main__":
    main()
