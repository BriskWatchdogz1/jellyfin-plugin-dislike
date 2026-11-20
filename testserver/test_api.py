#!/usr/bin/env python3
"""End-to-end API tests against the local test server (checks 1 to 14 of docs/plan.md section 7.2).

Run after deploy.sh / setup.py:

    python3 testserver/test_api.py [--only 5,6]

Each run first clears all ratings of alice and bob. The plugin settings are restored at the end, also
when a check fails.
"""
import collections
import os
import random
import subprocess
import sys
import time
import urllib.parse

import jf

RESULTS = []
PLUGIN_GUID = "968212e9-28f7-4d40-bbfa-6333d8e1cfac"
PLUGIN_ID_COMPACT = PLUGIN_GUID.replace("-", "")
WEB = "Jellyfin Web"
CONTAINER = os.environ.get("TEST_CONTAINER", "jellyfin-dislike-test")


def check(name, condition, detail=""):
    RESULTS.append((name, bool(condition), detail))
    print(("PASS  " if condition else "FAIL  ") + name + (f"   [{detail}]" if detail else ""))


def skip(name, why):
    RESULTS.append((name, True, "SKIP " + why))
    print(f"SKIP  {name}   [{why}]")


def audio_items(client, **params):
    query = {"IncludeItemTypes": "Audio", "Recursive": "true", "UserId": client.user_id, "SortBy": "SortName", "Limit": "5000", "Fields": "Path"}
    query.update(params)
    return client.get("/Items", params=query).json()["Items"]


def rate(client, item_id, likes):
    path = f"/UserItems/{item_id}/Rating"
    if likes is None:
        resp = client.delete(path, params={"userId": client.user_id})
    else:
        resp = client.post(path, params={"userId": client.user_id, "likes": "true" if likes else "false"})
    assert resp.status == 200, f"rating {resp.status} {resp.text()[:200]}"


def disliked_ids(client):
    resp = client.get("/Dislike/Items")
    assert resp.status == 200, resp.status
    return {i.lower() for i in (resp.json().get("ItemIds") or resp.json().get("itemIds") or [])}


def norm(ids):
    return {str(i).replace("-", "").lower() for i in ids}


def item_ids(response):
    return [i["Id"].replace("-", "").lower() for i in response.json()["Items"]]


def clear_ratings(*clients):
    for c in clients:
        for i in disliked_ids(c):
            rate(c, i, None)
        assert not disliked_ids(c)


def get_config(admin):
    return admin.get(f"/Plugins/{PLUGIN_GUID}/Configuration").json()


def set_config(admin, config):
    resp = admin.post(f"/Plugins/{PLUGIN_GUID}/Configuration", config)
    assert resp.status in (200, 204), resp.status


class Ctx:
    pass


def setup_context():
    c = Ctx()
    c.alice = jf.login("alice")
    c.bob = jf.login("bob")
    c.admin = jf.login("testadmin")
    c.alice_web = jf.login("alice", client_name=WEB)
    c.bob_web = jf.login("bob", client_name=WEB)
    c.anon = jf.Client()
    tracks = audio_items(c.alice)
    c.coexist = any(p["Name"] == "Playlist Toolkit" and p["Status"] == "Active" for p in c.admin.get("/Plugins").json())
    c.small = [t for t in tracks if "/small/" in t["Path"]]
    c.bulk = [t for t in tracks if "/bulk/" in t["Path"]]
    c.all_ids = norm(t["Id"] for t in tracks)
    albums = collections.defaultdict(list)
    for t in c.small:
        albums[t["AlbumId"]].append(t)
    c.albums = albums
    return c


