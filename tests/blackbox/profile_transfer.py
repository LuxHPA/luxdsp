#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box import, export and import-preview checks for the profile document."""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import sys
import tempfile
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parent))

from profile_api_harness import Server, check, error_code, json_body, upload_text  # noqa: E402
from lms_pipeline import fir_element, runtime_document  # noqa: E402

SHAPES = ("peak", "low_shelf", "high_shelf", "high_pass", "low_pass", "notch", "all_pass")


def complete_document(stereo_id: str, matrix_id: str) -> dict[str, Any]:
    """Every element type, every EQ shape, a bypassed element and a headroom."""
    elements: list[dict[str, Any]] = [
        {
            "type": "eq",
            "channels": "all" if index % 2 == 0 else [index % 2 + 1],
            "shape": shape,
            "frequency_hz": 100.0 * (index + 1),
            "q": 0.7 + index / 10,
            **({"gain_db": -3.5 + index} if shape in ("peak", "low_shelf", "high_shelf") else {}),
        }
        for index, shape in enumerate(SHAPES)
    ]
    elements += [
        fir_element(stereo_id),
        fir_element(matrix_id),
        {"type": "gain", "channels": "all", "gain_db": -1.25},
        {"type": "gain", "channels": [2], "gain_db": 0.5},
        {"type": "delay", "channels": [1], "delay_ms": 0.75},
        {"type": "crossfeed", "preset": "custom", "cutoff_hz": 950.0, "feed_db": 8.5},
        {"type": "crossfeed", "preset": "meier", "cutoff_hz": 650.0, "feed_db": 9.5, "bypass": True},
        {"type": "gain", "channels": "all", "gain_db": -12.0, "bypass": True},
    ]
    return {**runtime_document(elements, "Complete profile"), "headroom_db": -6.0}


def request(server: Server, method: str, path: str, body: Any = None, status: int = 200) -> Any:
    actual, _, raw = server.request(method, path, body, cookie=server.cookie, csrf=server.csrf)
    check(actual == status, (method, path, actual, raw))
    return json_body(raw) if raw else None


def assert_invalid(response: dict[str, Any], code: str) -> None:
    validation = response.get("validation")
    check(isinstance(validation, dict) and validation.get("status") == "invalid", response)
    error = validation.get("error")
    check(isinstance(error, dict) and error.get("code") == code, response)
    # The client builds the text of a failure from its code and parameters.
    check("message" not in error and isinstance(error.get("params"), dict) and error["params"], response)


