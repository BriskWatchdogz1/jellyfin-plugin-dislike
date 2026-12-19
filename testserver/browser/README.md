# Browser check: skip after a dislike from elsewhere

Drives a headless LibreWolf (or Firefox) over WebDriver BiDi against the local test server (localhost only).
Tab A plays music muted and slowed down (`PLAYBACK_RATE`, default 0.1); tab B or a second API client with another
device id sets the dislike. Prints `PASS`/`FAIL` per case with the measured times and the media position at the change.

- `bidi_daemon.mjs`: small HTTP front end for the BiDi socket (eval, navigate, real mouse click, tabs, console log, screenshot).
- `skip_check.py`: starts the browser with a fresh temporary profile and the daemon, runs the cases, stops both.

```
python3 testserver/browser/skip_check.py                  # polling path P1-P7 and TK
python3 testserver/browser/skip_check.py --websocket      # W1-W4 and TK
python3 testserver/browser/skip_check.py --cases P2,P7
```

The websocket cases need `EnableLegacyAuthorization` true in `testserver/config/system.xml` and a restart of the
test container (the 12.4.0 server refuses the stock web client's socket otherwise); switch it by hand and back
afterwards. The script prints whether the page's socket is open.

Cases: P1 dislike in tab B (A hidden), P2 via API (A visible), P3 another song (no skip), P4 paused (no skip, nothing
starts), P5 album of the playing song in a playlist (skip, later entries removed), P6 same with a heart (no skip),
P7 own-tab click (exactly one skip), TK Playlist Toolkit table click in the same tab (exactly one skip).

Environment (optional): `TEST_BASE_URL`/`TEST_PORT`, `LIBREWOLF`, `BIDI_PORT`, `DAEMON_PORT`, `PLAYBACK_RATE`,
`CHECK_USER`, `POLL_SECONDS` (25), `WS_SECONDS` (6), `QUIET_SECONDS` (30), `TK_SECONDS` (8).

Audio: the browser starts without a sound server (`PULSE_SERVER` and `PIPEWIRE_REMOTE` point nowhere, no ALSA
configuration, cubeb limited to PulseAudio), so it opens no audio stream and playback runs on the media clock; the play
method is also patched to mute and set the volume to 0. After every start `pactl list sink-inputs` must show no stream
of the browser this script started; otherwise playback is paused and the run aborts. The script never mutes a stream
with `pactl`: the sound server remembers a mute per application name, so the user's own LibreWolf or Firefox would
stay muted. The user's ratings and favourites touched by a case are reset after it.