def pick_dislikes(c):
    """alice: 12 tracks (3 of one small album, 5 more small, 4 bulk), bob: 3 others; one shared."""
    rnd = random.Random(7)
    album_id, album_tracks = sorted(c.albums.items())[0]
    album_tracks = sorted(album_tracks, key=lambda t: t.get("IndexNumber", 0))
    c.album_id = album_id
    c.album_tracks = album_tracks
    a = [t["Id"] for t in album_tracks[:3]]  # first 3 tracks of one album (track 3 is disliked)
    other_small = [t["Id"] for t in c.small if t["AlbumId"] != album_id]
    a += rnd.sample(other_small, 5)
    a += [t["Id"] for t in rnd.sample(c.bulk, 4)]
    rest = [t["Id"] for t in c.bulk if t["Id"] not in a]
    b = rnd.sample(rest, 2) + [a[-1]]  # bob dislikes 2 others and one shared track
    c.da = norm(a)
    c.db = norm(b)
    c.a_list, c.b_list = a, b
    for i in a:
        rate(c.alice, i, False)
    for i in b:
        rate(c.bob, i, False)


# ------------------------------------------------------------------ checks

def check_1(c):
    plugins = c.admin.get("/Plugins").json()
    ours = [p for p in plugins if p["Id"].replace("-", "").lower() == PLUGIN_ID_COMPACT]
    check("1  plugin listed and Active", ours and ours[0]["Status"] == "Active", str(ours[0]["Status"] if ours else "missing"))


def check_2(c):
    for path, headers in (("/web/index.html", {}), ("/web/", {}), ("/web/", {"Accept-Encoding": "gzip, br"}), ("/web/index.html", {"Accept-Encoding": "gzip, br"})):
        r = c.anon.get(path, headers=headers)
        ok = (r.status == 200 and r.text().count("data-dislike") == 1 and r.headers.get("Cache-Control") == "no-cache"
              and "ETag" not in r.headers and int(r.headers.get("Content-Length", -1)) == len(r.body))
        check(f"2  injection {path} {headers.get('Accept-Encoding', '')}", ok, f"status={r.status} tags={r.text().count('data-dislike')} cache={r.headers.get('Cache-Control')}")
    r = c.anon.get("/Dislike/ClientScript")
    cache = r.headers.get("Cache-Control", "")
    check("2  ClientScript is JavaScript with a long cache", r.status == 200 and "javascript" in r.headers.get("Content-Type", "") and "max-age=31536000" in cache, cache)


def check_3(c):
    for path in ("/Dislike/Config", "/Dislike/Items"):
        check(f"3  {path} 401 without login", c.anon.get(path).status == 401)
        check(f"3  {path} 200 for alice", c.alice.get(path).status == 200)
    c.admin.post("/Auth/Keys", params={"app": "dislike-e2e"})
    keys = c.admin.get("/Auth/Keys").json()["Items"]
    key = next(k for k in keys if k["AppName"] == "dislike-e2e")
    try:
        keyed = jf.Client("key", token=key["AccessToken"])
        for path in ("/Dislike/Config", "/Dislike/Items"):
            check(f"3  {path} 403 with an API key", keyed.get(path).status == 403)
    finally:
        c.admin.delete(f"/Auth/Keys/{key['AccessToken']}")


def check_4(c):
    clear_ratings(c.alice, c.bob)
    song = c.small[0]["Id"]
    rate(c.alice, song, False)
    ud = c.alice.get(f"/Items/{song}", params={"UserId": c.alice.user_id}).json().get("UserData", {})
    ud_bob = c.bob.get(f"/Items/{song}", params={"UserId": c.bob.user_id}).json().get("UserData", {})
    check("4  alice sees Likes=false", ud.get("Likes") is False)
    check("4  bob sees no rating", ud_bob.get("Likes") is None)
    check("4  listed for alice only", norm([song]) <= disliked_ids(c.alice) and not disliked_ids(c.bob))
    rate(c.alice, c.small[1]["AlbumId"], False)
    check("4  an album rating is not listed", norm([c.small[1]["AlbumId"]]).isdisjoint(disliked_ids(c.alice)))
    rate(c.alice, c.small[1]["AlbumId"], None)
    rate(c.alice, song, None)
    check("4  removed after DELETE", not disliked_ids(c.alice))
    rate(c.alice, song, True)
    check("4  a like is not a dislike", not disliked_ids(c.alice))
    rate(c.alice, song, None)