def run(root: Path, binary: Path, sox: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="luxdsp-transfer-") as temporary:
        server = Server(root, binary, sox, Path(temporary))
        try:
            stereo = upload_text(server, "stereo", 48000, b"1 0.5\n0.25 0\n")
            matrix = upload_text(server, "matrix", 48000, b"1 0 0 1\n0.5 0.25 0.25 0.5\n")
            document = complete_document(stereo["id"], matrix["id"])

            # Import-preview is a pure preview: no profile or impulse is created.
            before = (request(server, "GET", "/api/profiles"), request(server, "GET", "/api/fir-impulses"))
            preview = request(server, "POST", "/api/profiles/import-preview", document)
            check(preview == {"document": document, "validation": {"status": "valid"}}, preview)

            for crossfeed in (
                {"type": "crossfeed", "preset": "custom", "cutoff_hz": 2500.0, "feed_db": 4.5},
                {"type": "crossfeed", "preset": "custom", "cutoff_hz": 700.0, "feed_db": 16.0},
                {"type": "crossfeed", "preset": "chu_moy", "cutoff_hz": 700.0, "feed_db": 4.5},
            ):
                assert_invalid(request(server, "POST", "/api/profiles/import-preview", runtime_document([crossfeed], "Crossfeed")), "invalid_profile")

            # Semantic problems keep the document editable.
            missing = runtime_document([fir_element("00000000-0000-4000-8000-000000000000")], "Missing FIR")
            response = request(server, "POST", "/api/profiles/import-preview", missing)
            check(response["document"] == missing, response)
            assert_invalid(response, "not_found")
            assert_invalid(request(server, "POST", "/api/profiles/import-preview", {**document, "name": "   "}), "invalid_profile")
            for unsupported, code in (
                ({**document, "format": "other"}, "unsupported_profile_format"),
                ({**document, "version": 2}, "unsupported_profile_version"),
            ):
                status, _, raw = server.request("POST", "/api/profiles/import-preview", unsupported, cookie=server.cookie, csrf=server.csrf)
                check(status == 422 and error_code(raw) == code, (status, raw))
            check((request(server, "GET", "/api/profiles"), request(server, "GET", "/api/fir-impulses")) == before, "import-preview mutated state")

            # Authentication and CSRF are required before parsing.
            status, _, raw = server.request("POST", "/api/profiles/import-preview", document)
            check(status == 401 and error_code(raw) == "unauthorized", (status, raw))
            status, _, raw = server.request("POST", "/api/profiles/import-preview", document, cookie=server.cookie)
            check(status == 403 and error_code(raw) == "forbidden", (status, raw))

            # Malformed, oversized and structurally foreign bodies are fatal.
            status, _, raw = server.request("POST", "/api/profiles/import-preview", b'{"format":', cookie=server.cookie, csrf=server.csrf)
            check(status == 400, (status, raw))
            oversized = b'{"x":"' + b"a" * (5 * 1024 * 1024) + b'"}'
            status, _, raw = server.request("POST", "/api/profiles/import-preview", oversized, cookie=server.cookie, csrf=server.csrf)
            check(status == 413, (status, raw))
            for fatal in (
                {"schema_version": 3, "mode": "generated", "modules": []},
                {**document, "conversion": {}},
                {**document, "elements": [{**document["elements"][0], "unknown": 1}]},
                {**document, "elements": [{"id": "x", "name": "x", "bypass": False, "type": "band_pass", "channels": "all", "frequency_hz": 1000, "q": 1}]},
            ):
                status, _, raw = server.request("POST", "/api/profiles/import-preview", fatal, cookie=server.cookie, csrf=server.csrf)
                check(status == 422, (status, raw))

            # Export returns the saved document; importing it again yields an
            # identical profile, and its export is identical too.
            created = request(server, "POST", "/api/profiles", document, 201)
            check(created["document"] == document, created)
            exported = request(server, "GET", f"/api/profiles/{created['id']}/export")
            check(exported == document, exported)
            reimported = request(server, "POST", "/api/profiles/import-preview", exported)
            check(reimported == {"document": exported, "validation": {"status": "valid"}}, reimported)
            copy = request(server, "POST", "/api/profiles", reimported["document"], 201)
            check(copy["id"] != created["id"], copy)
            status, _, first = server.request("GET", f"/api/profiles/{created['id']}/export", cookie=server.cookie)
            status_copy, _, second = server.request("GET", f"/api/profiles/{copy['id']}/export", cookie=server.cookie)
            check(status == status_copy == 200 and first == second, (first, second))

            # A saved profile larger than 64 KiB round-trips through export
            # and import.
            large = runtime_document(
                [
                    {**fir_element(stereo["id"]), "id": f"element-{index}-{'x' * 110}", "name": "\U0001d11e" * 128}
                    for index in range(64)
                ],
                "Large saved profile",
            )
            check(len(json.dumps(large)) > 64 * 1024, "fixture did not exceed the former limit")
            saved = request(server, "POST", "/api/profiles", large, 201)
            large_export = request(server, "GET", f"/api/profiles/{saved['id']}/export")
            check(large_export == large, "large profile changed on export")
            check(request(server, "POST", "/api/profiles/import-preview", large_export)["validation"] == {"status": "valid"}, "large import")
            request(server, "POST", "/api/profiles", {**large, "elements": large["elements"] + [{"type": "crossfeed", "preset": "bauer", "cutoff_hz": 700.0, "feed_db": 4.5, "id": "extra", "name": "", "bypass": False}]}, 422)

            print("profile_transfer: PASS")
        finally:
            server.stop()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    check(args.server.is_file() and os.access(args.server, os.X_OK), args.server)
    check(args.sox.is_file() and os.access(args.sox, os.X_OK), args.sox)
    run(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
