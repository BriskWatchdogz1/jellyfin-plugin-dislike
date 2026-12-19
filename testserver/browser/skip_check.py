#!/usr/bin/env python3
"""Browser check: does the Dislike plugin skip the playing song when it is disliked elsewhere?

Drives a headless LibreWolf/Firefox over WebDriver BiDi (bidi_daemon.mjs) against the local test server:
tab A plays music, tab B or a second API client (other device id) sets the dislike. Prints PASS/FAIL lines
with measured times. Only localhost targets are accepted (same rule as jf.py).

  python3 skip_check.py                       polling path: P1 P2 P3 P4 P5 P6 P7
  python3 skip_check.py --websocket           websocket path: W1 W2 W3 W4 (switch the server by hand first)
  python3 skip_check.py --cases P2,P7         only these cases

Environment (all optional): TEST_BASE_URL / TEST_PORT (as jf.py), LIBREWOLF (binary), BIDI_PORT (19222),
DAEMON_PORT (19300), PLAYBACK_RATE (0.1), CHECK_USER (alice), POLL_SECONDS (25: how long a skip may take
on the polling path; the plugin reads the list every 20 s), WS_SECONDS (6; the plugin waits 1.5 s before it skips), QUIET_SECONDS (30), TK_SECONDS (8).
Case TK (also in the default list of --websocket): queue started with Playlist Toolkit's Play button, dislike clicked in
its table in the same tab; exactly one skip is expected.
Audio: the browser is started without a sound server (PULSE_SERVER and PIPEWIRE_REMOTE point nowhere, ALSA has no
configuration, cubeb is limited to PulseAudio), so it opens no audio stream; playback runs on the media clock. The
play method is also patched to mute and set the volume to 0. After each start `pactl list sink-inputs` must show no
stream of this browser; if one appears, playback is paused and the run aborts. The script never mutes a stream with
pactl: the sound server remembers a mute per application name, and the user's own browser of the same name would stay
muted. Existing tabs of other browsers are never used: the script starts its own browser with a fresh profile and
stops it at the end.
"""
import argparse
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import jf  # noqa: E402  (refuses non-localhost targets)

BASE = jf.BASE
USER = os.environ.get("CHECK_USER", "alice")
RATE = float(os.environ.get("PLAYBACK_RATE", "0.1"))
BIDI_PORT = int(os.environ.get("BIDI_PORT", "19222"))
DAEMON = "http://127.0.0.1:" + os.environ.get("DAEMON_PORT", "19300")
POLL_SECONDS = float(os.environ.get("POLL_SECONDS", "25"))
WS_SECONDS = float(os.environ.get("WS_SECONDS", "6"))
TK_SECONDS = float(os.environ.get("TK_SECONDS", "8"))
QUIET_SECONDS = float(os.environ.get("QUIET_SECONDS", "30"))
LOG_DIR = HERE.parent / "config" / "log"
PREFIX = "dl-skip-check"


class AbortRun(Exception):
    pass


# ---------------------------------------------------------------- browser access
def post(path, body=""):
    req = urllib.request.Request(DAEMON + path, data=body.encode(), method="POST")
    try:
        return json.loads(urllib.request.urlopen(req, timeout=90).read())
    except urllib.error.HTTPError as e:
        raise RuntimeError("daemon %s: %s" % (path, e.read().decode()[:200]))


def ev(js):
    r = post("/eval", js)
    if isinstance(r, dict) and "error" in r:
        raise RuntimeError(r["error"])
    return r


def use(tab):
    post("/use", tab)


def center_of(js):
    return ev("(()=>{const e=(%s);if(!e)return null;if(!e.closest('.nowPlayingBar'))e.scrollIntoView({block:'center'});"
              "const b=e.getBoundingClientRect();return {x:b.x+b.width/2,y:b.y+b.height/2}})()" % js)


def click(js):
    """Real mouse click on the element the JS expression returns; returns the time of the click."""
    for _ in range(20):
        if center_of(js):
            break
        time.sleep(0.5)
    else:
        raise RuntimeError("element not found: " + js[:80])
    time.sleep(1.2)  # the player bar slides in
    c = center_of(js)
    t = time.time()
    post("/click", json.dumps(c))
    return t