COMMON = {"Limit": "300", "Fields": "Chapters,MediaSources,Trickplay", "ExcludeLocationTypes": "Virtual",
          "EnableTotalRecordCount": "false", "CollapseBoxSetItems": "false"}
PLAY_SORT = "Album,ParentIndexNumber,IndexNumber,SortName"


def user_items(client, query):
    """The route the web client uses for item queries."""
    q = dict(query)
    return client.get(f"/Users/{client.user_id}/Items", params=q)


def make_playlist(c):
    for i in c.alice.get("/Items", params={"IncludeItemTypes": "Playlist", "Recursive": "true", "UserId": c.alice.user_id}).json()["Items"]:
        if i["Name"].startswith("T-"):
            c.alice.delete(f"/Items/{i['Id']}")
    others = [t["Id"] for t in c.small if t["Id"].replace("-", "").lower() not in c.da][:7]
    ids = c.a_list[:5] + others
    resp = c.alice.post("/Playlists", {"Name": "T-dislike", "Ids": ids, "UserId": c.alice.user_id, "MediaType": "Audio", "IsPublic": False})
    assert resp.status == 200, resp.text()
    c.playlist_id = resp.json()["Id"]
    c.playlist_ids = norm(ids)


def delete_playlist(c):
    if getattr(c, "playlist_id", None):
        c.alice.delete(f"/Items/{c.playlist_id}")
        c.playlist_id = None


def find_ids(c):
    """Artist, genre and library ids used by the queue and shuffle requests."""
    track = c.album_tracks[2]  # a disliked track of a small artist (8 tracks, 3 or more disliked)
    full = c.alice.get(f"/Items/{track['Id']}", params={"UserId": c.alice.user_id}).json()
    c.artist_id = full["ArtistItems"][0]["Id"]
    c.genre_id = full["GenreItems"][0]["Id"]
    c.genre_name = full["GenreItems"][0]["Name"]
    lib = [f for f in c.admin.get("/Library/VirtualFolders").json() if f["Name"] == "Music"][0]
    c.library_id = lib["ItemId"]


def queue_queries(c):
    """The queries of plan section 3.3: name -> query (without the common part)."""
    return {
        "album play": {"ParentId": c.album_id, "Filters": "IsNotFolder", "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio,Video"},
        "artist play": {"ArtistIds": c.artist_id, "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio", "Filters": "IsNotFolder"},
        "genre play": {"GenreIds": c.genre_id, "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio", "Filters": "IsNotFolder"},
        "library play": {"ParentId": c.library_id, "Filters": "IsNotFolder", "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio,Video"},
        "playlist play": {"ParentId": c.playlist_id},
    }


def shuffle_queries(c):
    out = {}
    for name, q in queue_queries(c).items():
        shuffled = dict(q)
        if name != "playlist play":
            shuffled["SortBy"] = "Random"
        else:
            shuffled["SortBy"] = "Random"
        out[name.replace(" play", " shuffle")] = shuffled
    return out


def check_5(c, label="5"):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    total = len(c.all_ids)
    q = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "5000"}
    for route in ("items", "legacy"):
        ok_all = True
        detail = ""
        for _ in range(5):
            if route == "items":
                ra = c.alice.get("/Items", params={**q, "userId": c.alice.user_id})
                rb = c.bob.get("/Items", params={**q, "userId": c.bob.user_id})
            else:
                ra = user_items(c.alice, q)
                rb = user_items(c.bob, q)
            ia, ib = item_ids(ra), item_ids(rb)
            good = (ra.status == 200 and set(ia).isdisjoint(c.da) and set(ia) == c.all_ids - c.da and len(ia) == len(set(ia))
                    and ra.json()["TotalRecordCount"] == total - len(c.da)
                    and set(ib).isdisjoint(c.db) and (c.da - c.db) <= set(ib) and rb.json()["TotalRecordCount"] == total - len(c.db))
            if not good:
                ok_all = False
                detail = f"alice {len(ia)} (dislikes {len(set(ia) & c.da)}), total {ra.json().get('TotalRecordCount')}; bob {len(ib)}"
        check(f"{label}  R1 random shuffle, route {route}, 5 repetitions", ok_all, detail)


