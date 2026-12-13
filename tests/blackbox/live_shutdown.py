#!/usr/bin/env python3
"""Bounded black-box checks that an authenticated live hub connection closes on shutdown."""

from __future__ import annotations

import argparse
from pathlib import Path
import signal
import subprocess
import tempfile
import threading
import time

from live_hub import HubConnection, HubRefused
from profile_api_harness import Server, check


def assert_signal_closes(root: Path, binary: Path, sox: Path, sig: signal.Signals) -> None:
    with tempfile.TemporaryDirectory(prefix=f"luxdsp-live-{sig.name.lower()}-") as temporary:
        server = Server(root, binary, sox, Path(temporary))
        hub = None
        try:
            try:
                HubConnection(server.port, "luxhpa_session=not-a-session").close()
            except HubRefused as refused:
                check(refused.status == 401, (sig.name, refused))
            else:
                raise AssertionError((sig.name, "the hub accepted a connection without a session"))

            hub = HubConnection(server.port, server.cookie)
            state = hub.snapshot()
            check(set(state) == {"snapshot", "revision"}, (sig.name, state))
            check(set(state["snapshot"]) == {"players", "rejected_players", "settings", "profiles_version", "control"}, (sig.name, state))
            check(set(state["snapshot"]["settings"]) == {"revision", "source", "max_pipelines", "engine"}, (sig.name, state))
            check(state["snapshot"]["settings"]["source"]["kind"] == "lms", (sig.name, state))
            check(isinstance(state["revision"], int) and state["revision"] >= 1, (sig.name, state))

            closed: list[bool] = []
            error: list[BaseException] = []

            def read_until_closed() -> None:
                try:
                    closed.append(hub.wait_closed(8))
                except BaseException as exc:  # report socket failures from the reader
                    error.append(exc)

            reader = threading.Thread(target=read_until_closed, daemon=True)
            reader.start()
            started = time.monotonic()
            server.process.send_signal(sig)
            reader.join(timeout=8)
            elapsed = time.monotonic() - started
            check(not reader.is_alive(), (sig.name, "hub connection did not close", elapsed))
            check(not error and closed == [True], (sig.name, error, closed))
            try:
                server.process.wait(timeout=8)
            except subprocess.TimeoutExpired as exc:
                raise AssertionError((sig.name, "server still running")) from exc
            check(elapsed < 8, (sig.name, elapsed))
        finally:
            if hub is not None:
                hub.close()
            server.stop()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    check(args.server.is_file(), args.server)
    check(args.sox.is_file(), args.sox)
    for sig in (signal.SIGINT, signal.SIGTERM):
        assert_signal_closes(args.cwd.resolve(), args.server.resolve(), args.sox.resolve(), sig)
    print("live_shutdown: PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