PATCH = """(()=>{const R=%s,P=HTMLMediaElement.prototype;if(P.__dlPatched)return 'again';P.__dlPatched=1;
const fix=function(){if(this.muted!==true)this.muted=true;if(this.volume!==0)this.volume=0;
if(Math.abs(this.playbackRate-R)>1e-6)this.playbackRate=R;if(Math.abs(this.defaultPlaybackRate-R)>1e-6)this.defaultPlaybackRate=R};
const op=P.play;P.play=function(){fix.call(this);return op.apply(this,arguments)};
['loadstart','loadedmetadata','play','playing','ratechange','volumechange'].forEach(n=>
document.addEventListener(n,e=>{if(e.target instanceof HTMLMediaElement)fix.call(e.target)},true));return 'ok'})()""" % RATE

STATE = """(()=>{const a=document.querySelector('audio');if(!a)return null;
const m=/Audio\\/([0-9a-f]{32})/i.exec(a.currentSrc||a.src||'');
return {id:m&&m[1],t:a.currentTime,d:isFinite(a.duration)?a.duration:0,p:a.paused,rate:a.playbackRate,muted:a.muted,vol:a.volume,vis:document.visibilityState}})()"""


def state():
    try:
        return ev(STATE)
    except Exception:
        return None


def open_tab(tab, hash_=""):
    """Full page load (resets the player), then the playback patch before anything can play."""
    use(tab)
    # A new device id per page load: two pages of one device share a server session, and the closing socket of the
    # old page would take the new page's socket out of it (no UserDataChanged messages then).
    global LOADS
    LOADS += 1
    script = "localStorage.setItem('_deviceId2','%s-browser-%d-%d')" % (PREFIX, os.getpid(), LOADS)
    try:
        ev(script)
    except RuntimeError:  # a blank new tab has no storage of this origin yet
        post("/nav", BASE + "/web/index.html")
        ev(script)
    post("/nav", "about:blank")  # a navigation that only changes the hash would keep the old page and its player
    post("/nav", BASE + "/web/index.html" + hash_)
    post("/size", json.dumps({"w": 1280, "h": 1000}))
    time.sleep(3)
    ev(PATCH)
    if WEBSOCKET:
        # This harness logs in through stored credentials, so the stock client does not open its socket by itself
        # (it does after a form login); open it the way the client does after sign-in.
        ev("ApiClient.ensureWebSocket();window.__dlMsgs=[];Events.on(ApiClient,'message',(e,m)=>{if(m&&!/KeepAlive/.test(m.MessageType))"
           "window.__dlMsgs.push(Math.round(performance.now()/100)/10+' '+m.MessageType)});1")
        for _ in range(20):
            if ev("ApiClient.isWebSocketOpen()"):
                break
            time.sleep(0.25)


def goto(tab, hash_):
    use(tab)
    ev("location.hash=%s" % json.dumps(hash_))
    time.sleep(2.5)


# ---------------------------------------------------------------- audio safety
def sink_inputs():
    out = subprocess.run(["pactl", "list", "sink-inputs"], capture_output=True, text=True).stdout
    return [b for b in re.split(r"\n(?=Sink Input #)", out) if b.startswith("Sink Input")]


def own_pids():
    """PIDs of the browser this script started (None if it did not start one)."""
    if not PROCS:
        return None
    parents = {}
    for d in os.listdir("/proc"):
        if d.isdigit():
            try:
                parents[int(d)] = int(open("/proc/%s/stat" % d).read().rsplit(")", 1)[1].split()[1])
            except Exception:
                pass
    pids = {PROCS[0].pid}
    grew = True
    while grew:
        grew = False
        for pid, ppid in parents.items():
            if ppid in pids and pid not in pids:
                pids.add(pid)
                grew = True
    return pids


def audio_check(label):
    """The browser this script started must have no audio stream at all; returns a short result text. Otherwise
    playback is paused in every tab and AbortRun is raised. Never mutes with pactl (see the module text)."""
    mine = own_pids()
    if mine is None:
        raise AbortRun("%s: --no-launch: the browser's audio cannot be checked, start it with this script" % label)
    streams = []
    for b in sink_inputs():
        m = re.search(r'application\.process\.id = "(\d+)"', b)
        if m and int(m.group(1)) in mine:  # streams of other programs are never touched
            streams.append(re.match(r"Sink Input #(\d+)", b).group(1))
    if streams:
        for tab in ALL_TABS:
            try:
                use(tab)
                ev("document.querySelectorAll('audio').forEach(a=>a.pause())")
            except Exception:
                pass
        raise AbortRun("%s: the test browser opened audio stream(s) %s; playback paused" % (label, streams))
    return "no audio stream of the test browser"


