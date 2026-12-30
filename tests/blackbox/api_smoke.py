#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box HTTP checks for the real LuxDSP server binary.

Only the Python standard library is used. The configured SoX fork binary
performs the SoX validation; no fake audio or shell command is involved.
"""

from __future__ import annotations

import http.client
import argparse
import base64
import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import signal
import socket
import subprocess
import tempfile
import threading
import time
from typing import Any

from lms_pipeline import lms_settings, runtime_document


def fail(message: str) -> None:
    raise AssertionError(message)


def check(condition: bool, message: str) -> None:
    if not condition:
        fail(message)


def json_body(body: bytes) -> dict[str, Any] | list[Any]:
    try:
        return json.loads(body.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        fail(f"response was not JSON: {error}; body={body[:300]!r}")
        raise AssertionError


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


class ServerProcess:
    def __init__(
        self,
        data_dir: Path,
        root: Path,
        server_binary: Path,
        sox_path: Path,
        trusted_proxies: str = "",
    ) -> None:
        self.data_dir = data_dir
        self.root = root
        self.server_binary = server_binary
        self.sox_path = sox_path
        self.expected_audio_ready = sox_supports_format(sox_path)
        self.port = free_port()
        self.log_path = data_dir / f"server-{self.port}.log"
        self._log = self.log_path.open("w", encoding="utf-8")
        env = os.environ.copy()
        env.update(
            {
                "LUXDSP_BIND": f"127.0.0.1:{self.port}",
                "LUXDSP_DATA_DIR": str(data_dir),
                "LUXDSP_SOX_PATH": str(sox_path),
                # A direct exec must not inherit arbitrary SoX option strings.
                "SOX_OPTS": "--definitely-invalid-inherited-option",
                "LUXDSP_LOG_LEVEL": "info",
                # 127.0.0.1 as the trusted proxy makes every request of the client come through the proxy.
                "LUXDSP_TRUSTED_PROXIES": trusted_proxies,
            }
        )
        self.process = subprocess.Popen(
            [str(self.server_binary)],
            cwd=self.root,
            env=env,
            stdout=self._log,
            stderr=subprocess.STDOUT,
            text=True,
        )
        try:
            self.wait_until_ready()
        except BaseException:
            # The caller only stops a server it received.
            self.stop()
            raise

    def wait_until_ready(self) -> None:
        deadline = time.monotonic() + 10
        last_error = "server did not start"
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                log = self.log_path.read_text(encoding="utf-8", errors="replace")
                fail(f"server exited with {self.process.returncode}: {log[-2000:]}")
            try:
                status, _, body = self.request("GET", "/api/health")
                if status == 200:
                    payload = json_body(body)
                    engine = {key: value for key, value in payload.items() if key != "source_problem"}
                    check(engine == {"status": "ok", "audio_ready": self.expected_audio_ready}, f"bad health: {payload!r}")
                    return
                last_error = f"health status {status}"
            except OSError as error:
                last_error = str(error)
            time.sleep(0.05)
        fail(last_error)

    def request(
        self,
        method: str,
        path: str,
        body: Any | None = None,
        *,
        cookie: str | None = None,
        csrf: str | None = None,
    ) -> tuple[int, dict[str, str], bytes]:
        headers = {"Accept": "application/json"}
        payload: bytes | None = None
        if body is not None:
            payload = body if isinstance(body, bytes) else json.dumps(body, separators=(",", ":")).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if cookie:
            headers["Cookie"] = cookie
        if csrf:
            headers["X-CSRF-Token"] = csrf
        connection = http.client.HTTPConnection("127.0.0.1", self.port, timeout=5)
        try:
            connection.request(method, path, body=payload, headers=headers)
            response = connection.getresponse()
            # Repeated headers, such as two Set-Cookie, are kept one per line
            response_headers: dict[str, str] = {}
            for name, value in response.getheaders():
                key = name.lower()
                response_headers[key] = f"{response_headers[key]}\n{value}" if key in response_headers else value
            return response.status, response_headers, response.read()
        finally:
            connection.close()


    def stop(self) -> str:
        if self.process.poll() is None:
            self.process.send_signal(signal.SIGTERM)
            try:
                self.process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(timeout=5)
        self._log.close()
        return self.log_path.read_text(encoding="utf-8", errors="replace")


def error_code(body: bytes) -> str:
    payload = json_body(body)
    check(isinstance(payload, dict) and isinstance(payload.get("error"), dict), f"bad error body: {payload!r}")
    return str(payload["error"].get("code"))


def sox_supports_format(path: Path) -> bool:
    """Expect audio readiness only from a SoX that reads WAV; the fork passes the full startup check."""
    try:
        environment = os.environ.copy()
        environment.pop("SOX_OPTS", None)
        result = subprocess.run(
            [str(path), "--help-format", "wav"],
            env=environment,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            timeout=5,
            check=False,
        )
    except (OSError, subprocess.TimeoutExpired):
        return False
    text = (result.stdout + result.stderr).decode("utf-8", errors="replace")
    return any(
        line.split(":", 1)[1].strip().lower() == "yes"
        for line in text.splitlines()
        if ":" in line and line.split(":", 1)[0].strip().lower() == "reads"
    )


def totp(secret: str, counter: int) -> str:
    """The code of RFC 6238 (SHA-1, 6 digits, 30 s) for the step `counter`."""
    key = base64.b32decode(secret + "=" * (-len(secret) % 8))
    digest = hmac.new(key, counter.to_bytes(8, "big"), hashlib.sha1).digest()
    offset = digest[-1] & 0x0F
    value = int.from_bytes(digest[offset : offset + 4], "big") & 0x7FFFFFFF
    return f"{value % 1_000_000:06d}"


def login(server: ServerProcess, password: str, code: str | None = None) -> tuple[str, str, dict[str, str]]:
    request: dict[str, Any] = {"password": password}
    if code is not None:
        request["totp"] = code
    status, headers, body = server.request("POST", "/api/auth/login", request)
    check(status == 200, f"correct login status={status}, body={body!r}")
    check(password.encode("utf-8") not in body, "password leaked in successful-login response")
    payload = json_body(body)
    check(payload.get("authenticated") is True, f"login response={payload!r}")
    csrf = str(payload.get("csrf_token", ""))
    check(bool(csrf), "login did not return csrf_token")
    set_cookie = headers.get("set-cookie", "")
    check("luxhpa_session=" in set_cookie, f"session cookie missing: {set_cookie!r}")
    cookie = set_cookie.split(";", 1)[0]
    return cookie, csrf, headers


def profile_by_id(profiles: list[Any], profile_id: str) -> dict[str, Any]:
    matches = [item for item in profiles if isinstance(item, dict) and item.get("id") == profile_id]
    check(len(matches) == 1, f"profile {profile_id} not found in {profiles!r}")
    return matches[0]


def resolve_path(value: Path | None, root: Path, default: Path) -> Path:
    if value is None:
        return default.resolve()
    return (root / value if not value.is_absolute() else value).resolve()


def concurrent_requests(
    server: ServerProcess,
    requests: list[tuple[str, str, Any, str | None, str | None]],
) -> list[tuple[int, dict[str, str], bytes]]:
    barrier = threading.Barrier(len(requests))
    results: list[tuple[int, dict[str, str], bytes] | None] = [None] * len(requests)

    def run(index: int, request: tuple[str, str, Any, str | None, str | None]) -> None:
        method, path, body, cookie, csrf = request
        barrier.wait()
        results[index] = server.request(method, path, body, cookie=cookie, csrf=csrf)

    threads = [threading.Thread(target=run, args=(index, request)) for index, request in enumerate(requests)]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join(timeout=10)
        check(not thread.is_alive(), "concurrent request did not finish")
    return [result for result in results if result is not None]


def main() -> None:
    parser = argparse.ArgumentParser(description="Run the LuxDSP HTTP API checks.")
    parser.add_argument("--cwd", type=Path, help="repository root used as server working directory")
    parser.add_argument("--server", type=Path, help="path to the luxdsp executable")
    parser.add_argument("--sox", type=Path, required=True, help="path to the real SoX executable")
    parser.add_argument("--password", help="ephemeral test password; generated when omitted")
    args = parser.parse_args()
    root = (args.cwd or Path(__file__).resolve().parents[2]).resolve()
    server_binary = resolve_path(args.server, root, root / "publish/luxdsp")
    sox_path = (root / args.sox).resolve()
    password = args.password or secrets.token_urlsafe(24)
    check(server_binary.is_file() and os.access(server_binary, os.X_OK), f"server binary not executable: {server_binary}")
    check(sox_path.is_file() and os.access(sox_path, os.X_OK), f"SoX binary not executable: {sox_path}")
    document = runtime_document(
        [
            {"type": "gain", "channels": "all", "gain_db": -3.0},
            {"type": "eq", "channels": "all", "shape": "peak", "frequency_hz": 1000.0, "q": 1.0, "gain_db": 2.5},
        ],
        "Living room",
    )
    with tempfile.TemporaryDirectory(prefix="luxdsp-api-smoke-") as temporary:
        data_dir = Path(temporary)
        server = ServerProcess(data_dir, root, server_binary, sox_path)
        first_log = ""
        try:
            status, _, body = server.request("GET", "/api/health")
            check(
                status == 200
                and json_body(body) == {"status": "ok", "audio_ready": sox_supports_format(sox_path), "source_problem": "no_source"},
                "health contract failed",
            )
            status, _, body = server.request("GET", "/api/auth/login")
            check(status == 405 and error_code(body) == "method_not_allowed", f"unsupported method response: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/auth/login", b'{"password":')
            check(status == 400 and error_code(body) == "invalid_request", f"malformed JSON response: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/auth/login", b'{"password":"x","unknown":1}')
            check(status == 422 and error_code(body) == "invalid_request", f"unknown JSON field response: {status}, {body!r}")
            oversized = b'{"password":"' + (b"x" * (64 * 1024)) + b'"}'
            status, _, body = server.request("POST", "/api/auth/login", oversized)
            check(status == 413 and error_code(body) == "invalid_request", f"oversized JSON response: {status}, {body!r}")
            for endpoint in ("/api/auth/session", "/api/profiles", "/api/players", "/api/players/smoke/output-config"):
                status, _, body = server.request("GET", endpoint)
                check(status == 401 and error_code(body) == "unauthorized", f"{endpoint} leaked without auth")

            # A direct request opens a local session without checking the password
            cookie, csrf, cookie_headers = login(server, "wrong-password")
            set_cookie = cookie_headers["set-cookie"]
            check("HttpOnly" in set_cookie and "SameSite=Strict" in set_cookie and "Path=/" in set_cookie, f"cookie flags missing: {set_cookie!r}")
            check("Secure" not in set_cookie, "Secure unexpectedly set for default HTTP config")
            status, _, body = server.request("GET", "/api/auth/session", cookie=cookie)
            check(status == 200 and json_body(body) == {"authenticated": True, "csrf_token": csrf}, "session did not round-trip")

            # A new server has no music server until one is saved
            status, _, body = server.request("GET", "/api/settings", cookie=cookie)
            settings = json_body(body)
            check(status == 200 and settings["revision"] == 1 and settings["source"] is None, f"new server has a source: {settings!r}")
            configured = lms_settings(settings, free_port())
            status, _, body = server.request("PUT", "/api/settings", configured, cookie=cookie, csrf=csrf)
            check(status == 200 and json_body(body)["source"] == configured["source"], f"source not saved: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/health")
            check(status == 200 and "source_problem" not in json_body(body), f"health still without a source: {body!r}")
            status, _, body = server.request("GET", "/api/system", cookie=cookie)
            sources = json_body(body)["sources"]
            check(
                status == 200
                and sources == [
                    {"kind": "lms", "name": "LMS", "transports": ["slimproto"]},
                    {"kind": "roon", "name": "Roon", "transports": ["slimproto", "raat"]},
                    {"kind": "opensubsonic", "name": "Navidrome / OpenSubsonic", "transports": []},
                    {"kind": "jellyfin", "name": "Jellyfin", "transports": []},
                    {"kind": "plex", "name": "Plex", "transports": []},
                ],
                f"sources mismatch: {sources!r}",
            )

            # The music servers with a login save the source once the user approves a code: a save without the login is
            # refused, and so are the code of a server that does not answer and one that was not given
            for kind in ("jellyfin", "plex"):
                source = {"address": f"http://127.0.0.1:{free_port()}", "accepted_certificate": None, "libraries": []}
                refusals = [
                    ("PUT", "/api/settings", {**configured, "revision": 2, "source": {"kind": kind, **source}}, "login_required"),
                    ("POST", f"/api/settings/{kind}-libraries", source, "login_required"),
                    ("POST", f"/api/settings/{kind}-code", source, "unreachable"),
                    ("POST", f"/api/settings/{kind}-code/login", {"code": "0000"}, "code_expired"),
                ]
                for method, path, request, reason in refusals:
                    status, _, body = server.request(method, path, request, cookie=cookie, csrf=csrf)
                    check(status == 422 and error_code(body) == f"{kind}_{reason}", f"{kind} {path}: {status}, {body!r}")

            # The output configuration of a player the server does not know
            output = {
                "name": "Living room",
                "config": {
                    "device": {"backend": "stdout", "id": None},
                    "volume": "software",
                    "mixer": None,
                    "dsd": None,
                    "access": "shared",
                    "max_rate_hz": None,
                    "rates_hz": [48000],
                    "output_buffer_kib": None,
                    "device_buffer": None,
                    "device_period": None,
                    "pcm_sample": None,
                    "io": None,
                    "alsa_double_open": False,
                    "alsa_pcm_bridge": False,
                    "realtime_priority": None,
                    "rate_change_delay_ms": 0,
                    "dsd_switch_delay_ms": 0,
                    "idle_close_seconds": None,
                },
            }
            status, _, body = server.request("GET", "/api/players/smoke/output-config", cookie=cookie)
            check(status == 404 and error_code(body) == "not_found", f"output configuration of an unknown player: {status}, {body!r}")
            for method, path in (("POST", "/api/players/smoke/output-config/check"), ("PUT", "/api/players/smoke/output-config")):
                status, _, body = server.request(method, path, output, cookie=cookie, csrf=csrf)
                check(status == 404 and error_code(body) == "not_found", f"{method} {path} of an unknown player: {status}, {body!r}")
            both_units = {**output, "config": {**output["config"], "device_buffer": {"milliseconds": 50, "frames": 2048}}}
            status, _, body = server.request("PUT", "/api/players/smoke/output-config", both_units, cookie=cookie, csrf=csrf)
            check(status == 400 and error_code(body) == "invalid_request", f"device buffer in two units: {status}, {body!r}")

            status, _, body = server.request("GET", "/api/profiles", cookie=cookie)
            initial_profiles = json_body(body)
            check(status == 200 and initial_profiles == [], f"profile list not empty: {initial_profiles!r}")

            for supplied_csrf in (None, "wrong-csrf"):
                status, _, body = server.request("POST", "/api/profiles", document, cookie=cookie, csrf=supplied_csrf)
                check(status == 403 and error_code(body) == "forbidden", f"profile create accepted CSRF={supplied_csrf!r}")

            status, _, body = server.request("POST", "/api/profiles", document, cookie=cookie, csrf=csrf)
            check(status == 201, f"profile create failed: {status}, {body!r}")
            created = json_body(body)
            profile_id = str(created["id"])
            check(created["revision"] == 1 and created["document"] == document, f"created profile mismatch: {created!r}")

            invalid_document = runtime_document([{"type": "gain", "channels": "all", "gain_db": 9999.0}], "should-not-save")
            invalid_body = {"document": invalid_document, "revision": 1}
            status, _, body = server.request("PUT", f"/api/profiles/{profile_id}", invalid_body, cookie=cookie, csrf=csrf)
            check(status == 422 and error_code(body) == "invalid_profile", f"invalid save was accepted: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/profiles", cookie=cookie)
            current = profile_by_id(json_body(body), profile_id)
            check(current["revision"] == 1 and current["document"]["name"] == "Living room", f"invalid save changed profile: {current!r}")

            stale_body = {"document": document, "revision": 0}
            status, _, body = server.request("PUT", f"/api/profiles/{profile_id}", stale_body, cookie=cookie, csrf=csrf)
            check(status == 400, "revision zero did not fail validation")
            status, _, body = server.request("PUT", f"/api/profiles/{profile_id}", {"document": document, "revision": 99}, cookie=cookie, csrf=csrf)
            check(status == 409 and error_code(body) == "revision_conflict", "stale revision was not rejected")

            status, _, body = server.request("DELETE", f"/api/profiles/{profile_id}", cookie=cookie, csrf=csrf)
            check(status == 204, f"profile delete failed: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/profiles", cookie=cookie)
            check(not any(item.get("id") == profile_id for item in json_body(body)), "deleted profile still listed")

            status, _, body = server.request("POST", "/api/profiles", document, cookie=cookie, csrf=csrf)
            check(status == 201, f"persistence fixture create failed: {status}, {body!r}")
            persisted_id = str(json_body(body)["id"])
            status, headers, body = server.request("POST", "/api/auth/logout", cookie=cookie, csrf=csrf)
            check(status == 204 and "Max-Age=0" in headers.get("set-cookie", ""), "logout did not clear cookie")
            status, _, body = server.request("GET", "/api/auth/session", cookie=cookie)
            check(status == 401 and error_code(body) == "unauthorized", "logout did not revoke session")

            # The password and the second factor are set from the home network, the second factor confirmed by a
            # code of its secret
            cookie, csrf, _ = login(server, password)
            status, _, body = server.request("GET", "/api/remote-access", cookie=cookie)
            check(status == 200 and json_body(body) == {"password_set": False, "totp_enabled": False, "devices": [], "locked": False}, f"remote access: {status}, {body!r}")
            status, _, body = server.request("PUT", "/api/remote-access/password", {"password": ""}, cookie=cookie, csrf=csrf)
            check(status == 400 and error_code(body) == "invalid_request", f"empty password accepted: {status}, {body!r}")
            status, _, body = server.request("PUT", "/api/remote-access/password", {"password": password}, cookie=cookie, csrf=csrf)
            check(status == 204, f"password not set: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/remote-access", cookie=cookie)
            check(status == 200 and json_body(body) == {"password_set": True, "totp_enabled": False, "devices": [], "locked": False}, f"remote access: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/remote-access/totp", {}, cookie=cookie, csrf=csrf)
            setup = json_body(body)
            check(status == 200 and setup["uri"].startswith("otpauth://totp/") and setup["qr_svg"].lstrip().startswith(("<svg", "<?xml")), f"totp setup: {status}, {body[:300]!r}")
            totp_secret = str(setup["secret"])
            # Every code derives from this step: the server takes a step until the next one is over, so the checks
            # below hold whichever step the clock reaches meanwhile
            if 30 - time.time() % 30 < 2:
                time.sleep(30 - time.time() % 30)
            step = int(time.time() // 30)
            status, _, body = server.request("PUT", "/api/remote-access/totp", {"secret": totp_secret, "code": "000000"}, cookie=cookie, csrf=csrf)
            check(status == 422 and error_code(body) == "wrong_totp", f"wrong totp activation: {status}, {body!r}")
            # The code of the previous step leaves the current and the next one to the logins through the proxy
            status, _, body = server.request("PUT", "/api/remote-access/totp", {"secret": totp_secret, "code": totp(totp_secret, step - 1)}, cookie=cookie, csrf=csrf)
            check(status == 204, f"totp activation: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/remote-access", cookie=cookie)
            check(json_body(body)["totp_enabled"] is True, f"totp not enabled: {body!r}")
            local_cookie = cookie
        finally:
            first_log = server.stop()
        check(password not in first_log, "remote access password appeared in server logs")

        server = ServerProcess(data_dir, root, server_binary, sox_path, "127.0.0.1")
        try:
            status, _, body = server.request("GET", "/api/auth/session", cookie=local_cookie)
            check(status == 401, "a local session counted through the proxy")
            status, _, body = server.request("POST", "/api/auth/login", {"password": "wrong-password", "totp": totp(totp_secret, step)})
            check(status == 403 and error_code(body) == "wrong_credentials", f"wrong password through the proxy: {status}, {body!r}")
            check(password.encode("utf-8") not in body, "password leaked in wrong-login response")
            status, _, body = server.request("POST", "/api/auth/login", {"password": password})
            check(status == 403 and error_code(body) == "wrong_credentials", f"login without code: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/auth/login", {"password": password, "totp": totp(totp_secret, step - 1)})
            check(status == 403 and error_code(body) == "wrong_credentials", f"used code accepted: {status}, {body!r}")

            # An app names its device and receives the refresh token in the answer
            status, headers, body = server.request("POST", "/api/auth/login", {"password": password, "totp": totp(totp_secret, step), "device_name": "Smoke phone"})
            app = json_body(body)
            check(status == 200 and isinstance(app.get("refresh_token"), str), f"app login: {status}, {body!r}")
            check("Secure" in headers.get("set-cookie", "") and "luxhpa_refresh" not in headers.get("set-cookie", ""), f"app cookies: {headers.get('set-cookie')!r}")
            first_token = str(app["refresh_token"])
            status, _, body = server.request("POST", "/api/auth/refresh", {"token": first_token})
            check(status == 200, f"refresh: {status}, {body!r}")
            # The replaced token is still taken within its grace; an older one revokes the device
            status, _, body = server.request("POST", "/api/auth/refresh", {"token": first_token})
            check(status == 200, f"refresh within the grace: {status}, {body!r}")
            retried = str(json_body(body)["refresh_token"])
            status, _, body = server.request("POST", "/api/auth/refresh", {"token": first_token})
            check(status == 401, f"reused refresh token accepted: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/auth/refresh", {"token": retried})
            check(status == 401, f"revoked device refreshed: {status}, {body!r}")

            # A browser receives the refresh token in its cookie, sent to the refresh only
            status, headers, body = server.request("POST", "/api/auth/login", {"password": password, "totp": totp(totp_secret, step + 1)})
            check(status == 200 and "refresh_token" not in json_body(body), f"browser login: {status}, {body!r}")
            set_cookies = headers.get("set-cookie", "").split("\n")
            refresh_cookie = next((value for value in set_cookies if value.startswith("luxhpa_refresh=")), "")
            check("Path=/api/auth/refresh" in refresh_cookie and "Secure" in refresh_cookie and "HttpOnly" in refresh_cookie, f"refresh cookie: {set_cookies!r}")
            cookie = next(value for value in set_cookies if value.startswith("luxhpa_session=")).split(";", 1)[0]
            csrf = str(json_body(body)["csrf_token"])
            status, _, body = server.request("POST", "/api/auth/refresh", {}, cookie=refresh_cookie.split(";", 1)[0])
            check(status == 200, f"browser refresh: {status}, {body!r}")

            # The source is checked and changed through the proxy as from home; the password and the second factor
            # are not
            status, _, body = server.request("POST", "/api/settings/source-check", {"host": "127.0.0.1", "port": free_port()}, cookie=cookie, csrf=csrf)
            check(status == 200 and json_body(body)["reachable"] is False, f"source check through the proxy: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/settings/roon-profiles", {"host": "not a host"}, cookie=cookie, csrf=csrf)
            check(status == 400 and error_code(body) == "invalid_request", f"roon profiles through the proxy: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/settings", cookie=cookie)
            current_settings = json_body(body)
            moved = {**current_settings, "source": {**current_settings["source"], "host": "192.0.2.10"}}
            status, _, body = server.request("PUT", "/api/settings", moved, cookie=cookie, csrf=csrf)
            check(status == 200 and json_body(body)["source"]["host"] == "192.0.2.10", f"source not changed through the proxy: {status}, {body!r}")
            status, _, body = server.request("POST", "/api/remote-access/totp", {}, cookie=cookie, csrf=csrf)
            check(status == 403, f"totp setup through the proxy: {status}, {body!r}")
            status, _, body = server.request("PUT", "/api/remote-access/password", {"password": "another password"}, cookie=cookie, csrf=csrf)
            check(status == 403, f"password changed through the proxy: {status}, {body!r}")
            status, _, body = server.request("GET", "/api/remote-access", cookie=cookie)
            devices = json_body(body)["devices"]
            check(status == 200 and len(devices) == 1, f"the revoked device is still listed: {devices!r}")
            status, _, body = server.request("GET", "/api/profiles", cookie=cookie)
            persisted = profile_by_id(json_body(body), persisted_id)
            check(persisted["revision"] == 1 and persisted["document"]["name"] == "Living room", f"SQLite profile did not persist: {persisted!r}")
            concurrent_a = {"document": {**document, "name": "Concurrent A"}, "revision": 1}
            concurrent_b = {"document": {**document, "name": "Concurrent B"}, "revision": 1}
            concurrent_results = concurrent_requests(
                server,
                [
                    ("PUT", f"/api/profiles/{persisted_id}", concurrent_a, cookie, csrf),
                    ("PUT", f"/api/profiles/{persisted_id}", concurrent_b, cookie, csrf),
                ],
            )
            statuses = sorted(result[0] for result in concurrent_results)
            check(statuses == [200, 409], f"same-revision PUTs did not resolve as one success/one conflict: {statuses!r}")
            check(all(status != 500 for status in statuses), f"same-revision PUT returned server error: {statuses!r}")
            status, _, body = server.request("GET", "/api/profiles", cookie=cookie)
            concurrent_profile = profile_by_id(json_body(body), persisted_id)
            check(concurrent_profile["revision"] == 2 and concurrent_profile["document"]["name"] in {"Concurrent A", "Concurrent B"}, f"concurrent winner not committed: {concurrent_profile!r}")
        finally:
            second_log = server.stop()
        check(password not in second_log, "remote access password appeared in restart logs")

    print("api_smoke: PASS")


if __name__ == "__main__":
    main()