def check_6(c):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    expected = len(c.all_ids) - len(c.da)
    pages, ok, bad = 0, True, ""
    start = 0
    while True:
        r = user_items(c.alice, {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "50", "StartIndex": str(start)})
        ids = item_ids(r)
        total = r.json()["TotalRecordCount"]
        pages += 1
        last = start + 50 >= expected
        if not set(ids).isdisjoint(c.da) or total != expected or (not last and len(ids) != 50) or (last and len(ids) != expected - start):
            ok, bad = False, f"start={start} got={len(ids)} total={total}"
            break
        start += 50
        if last:
            break
    check("6  R1 paging: full pages, no disliked id, exact total", ok, bad or f"{pages} pages")


def check_7(c):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    make_playlist(c)
    try:
        disliked = c.album_tracks[2]
        did = disliked["Id"]
        r = user_items(c.alice, {"ParentId": c.album_id, "SortBy": "ParentIndexNumber,IndexNumber,SortName"})
        row = next((i for i in r.json()["Items"] if i["Id"] == did), None)
        check("7  album children keep the disliked track (Likes false)", row is not None and row.get("UserData", {}).get("Likes") is False)
        r = user_items(c.alice, {"SearchTerm": disliked["Name"], "IncludeItemTypes": "Audio", "Recursive": "true"})
        check("7  search finds the disliked track", norm([did]) <= set(item_ids(r)))
        r = c.alice.get(f"/Playlists/{c.playlist_id}/Items", params={"userId": c.alice.user_id})
        check("7  playlist items keep the disliked tracks", c.da & c.playlist_ids <= set(item_ids(r)) and len(c.da & c.playlist_ids) >= 5)
        for label, extra in (("plain", {}), ("random", {"SortBy": "Random"}), ("queue signature", {**COMMON, "Limit": "10"})):
            for client in (c.alice, c.alice_web):
                r = user_items(client, {"Ids": did, **extra})
                check(f"7  Ids=<disliked> {label} as {client.client_name}", norm([did]) <= set(item_ids(r)))
    finally:
        delete_playlist(c)


def check_8(c):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    make_playlist(c)
    find_ids(c)
    try:
        for name, q in queue_queries(c).items():
            web = user_items(c.alice_web, {**q, **COMMON})
            plain = user_items(c.alice, {**q, **COMMON, "Limit": "5000"})
            wids, pids = item_ids(web), item_ids(plain)
            expected = [i for i in pids if i not in c.da][:300]
            check(f"8  R2 {name}: no disliked id, order as without them", web.status == 200 and set(wids).isdisjoint(c.da) and wids == expected and len(wids) > 0,
                  f"web={len(wids)} expected={len(expected)}")
            check(f"8  R2 {name}: other client name keeps them", len(set(pids) & c.da) > 0, f"disliked present={len(set(pids) & c.da)}")
    finally:
        delete_playlist(c)


def check_9(c):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    make_playlist(c)
    find_ids(c)
    try:
        for name, q in shuffle_queries(c).items():
            for client in (c.alice, c.alice_web):
                r = user_items(client, {**q, **COMMON})
                ids = item_ids(r)
                check(f"9  {name} as {client.client_name}: no disliked id", r.status == 200 and len(ids) > 0 and set(ids).isdisjoint(c.da), f"{len(ids)} items")
    finally:
        delete_playlist(c)


def mix(client, path, **params):
    return client.get(path, params={"UserId": client.user_id, "Limit": "200", **params})