# ---------------------------------------------------------------- server side helpers
def client(device):
    return jf.login(USER, device_id=device, client_name="Other device")


class Env:
    def __init__(self):
        self.me = jf.login(USER, device_id="%s-main" % PREFIX)
        self.other = client("%s-other-device" % PREFIX)
        self.touched = set()
        self.playlist = None

    def find_album(self, name):
        for al in self.me.get("/Items", params={"Recursive": "true", "IncludeItemTypes": "MusicAlbum", "SearchTerm": name}).json()["Items"]:
            if al["Name"] == name:
                return al["Id"]
        raise SystemExit("album not found in the test library: " + name)

    def tracks(self, album_id):
        items = self.me.get("/Items", params={"ParentId": album_id, "SortBy": "IndexNumber", "Fields": "RunTimeTicks"}).json()["Items"]
        return [(i["Id"], i["Name"], i["RunTimeTicks"] / 1e7) for i in items]

    def album_of(self, song_id):
        return self.me.get("/Items/" + song_id, params={"userId": self.me.user_id}).json()["AlbumId"]

    def dislike(self, item_id, via=None):
        self.touched.add(item_id)
        c = via or self.other
        r = c.post("/UserItems/%s/Rating" % item_id, params={"userId": c.user_id, "likes": "false"})
        if r.status >= 300:
            raise RuntimeError("rating failed: %s" % r.status)
        return time.time()

    def heart(self, item_id):
        self.touched.add(item_id)
        self.me.post("/UserFavoriteItems/" + item_id, params={"userId": self.me.user_id})

    def reset(self):
        state_ = self.me.get("/Dislike/Items").json()
        for key in ("ItemIds", "AlbumIds", "ArtistIds", "ProtectedIds"):
            self.touched.update(state_.get(key) or [])
        for i in self.touched:
            self.me.delete("/UserItems/%s/Rating" % i, params={"userId": self.me.user_id})
            self.me.delete("/UserFavoriteItems/" + i, params={"userId": self.me.user_id})
        self.touched.clear()
        if self.playlist:
            self.me.delete("/Items/" + self.playlist)
            self.playlist = None

    def make_playlist(self, ids):
        r = self.me.post("/Playlists", {"Name": "%s-tmp" % PREFIX, "Ids": ids, "UserId": self.me.user_id, "MediaType": "Audio"})
        self.playlist = r.json()["Id"]
        return self.playlist


def log_position():
    files = sorted(LOG_DIR.glob("log_*.log"))
    return (files[-1], files[-1].stat().st_size) if files else (None, 0)


def log_since(pos, names):
    f, off = pos
    if not f:
        return []
    with open(f, "rb") as fh:
        fh.seek(off)
        text = fh.read().decode("utf-8", "replace")
    out = []
    for line in text.splitlines():
        if "playback of" in line and any(n in line for n in names):
            out.append(re.sub(r"^\[([\d\- :.]+)[^\]]*\] \[\w+\] \[\d+\] ", r"\1 ", line)[:170])
    return out


def console_lines():
    out = []
    for e in post("/logs"):
        t = e["x"]
        if "Dislike]" in t or "PlaylistToolkit]" in t or e["l"] in ("error", "warn") and "cloudflare" not in t:
            out.append("%s %s %s" % (time.strftime("%H:%M:%S", time.localtime(e["t"])), e["l"], t[:160].replace("\n", " ")))
    return out


# ---------------------------------------------------------------- playback helpers
def wait_playing(min_t=0.3, timeout=40, want_id=None):
    t0 = time.time()
    while time.time() - t0 < timeout:
        s = state()
        if s and s["id"] and not s["p"] and s["t"] >= min_t and (want_id is None or s["id"] == want_id):
            return s
        time.sleep(0.25)
    raise AbortRun("playback did not start: %s" % (state(),))


