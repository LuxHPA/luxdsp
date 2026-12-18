#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Bounded black-box contract checks for profile documents."""

from __future__ import annotations

import argparse
import os
from pathlib import Path
import tempfile

from profile_api_harness import Server, check, error_code, json_body
from lms_pipeline import dff_payload, dsd_format, reverse_bits8, run_runtime_case, runtime_document




def run_dsd_runtime(root: Path, binary: Path, sox: Path) -> None:
    # A profile with no active effect leaves a natively supported DSD source untouched.
    payload = bytes.fromhex("963d1e72a4c83f51")
    document = runtime_document([{"type": "crossfeed", "preset": "bauer", "cutoff_hz": 700.0, "feed_db": 4.5, "bypass": True}, {"type": "gain", "channels": "all", "gain_db": -3.0, "bypass": True}])
    for bit_order, expected in (
        ("msb_first", payload),
        ("lsb_first", bytes(reverse_bits8(byte) for byte in payload)),
    ):
        run_runtime_case(
            root,
            binary,
            sox,
            name=f"profile-dsd-native-{bit_order}",
            source_body=dff_payload(payload),
            codec=b"d0000",
            expected=expected,
            formats=[dsd_format(bit_order)],
            profile_builder=lambda _server, _player_id, doc=document: doc,
        )


def run(root: Path, binary: Path, sox: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="luxdsp-profile-contract-") as temporary:
        server = Server(root, binary, sox, Path(temporary))
        try:
            document = runtime_document([{"type": "gain", "channels": "all", "gain_db": -2.0}], "contract-cas")

            # Save/load/CAS.
            status, _, raw = server.request("POST", "/api/profiles", document, cookie=server.cookie, csrf=server.csrf)
            check(status == 201, raw)
            saved = json_body(raw)
            profile_id = saved["id"]
            status, _, raw = server.request("GET", f"/api/profiles/{profile_id}", cookie=server.cookie)
            check(status == 200 and json_body(raw)["document"] == document, raw)
            stale = {"revision": 2, "document": {**document, "name": "stale"}}
            actual, _, raw = server.request("PUT", f"/api/profiles/{profile_id}", stale, cookie=server.cookie, csrf=server.csrf)
            check(actual == 409 and error_code(raw) == "revision_conflict", raw)

            # The previous format and unknown versions are refused.
            legacy = {"schema_version": 3, "mode": "generated", "modules": []}
            actual, _, raw = server.request("POST", "/api/profiles", legacy, cookie=server.cookie, csrf=server.csrf)
            check(actual == 422, (actual, raw))
            actual, _, raw = server.request("POST", "/api/profiles", {**document, "version": 2}, cookie=server.cookie, csrf=server.csrf)
            check(actual == 422 and error_code(raw) == "unsupported_profile_version", raw)
            print("profile_contract: PASS")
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
    root = args.cwd.resolve()
    binary = args.server.resolve()
    sox = args.sox.resolve()
    run(root, binary, sox)
    run_dsd_runtime(root, binary, sox)


if __name__ == "__main__":
    main()
