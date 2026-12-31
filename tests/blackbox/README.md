# Black-box tests

Python scripts that test the published `luxdsp` from outside. Each script starts the server
itself, on `127.0.0.1` with free ports and a temporary data directory, drives it through its HTTP
API, its live hub and the WebSocket routes of the players, and stops it with `SIGTERM` at the end. The music server and the players are fakes in the scripts: a SlimProto
listener plays LMS, an HTTP server serves the tracks, and a client of the Lux protocol plays the
player. The audio a fake player receives is compared with direct runs of sox_ng2.

## Requirements

- Linux or macOS: the scripts use POSIX signals and write `/bin/sh` and `python3` stand-ins for
  sox_ng2.
- Python 3.9 or later with the `websockets` library, which the fake players use, and `python3`
  on the `PATH`.
- The server published for the host, usually into `publish/` of the repository:
  `dotnet publish LuxDsp.Server -c Release -r <rid> --self-contained -o publish`.
- The `sox_ng2` executable, passed with `--sox`; most scripts expect it to pass the startup check
  of the server.

The scripts start everything they test themselves. `roon_raat.py` and
`server_player_e2e.py` also need a LuxPlayer executable, and `roon_raat.py` the luxroonbroker repository next to this one and
`lsof`.

## Options

| Option | Meaning |
|---|---|
| `--server` | The `luxdsp` executable; where it is optional, `publish/luxdsp` under `--cwd` |
| `--sox` | The `sox_ng2` executable |
| `--cwd` | The working directory of the server; the repository root by default |

`--cwd` is required by `control_plane.py` and `lms_pre_prepare_controls.py`. `--server` is
optional in `api_smoke.py`, `fir_phase.py`, `lms_pipeline.py`, `process_budget.py`,
`profile_api_harness.py`, `roon_raat.py` and `server_player_e2e.py`, and required in the others. `--help` lists
the options of each script. From the repository root:

```sh
python3 tests/blackbox/api_smoke.py --server publish/luxdsp --sox publish/sox_ng2
```

Options of single scripts:

| Script | Option | Meaning |
|---|---|---|
| `api_smoke.py` | `--password` | The password of the remote access, set from the home network; a generated one by default |
| `lms_pipeline.py` | `--case` | The case to run, `happy` by default; the cases are listed below |
| `profile_channels.py` | `--sox-old` | A sox_ng2 without the `--channels` option, `work/sox-channel-before/sox` under `--cwd` by default; its checks are skipped when the file is missing |
| `queue_playback.py` | `--case` | A case to run, repeated for more, all by default: `gapless`, `seek-end`, `seek-last-sample`, `seek-cut-wav`, `seek-cut-flac`, `seek-last-song`, `removed`, `failed` |
| `roon_raat.py`, `server_player_e2e.py` | `--player` | The LuxPlayer executable, required |

## Scripts