def play_from_details(tab, item_id):
    open_tab(tab, "#/details?id=" + item_id)
    click('[...document.querySelectorAll("button.btnPlay")].find(e=>e.offsetParent)')
    s = wait_playing()
    return s, audio_check("after playback start")


def watch(tab, old_id, seconds, t0):
    """Polls tab until the playing song changes. Returns (seconds to change or None, new state, last state of the old song)."""
    use(tab)
    last = None
    while time.time() - t0 < seconds:
        s = state()
        if s and s["id"] == old_id and s["d"]:
            last = s
        elif s and s["id"] and s["id"] != old_id:
            return round(time.time() - t0, 1), s, last
        time.sleep(0.2)
    return None, state(), last


def stop_all():
    for tab in ALL_TABS:
        try:
            use(tab)
            ev("document.querySelectorAll('audio').forEach(a=>a.pause())")
        except Exception:
            pass


def is_skip(last):
    return bool(last and last["d"] and last["t"] < last["d"] - 1.0)


def dislike_button_js(song_id):
    return ('[...document.querySelectorAll(".dislikeButton")].find(b=>b.offsetParent&&'
            'b.getAttribute("data-dislike-id").replace(/-/g,"").toLowerCase()=="%s")' % song_id)


NAME = {}


def nm(i):
    return NAME.get(i, i[:6] if i else None)


def info(s):
    return "%s t=%.1f/%.1fs rate=%.2f" % (nm(s["id"]), s["t"], s["d"] or 0, s["rate"]) if s else "none"


# ---------------------------------------------------------------- cases
RESULTS = []


def verdict(case, ok, text):
    print("%s %s: %s" % ("PASS" if ok else "FAIL", case, text), flush=True)
    RESULTS.append((case, ok, text))


def case_remote(env, label, tabs_b, how, limit):
    """A plays an album, the dislike of the playing song is set in tab B (how='tab') or via API (how='api'); A must skip."""
    album = env.find_album("Crimson Tide Trio Album 1")
    tr = env.tracks(album)
    NAME.update({i: n for i, n, _ in tr})
    s, a = play_from_details(TAB_A, album)
    cur = s["id"]
    if how == "tab":
        open_tab(TAB_B)
        goto(TAB_B, "#/details?id=" + album)
        post("/activate", TAB_B)
        time.sleep(1)
        use(TAB_A)
        vis = ev("document.visibilityState")
        use(TAB_B)
        click(dislike_button_js(cur))
        t0 = time.time()
        extra = "A visibility=%s; " % vis
    else:
        if tabs_b == "front":
            post("/activate", TAB_A)
        t0 = env.dislike(cur)
        extra = ""
    pos = log_position()
    r, new, last = watch(TAB_A, cur, limit, t0)
    ok = r is not None and is_skip(last)
    verdict(label, ok, "%s%s disliked %s -> %s, change after %s s at media %s; audio: %s" % (
        extra, "via " + how, nm(cur), nm(new["id"]) if new else None, r, ("%.1f/%.1fs" % (last["t"], last["d"])) if last else "?", a))
    time.sleep(1.5)
    for l in log_since(pos, [nm(cur)]):
        print("    server:", l)
    if WEBSOCKET:
        use(TAB_A)
        print("    socket messages seen by tab A:", ev("JSON.stringify(window.__dlMsgs||[])"), "open:", ev("ApiClient.isWebSocketOpen()"))


def case_other_song(env, label, limit):
    album = env.find_album("Crimson Tide Trio Album 1")
    tr = env.tracks(album)
    NAME.update({i: n for i, n, _ in tr})
    s, a = play_from_details(TAB_A, album)
    cur = s["id"]
    other = tr[2][0]
    env.dislike(other)
    t0 = time.time()
    r, new, last = watch(TAB_A, cur, limit, t0)
    s2 = state()
    ok = r is None and s2 and not s2["p"]
    verdict(label, ok, "disliked %s (not playing) via API; %s still %s after %.0f s, t=%.1f/%.1fs; audio: %s" % (
        nm(other), nm(cur), "playing" if ok else "CHANGED to " + str(nm(new["id"]) if new else None), limit, s2["t"] if s2 else -1, s2["d"] if s2 else -1, a))