def check_10(c):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    make_playlist(c)
    find_ids(c)
    try:
        artist_name = c.alice.get(f"/Items/{c.artist_id}", params={"UserId": c.alice.user_id}).json()["Name"]
        paths = {
            "album": f"/Albums/{c.album_id}/InstantMix",
            "artist": f"/Artists/{c.artist_id}/InstantMix",
            "playlist": f"/Playlists/{c.playlist_id}/InstantMix",
            "genre": f"/MusicGenres/{urllib.parse.quote(c.genre_name)}/InstantMix",
            "library folder": f"/Items/{c.library_id}/InstantMix",
        }
        for name, path in paths.items():
            sizes, clean, counts = [], True, True
            for _ in range(3):
                r = mix(c.alice, path)
                if r.status != 200:
                    clean = False
                    sizes.append(r.status)
                    break
                body = r.json()
                ids = item_ids(r)
                sizes.append(len(ids))
                clean &= set(ids).isdisjoint(c.da)
                counts &= body["TotalRecordCount"] == len(ids)
            check(f"10  Instant Mix {name}: no disliked id, total = count", clean and counts and max(sizes) > 0, f"sizes={sizes}")
        seed = c.album_tracks[2]["Id"]  # disliked by alice
        r = mix(c.alice, f"/Items/{seed}/InstantMix")
        ids = item_ids(r)
        check("10  Instant Mix of a disliked song: seed first, no other disliked id", r.status == 200 and ids and ids[0] == norm([seed]).pop() and set(ids[1:]).isdisjoint(c.da), f"{len(ids)} items")
        r = mix(c.alice, f"/Albums/{c.album_id}/InstantMix", Limit="10")
        check("10  Limit=10 gives 10 items", r.status == 200 and len(item_ids(r)) == 10, str(len(item_ids(r))))
        seen = False
        for _ in range(10):
            ids = set(item_ids(mix(c.bob, f"/Albums/{c.album_id}/InstantMix", Limit="10")))
            if ids & (c.da - c.db):
                seen = True
                break
        check("10  as bob alice's disliked tracks may appear", seen)
    finally:
        delete_playlist(c)


def check_11(c):
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    make_playlist(c)
    find_ids(c)
    original = get_config(c.admin)
    try:
        q = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "5000"}
        set_config(c.admin, {**original, "FilterRandomQueries": False})
        found = set(item_ids(user_items(c.alice, q))) & c.da
        check("11  FilterRandomQueries=false: disliked ids appear in a random query", len(found) == len(c.da), str(len(found)))
        set_config(c.admin, original)

        set_config(c.admin, {**original, "FilterQueueQueries": False})
        r = user_items(c.alice_web, {**queue_queries(c)["album play"], **COMMON})
        check("11  FilterQueueQueries=false: R2 query returns disliked ids", len(set(item_ids(r)) & c.da) >= 3)
        set_config(c.admin, original)

        set_config(c.admin, {**original, "QueueQueryClients": []})
        r = user_items(c.alice, {**queue_queries(c)["album play"], **COMMON})
        check("11  QueueQueryClients=[]: R2 applies to every client", set(item_ids(r)).isdisjoint(c.da) and len(item_ids(r)) > 0)
        set_config(c.admin, original)

        set_config(c.admin, {**original, "FilterInstantMix": False})
        appeared = False
        for _ in range(15):
            if set(item_ids(mix(c.alice, f"/Albums/{c.album_id}/InstantMix"))) & c.da:
                appeared = True
                break
        check("11  FilterInstantMix=false: disliked ids may appear", appeared)
        set_config(c.admin, original)
        check("11  settings restored", get_config(c.admin) == original)
    finally:
        set_config(c.admin, original)
        delete_playlist(c)


def check_12(c):
    clear_ratings(c.alice, c.bob)
    original = get_config(c.admin)
    c.admin.post("/Auth/Keys", params={"app": "dislike-e2e2"})
    key = next(k for k in c.admin.get("/Auth/Keys").json()["Items"] if k["AppName"] == "dislike-e2e2")
    keyed = jf.Client("key", token=key["AccessToken"])
    q = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "5000"}
    try:
        results = {}
        for name, client, params in (("api key", keyed, q), ("user without dislikes", c.bob, {**q, "userId": c.bob.user_id})):
            sets = []
            for on in (True, False):
                set_config(c.admin, {**original, "FilterRandomQueries": on})
                r = client.get("/Items", params=params)
                sets.append((r.status, set(item_ids(r)) if r.status == 200 else None))
            results[name] = sets
            check(f"12  {name}: identical id sets with the rule on and off", sets[0][0] == 200 and sets[0] == sets[1] and len(sets[0][1]) == len(c.all_ids), f"status={sets[0][0]},{sets[1][0]}")
    finally:
        c.admin.delete(f"/Auth/Keys/{key['AccessToken']}")
        set_config(c.admin, original)
    log = subprocess.run(["docker", "logs", CONTAINER], capture_output=True, text=True).stdout
    errors = [line for line in (log or "").splitlines() if "Dislike:" in line and ("[ERR]" in line or "[WRN]" in line)]
    check("12  no plugin error in the server log", not errors, errors[0][:160] if errors else "")