| Script | Checks |
|---|---|
| `api_smoke.py` | Health, the local login, session and CSRF boundaries, cookie flags, malformed, unknown and oversized JSON, unsupported methods, the first source, the refusals of the logins of Jellyfin and Plex, the output configuration routes of an unknown player and a device buffer in two units, profile save, validation, optimistic concurrency and delete, logout, the password and the second factor set from the home network, persistence across a restart, the login through the proxy (`127.0.0.1` as the trusted proxy after the restart) with password and code, the refresh tokens with their rotation, grace and reuse, the browser refresh cookie, the source checked and changed through the proxy, the password and the second factor refused through it, the password kept out of the log, and the engine check isolated from an inherited `SOX_OPTS` |
| `control_plane.py` | The control-plane API against a fake LMS: session and CSRF on every mutating route, settings and their revisions, sources and transports of unknown kinds, a Roon source without a Core, a profile change applied to an active track in a new epoch, profile assignment to a second player, deletion of an assigned profile, the live hub closed when the session is revoked, logout and restart |
| `fir_library.py` | FIR impulse import from text and WAV, peak offset, variants of several files, 2x2 matrices, generation from the nearest upload, deletion guards and persistence across a restart |
| `fir_phase.py` | Variants generated at another rate (31 and 32 taps, 48 to 96 kHz and 96 to 44.1 kHz), played through the fake LMS and player and compared in phase and gain with a CPU run of sox_ng2 on the stored variant |
| `group_notifications.py` | 140 gapless tracks with a slow LMS reader: one `STMs` per track, one `STMu`, a Flush that drops a track not heard yet, and one taken ahead of the pending events |
| `live_hub.py` | The client of the live hub `/hubs/live` that `control_plane.py` uses: SignalR JSON over a WebSocket |
| `lms_pipeline.py` | One case per run of the path LMS → HTTP source → sox_ng2 → player, and the fixtures the other scripts import (see below) |
| `lms_pre_prepare_controls.py` | A volume and a Quit from LMS that arrive before the player has the `prepare` of the track, and the volume of a new output: 0 until LMS is set to another level than the one it held |
| `process_budget.py` | Two players sharing one pipeline: the continuation of an encoded track of the first player plays while the second waits, and both receive their exact PCM |
| `profile_api_harness.py` | The server fixture of the profile scripts; run directly, the profile and FIR impulse API: authentication, concurrency, text and WAV impulses, channel descriptions, deletion guards, size limit and path traversal |
| `profile_channels.py` | Channel selection of profile elements in the response graph and at runtime, bounded and reaped startup probes of a hanging or noisy sox_ng2, and, with `--sox-old`, the refusal of a profile on an engine without `--channels` |
| `profile_contract.py` | Profile document save, load and concurrency, refusal of old and unknown versions, and native DSD left untouched by a profile whose elements are bypassed |
| `profile_crossfeed.py` | Crossfeed at runtime equal to sox_ng2 on its own when the engine has the `crossfeed` effect, and the profile refused before any audio when it lacks it |
| `profile_response.py` | The response analysis of every element type, alone and in a chain, against references computed in Python |
| `profile_runtime.py` | EQ and FIR banks at runtime from PCM and DSD, PCM rate and depth conversion with and without dither, PCM to DSD64 and DSD64 to DSD128, each exact against an independent sox_ng2 run |
| `profile_transfer.py` | Profile import, export and import preview, authentication and CSRF, malformed and oversized bodies, and the round trip of a profile larger than 64 KiB |
| `queue_playback.py` | The queue LuxDSP keeps for a fake OpenSubsonic server, whose songs carry their name in the samples: what the player shows is what it plays. Three songs gapless and sample exact; a seek to the end of a song, within its last sample and past the audio of a file cut short, with a next song and on the last one; a song removed once the player is on it and before its position tells so; a next song that cannot be decoded |
| `roon_raat.py` | A fake Roon Core that sends the endpoint script of the luxroonbroker tests, a real LuxPlayer with its output on stdout: exact samples from the one asked for, at the instant asked for; pause and resume without a hole, seek, mute, a change of format, audio shorter than the output the engine wants ready, audio that comes after the start, a session that ends and the next one, a changed source and a player that leaves. With fake players, DSD from DSD64 to DSD1024 bit for bit, its pause inside a byte, late audio, silence and mute, the change to PCM, and its conversion for a player without DSD. The levels of an application that owns its volume, taken by the device without a zone, muted or not, and the volumes of the Core after them |
| `server_player_e2e.py` | A real LuxPlayer in middleware mode, configured by the server with its output on stdout: the player stays away from LMS until its configuration is saved through the API, a track through a FIR and a gain reaches stdout as the expected frames, the LMS events up to `STMu`, the end and stop of the playback, the player log read through the API, and a changed configuration that brings the player back active within 10 s |

### Cases of lms_pipeline.py

| Case | Checks |
|---|---|
| `happy` | A track from the fake LMS to the fake player: exact PCM, credit, end of stream and the LMS events `STMc`, `STMs`, `STMd`, `STMu` |
| `pcm-input` | Every PCM source as a direct sox_ng2 run gives it, with the adjustments LMS asks for ignored |
| `bit-perfect` | 16, 24 and 32-bit sources reaching the player unchanged |
| `bit-perfect-switch` | Bit-perfect, a profile and bit-perfect again during one track |
| `resume-swap` | A profile set around the resume of a paused track: once resumed, before a resume at an instant, and during a pause that ends by itself. The new epoch goes on, at its instant when it has one |
| `signal-path-args` | The arguments of the sox_ng2 processes that the signal path shows |
| `writer-queue` | The bounded queue towards a slow LMS and its teardown |
| `fair-select` | The cancellation of a player served while LMS floods the server |
| `cancel-reap` | A cancelled track killing and reaping its blocked sox_ng2 |
| `dsd-passthrough` | Native DSD reaching the player unchanged |
| `dsd-to-pcm` | DSD converted to PCM as sox_ng2 converts it |
| `opus` | An Opus conversion: the packets of a direct sox_ng2 encode, with the pre-skip in `prepare` and the padding of the last packet left out of the last block |
| `opus-swap` | A profile set during an Opus track: the new epoch's pre-skip ends where the old epoch stopped, and its packets are those of a direct sox_ng2 encode from the content frame at its start position |
| `group-fir-gapless` | Two tracks of the same format joined gaplessly through one FIR chain |
| `group-crossfade-src` | Tracks back to back through one rate conversion, with the crossfade and replay gain of LMS ignored |
| `group-delayed-next` | A next track that takes longer than the 500 ms grace |
| `group-three-track` | Three short tracks through the bounded queue of the group |
| `group-withdraw-next` | A Flush withdrawing the next track while it opens, before the chain and on the player, twice at once, and with the whole stream on a player that drains it, playing or paused, in PCM and DSD: the track being heard plays to its end and the track sent instead follows |
| `group-flush-encoded-reap` | A Flush reaping a slow encoded next decoder while the playing stream takes the track sent instead |
| `group-rate-boundary` | A track of another rate starting a new epoch |
| `fir-generated` | A stage at 96 kHz filtering with the variant generated from a 48 kHz upload |
| `fir-symlink` | A variant file replaced by a symbolic link, refused |