def case_paused(env, label, limit):
    album = env.find_album("Crimson Tide Trio Album 1")
    tr = env.tracks(album)
    NAME.update({i: n for i, n, _ in tr})
    s, a = play_from_details(TAB_A, album)
    cur = s["id"]
    use(TAB_A)
    ev("document.querySelectorAll('audio').forEach(a=>a.pause())")
    time.sleep(1)
    p0 = state()
    t0 = env.dislike(cur)
    r, new, last = watch(TAB_A, cur, limit, t0)
    s2 = state()
    ok = r is None and s2 and s2["p"] and abs(s2["t"] - p0["t"]) < 0.3
    verdict(label, ok, "paused at %.1fs, %s disliked via API; after %.0f s: %s paused=%s; audio: %s" % (
        p0["t"], nm(cur), limit, info(s2), s2["p"] if s2 else None, a))


def case_own_click(env, label, limit):
    album = env.find_album("Crimson Tide Trio Album 1")
    tr = env.tracks(album)
    NAME.update({i: n for i, n, _ in tr})
    s, a = play_from_details(TAB_A, album)
    cur = s["id"]
    env.touched.add(cur)
    pos = log_position()
    post("/activate", TAB_A)  # the player bar only slides in while the tab is shown
    time.sleep(1)
    t0 = click('[...document.querySelectorAll(".nowPlayingBar .dislikeButton, .nowPlayingBar [data-dislike-id]")].find(b=>b.offsetParent)')
    r, new, last = watch(TAB_A, cur, 8, t0)
    seen = [new["id"]] if new else []
    second = None
    t1 = time.time()
    while time.time() - t1 < limit and new:
        s2 = state()
        if s2 and s2["id"] not in (None, new["id"]):
            second = (round(time.time() - t0, 1), s2["id"])
            break
        time.sleep(0.25)
    sN = state()
    ok = r is not None and is_skip(last) and second is None and new["id"] == tr[1][0] and sN["id"] == new["id"] and not sN["p"]
    verdict(label, ok, "own-tab click on %s; change after %s s at media %s -> %s; second change in the next %.0f s: %s; now %s; audio: %s" % (
        nm(cur), r, ("%.1f/%.1fs" % (last["t"], last["d"])) if last else "?", nm(new["id"]) if new else None, limit,
        second, info(sN), a))
    time.sleep(1)
    for l in log_since(pos, [nm(cur)]):
        print("    server:", l)


def case_toolkit(env, label, limit):
    """Queue started with Playlist Toolkit's own Play button; the dislike is clicked in the Toolkit table of the same tab."""
    album = env.find_album("Crimson Tide Trio Album 1")
    tr = env.tracks(album)
    NAME.update({i: n for i, n, _ in tr})
    pl = env.make_playlist([t[0] for t in tr])
    open_tab(TAB_A, "#/details?id=" + pl)
    click('document.querySelector(".itemDetailPage:not(.hide) .mainDetailButtons .btnPlay, .itemDetailPage .mainDetailButtons .btnPlay")')
    s = wait_playing()
    a = audio_check("after playback start")
    cur = s["id"]
    env.touched.add(cur)
    pos = log_position()
    post("/activate", TAB_A)
    time.sleep(1)
    t0 = click('[...document.querySelectorAll(".pt-row[data-i=\'0\'] [data-pt-dislike]")].find(b=>b.offsetParent)')
    r, new, last = watch(TAB_A, cur, 10, t0)
    second = None
    while new and time.time() - t0 < limit:
        s2 = state()
        if s2 and s2["id"] not in (None, new["id"]):
            second = (round(time.time() - t0, 1), nm(s2["id"]))
            break
        time.sleep(0.25)
    sN = state()
    ok = (r is not None and is_skip(last) and new["id"] == tr[1][0] and second is None
          and sN and sN["id"] == new["id"] and not sN["p"] and sN["t"] > 0.5)
    verdict(label, ok, "Toolkit table click on %s; change after %s s at media %s -> %s (expected %s); further change within %.0f s: %s; now %s; audio: %s" % (
        nm(cur), r, ("%.1f/%.1fs" % (last["t"], last["d"])) if last else "?", nm(new["id"]) if new else None, nm(tr[1][0]),
        limit, second, info(sN), a))
    time.sleep(1)
    for l in log_since(pos, [nm(cur)]):
        print("    server:", l)