def check_13(c):
    clear_ratings(c.alice, c.bob)
    many = [t["Id"] for t in c.bulk[:300]]
    for i in many:
        rate(c.alice, i, False)
    da = norm(many)
    q = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "5000"}
    start = time.time()
    r = user_items(c.alice, q)
    took = time.time() - start
    ids = item_ids(r)
    check("13  300 dislikes: R1 still holds", set(ids).isdisjoint(da) and set(ids) == c.all_ids - da and r.json()["TotalRecordCount"] == len(c.all_ids) - 300)
    check("13  300 dislikes: request under 5 seconds", took < 5, f"{took:.2f}s")


def check_14(c):
    if not c.coexist:
        skip("14  coexistence", "second plugin not installed (PLAYLIST_TOOLKIT_BUILD)")
        return
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    make_playlist(c)
    try:
        for path in ("/web/index.html", "/web/"):
            r = c.anon.get(path, headers={"Accept-Encoding": "gzip, br"})
            text = r.text()
            check(f"14  {path}: both tags once, Content-Length matches", text.count("data-dislike") == 1 and text.count("data-playlisttoolkit") == 1
                  and int(r.headers.get("Content-Length", -1)) == len(r.body))
        import re
        urls = re.findall(r'src="(\.\./[A-Za-z]+/ClientScript[^"]*)"', c.anon.get("/web/index.html").text())
        check("14  both ClientScript URLs found", len(urls) == 2, str(urls))
        for u in urls:
            check(f"14  {u.split('?')[0]} answers 200", c.anon.get("/" + u[3:]).status == 200)
        check("14  /PlaylistToolkit/Config answers 200 for alice", c.alice.get("/PlaylistToolkit/Config").status == 200)
        r = c.alice.get(f"/PlaylistToolkit/Playlists/{c.playlist_id}/SmartShuffle")
        if r.status in (404, 405):
            r = c.alice.post(f"/PlaylistToolkit/Playlists/{c.playlist_id}/SmartShuffle", {})
        body = r.json() if r.status == 200 else {}
        n = len(body.get("ItemIds") or body.get("itemIds") or body.get("Ids") or []) if isinstance(body, dict) else 0
        total, undisliked = len(c.playlist_ids), len(c.playlist_ids - c.da)
        check("14  smart shuffle answers 200 with as many ids as the playlist (or as many as are not disliked)", r.status == 200 and n in (total, undisliked),
              f"ids={n} playlist={total} not-disliked={undisliked} (reports {'skips disliked' if n == undisliked else 'ignores dislikes'})")
    finally:
        delete_playlist(c)


CHECKS = {1: check_1, 2: check_2, 3: check_3, 4: check_4, 5: check_5, 6: check_6, 7: check_7, 8: check_8, 9: check_9,
          10: check_10, 11: check_11, 12: check_12, 13: check_13, 14: check_14}


def main():
    only = None
    if "--only" in sys.argv:
        only = {int(x) for x in sys.argv[sys.argv.index("--only") + 1].split(",")}
    c = setup_context()
    original = get_config(c.admin)
    try:
        for number, fn in CHECKS.items():
            if only is None or number in only:
                fn(c)
    finally:
        set_config(c.admin, original)
        clear_ratings(c.alice, c.bob)
    failed = [r for r in RESULTS if not r[1]]
    print(f"\n{len(RESULTS) - len(failed)} of {len(RESULTS)} checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
