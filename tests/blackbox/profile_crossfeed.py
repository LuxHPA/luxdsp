#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Crossfeed at runtime: an engine without the `crossfeed` effect refuses a
profile that uses it before any audio; an engine with it plays the profile
as the same SoX does on its own."""

from __future__ import annotations

import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))

from lms_pipeline import PCM, run_runtime_case, runtime_document  # noqa: E402
from profile_api_harness import Server, json_body  # noqa: E402
from profile_channels import assert_refused_before_audio, check, runtime_payload  # noqa: E402


def engine_runs_crossfeed(sox: Path) -> bool:
    result = subprocess.run([str(sox), "--help-effect", "crossfeed"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=10, check=False)
    # The usage starts with a line that names the effect.
    return any(line == b"crossfeed" or line.startswith(b"crossfeed ") for line in result.stdout.splitlines())


def assert_engine_report(root: Path, server_binary: Path, sox: Path, runs: bool) -> None:
    """The effect is optional: listed when present, never a readiness problem."""
    with tempfile.TemporaryDirectory(prefix="luxdsp-crossfeed-engine-") as temporary:
        server = Server(root, server_binary, sox, Path(temporary))
        try:
            status, _, raw = server.request("GET", "/api/system", cookie=server.cookie)
            engine = json_body(raw)["engine"]
            check(status == 200 and engine["ready"] is True, engine)
            check(("crossfeed" in engine["effects"]) is runs, engine)
        finally:
            server.stop()


def assert_runtime(root: Path, server_binary: Path, sox: Path) -> None:
    source = runtime_payload()
    with tempfile.TemporaryDirectory(prefix="luxdsp-crossfeed-golden-") as temporary:
        input_path = Path(temporary) / "input.raw"
        output_path = Path(temporary) / "output.raw"
        input_path.write_bytes(source)
        raw = ["-t", "raw", "-e", "signed-integer", "-b", "32", "-L", "-r", "48000", "-c", "2"]
        result = subprocess.run(
            [str(sox), *raw, str(input_path), *raw, str(output_path), "crossfeed", "650", "9.5"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20, check=False,
        )
        check(result.returncode == 0, result.stderr[-1000:])
        golden = output_path.read_bytes()
    document = runtime_document([{"type": "crossfeed", "preset": "meier", "cutoff_hz": 650.0, "feed_db": 9.5}], "Crossfeed")
    run_runtime_case(
        root, server_binary, sox, name="crossfeed-meier", source_body=source, codec=b"p3421",
        expected=golden, formats=[PCM], profile_builder=lambda _server, _player: document,
    )


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    check(args.server.is_file() and os.access(args.server, os.X_OK), args.server)
    check(args.sox.is_file() and os.access(args.sox, os.X_OK), args.sox)
    root, server_binary, sox = args.cwd.resolve(), args.server.resolve(), args.sox.resolve()
    runs = engine_runs_crossfeed(sox)
    try:
        assert_engine_report(root, server_binary, sox, runs)
        if runs:
            assert_runtime(root, server_binary, sox)
            print("PASS crossfeed runtime matches SoX")
        else:
            assert_refused_before_audio(
                root, server_binary, sox, sox, runtime_document([{"type": "crossfeed", "preset": "bauer", "cutoff_hz": 700.0, "feed_db": 4.5}], "Crossfeed"),
                player_id="crossfeed-missing-effect", audio_ready=True,
                log_marker="engine_effect_missing (Profile) effect crossfeed",
            )
            print("PASS missing crossfeed effect: causal failure before audio")
    except Exception as error:
        print(f"FAIL {error}")
        return 1
    print("profile_crossfeed: PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