def case_playlist(env, label, hearted, limit):
    amber = env.find_album("Amber Fox Album 1")
    blue = env.find_album("Blue Heron Album 1")
    ta, tb = env.tracks(amber), env.tracks(blue)
    NAME.update({i: n for i, n, _ in ta + tb})
    # Amber Song 14 (6 s) plays first, then another Amber song, then two Blue Heron songs.
    ids = [ta[3][0], ta[2][0], tb[2][0], tb[1][0]]
    pl = env.make_playlist(ids)
    s, a = play_from_details(TAB_A, pl)
    cur = s["id"]
    if hearted:
        env.heart(cur)
    t0 = env.dislike(amber)
    r, new, last = watch(TAB_A, cur, limit, t0)
    if hearted:
        s2 = state()
        ok = r is None and s2 and not s2["p"]
        verdict(label, ok, "playing song %s has a heart, album %s disliked via API; after %.0f s: %s; audio: %s" % (
            nm(cur), "Amber Fox Album 1", limit, info(s2), a))
        return
    ok = r is not None and is_skip(last) and new["id"] == tb[2][0]
    # the second Amber song must be gone from the queue: after the Blue Heron song ends the next one is Blue Heron's second song
    verdict(label, ok, "album of %s disliked via API; change after %s s at media %s -> %s (expected %s, the Amber entry skipped over); audio: %s" % (
        nm(cur), r, ("%.1f/%.1fs" % (last["t"], last["d"])) if last else "?", nm(new["id"]) if new else None, nm(tb[2][0]), a))
    if ok:
        use(TAB_A)
        t1 = time.time()
        r2, n2, l2 = watch(TAB_A, tb[2][0], 90, t1)
        ok2 = n2 and n2["id"] == tb[1][0]
        verdict(label + "-queue", ok2, "after the Blue Heron song the next is %s (expected %s)" % (nm(n2["id"]) if n2 else None, nm(tb[1][0])))


def run_case(env, key, fn):
    print("--- %s" % key, flush=True)
    post("/logs")
    try:
        fn()
    except AbortRun:
        raise
    except Exception as e:  # a harness problem is a failure of the case, not of the plugin
        verdict(key, False, "harness error: %s" % e)
    finally:
        stop_all()
        for l in console_lines():
            print("    console:", l)
        env.reset()


def ws_connected():
    use(TAB_A)
    try:
        return ev("typeof ApiClient!=='undefined'&&typeof ApiClient.isWebSocketOpen==='function'?ApiClient.isWebSocketOpen():null")
    except Exception:
        return None


# ---------------------------------------------------------------- launcher
PROCS = []
ALL_TABS = []
TAB_A = TAB_B = None
WEBSOCKET = False
LOADS = 0


def launch(profile):
    exe = os.environ.get("LIBREWOLF") or shutil.which("librewolf") or shutil.which("firefox")
    if not exe:
        raise SystemExit("no librewolf/firefox binary found (set LIBREWOLF)")
    env = {k: v for k, v in os.environ.items() if k != "CLAUDE_CODE_CHILD_SESSION"}
    # No sound server for this browser (see the module text): it cannot be heard and changes no saved volume.
    nowhere = os.path.join(profile, "no-sound-server")
    env.update({"PULSE_SERVER": "unix:" + nowhere, "PIPEWIRE_REMOTE": nowhere, "ALSA_CONFIG_PATH": os.devnull,
                "JACK_NO_START_SERVER": "1"})
    with open(os.path.join(profile, "user.js"), "a") as prefs:
        prefs.write('user_pref("media.cubeb.backend", "pulse");\n')
    logf = open(os.path.join(profile, "browser.log"), "w")
    PROCS.append(subprocess.Popen([exe, "--headless", "--no-remote", "--profile", profile, "--remote-debugging-port", str(BIDI_PORT)],
                                  stdout=logf, stderr=subprocess.STDOUT, env=env, start_new_session=True))
    for _ in range(60):
        if "WebDriver BiDi listening" in open(logf.name).read():
            break
        time.sleep(0.5)
    else:
        raise SystemExit("the browser did not start; see " + logf.name)
    dlog = open(os.path.join(profile, "daemon.log"), "w")
    PROCS.append(subprocess.Popen(["node", str(HERE / "bidi_daemon.mjs"), "ws://127.0.0.1:%d/session" % BIDI_PORT, DAEMON.rsplit(":", 1)[1]],
                                  stdout=dlog, stderr=subprocess.STDOUT, start_new_session=True))
    for _ in range(40):
        try:
            post("/ctx")
            return
        except Exception:
            time.sleep(0.5)
    raise SystemExit("the daemon did not start; see " + dlog.name)


def login_storage(env):
    server = json.loads(urllib.request.urlopen(BASE + "/System/Info/Public").read())
    creds = {"Servers": [{"ManualAddress": BASE, "manualAddressOnly": True, "Id": server["Id"], "Name": "test",
                          "UserId": env.me.user_id, "AccessToken": env.me.token, "DateLastAccessed": 1795000000000}]}
    ev("localStorage.setItem('jellyfin_credentials',%s);localStorage.setItem('enableAutoLogin','true');"
       "localStorage.setItem('_deviceId2','%s-browser');'ok'" % (json.dumps(json.dumps(creds)), PREFIX))


def main():
    global TAB_A, TAB_B, WEBSOCKET
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--websocket", action="store_true", help="websocket path: W1-W4 with short limits (server switched by hand)")
    ap.add_argument("--cases", help="comma separated subset, e.g. P2,P7 or W1,W3")
    ap.add_argument("--no-launch", action="store_true", help="use a daemon that is already running")
    args = ap.parse_args()
    WEBSOCKET = args.websocket
    env = Env()
    env.reset()
    profile = tempfile.mkdtemp(prefix="dl-skip-profile-")
    try:
        if not args.no_launch:
            launch(profile)
        TAB_A = post("/ctx")
        TAB_B = post("/newtab")
        ALL_TABS[:] = [TAB_A, TAB_B]
        use(TAB_A)
        post("/nav", BASE + "/web/index.html")
        login_storage(env)
        open_tab(TAB_A)
        open_tab(TAB_B)
        print("rate setting %.2f; user %s; server %s" % (RATE, USER, BASE))
        if args.websocket:
            time.sleep(3)
            print("websocket open in tab A:", ws_connected())
            if not ws_connected():
                raise AbortRun("the page's websocket is not open (is EnableLegacyAuthorization true and the server restarted?)")
            cases = {
                "W1": lambda: case_remote(env, "W1", "front", "api", WS_SECONDS),
                "W2": lambda: case_remote(env, "W2", None, "tab", WS_SECONDS),
                "W3": lambda: case_own_click(env, "W3", QUIET_SECONDS),
                "W4": lambda: case_other_song(env, "W4", QUIET_SECONDS),
                "TK": lambda: case_toolkit(env, "TK", TK_SECONDS),
            }
        else:
            cases = {
                "P1": lambda: case_remote(env, "P1", None, "tab", POLL_SECONDS),
                "P2": lambda: case_remote(env, "P2", "front", "api", POLL_SECONDS),
                "P3": lambda: case_other_song(env, "P3", QUIET_SECONDS),
                "P4": lambda: case_paused(env, "P4", QUIET_SECONDS),
                "P5": lambda: case_playlist(env, "P5", False, POLL_SECONDS),
                "P6": lambda: case_playlist(env, "P6", True, QUIET_SECONDS),
                "P7": lambda: case_own_click(env, "P7", QUIET_SECONDS),
                "TK": lambda: case_toolkit(env, "TK", TK_SECONDS),
            }
        wanted = args.cases.split(",") if args.cases else list(cases)
        for key in wanted:
            run_case(env, key, cases[key])
    except AbortRun as e:
        verdict("ABORT", False, str(e))
    finally:
        try:
            stop_all()
            env.reset()
        except Exception:
            pass
        for p in PROCS:
            p.terminate()
        shutil.rmtree(profile, ignore_errors=True) if not os.environ.get("KEEP_PROFILE") else None
    bad = [c for c, ok, _ in RESULTS if not ok]
    print("\n%d checks, %d failed%s" % (len(RESULTS), len(bad), (": " + ", ".join(bad)) if bad else ""))
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
