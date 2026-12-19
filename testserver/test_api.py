#!/usr/bin/env python3
"""End-to-end API tests against the local test server (checks 1 to 15 of docs/plan.md section 7.2,
16 to 22 of docs/architecture.md: albums and artists; 23: no upper bound).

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


def lst(data, name):
    """A list property of a JSON object, in either casing."""
    return data.get(name) if name in data else data.get(name[0].lower() + name[1:]) or []


def listing(client, include_excluded=False):
    """The /Dislike/Items lists of a user, ids normalised."""
    resp = client.get("/Dislike/Items", params={"includeExcluded": "true"} if include_excluded else None)
    assert resp.status == 200, resp.status
    data = resp.json()
    out = {key: norm(lst(data, key)) for key in ("ItemIds", "AlbumIds", "ArtistIds", "ProtectedIds")}
    out["Twins"] = {norm([t.get("Id") or t.get("id")]).pop(): norm([t.get("RatedId") or t.get("ratedId")]).pop() for t in lst(data, "ArtistTwins")}
    has = "ExcludedIds" in data or "excludedIds" in data
    out["ExcludedIds"] = norm(lst(data, "ExcludedIds")) if has and (data.get("ExcludedIds") is not None or data.get("excludedIds") is not None) else None
    return out


def excluded_ids(client):
    return listing(client, True)["ExcludedIds"]


def favourite(client, item_id, on):
    if on:
        r = client.post(f"/UserFavoriteItems/{item_id}", params={"userId": client.user_id})
    else:
        r = client.delete(f"/UserFavoriteItems/{item_id}", params={"userId": client.user_id})
    assert r.status == 200, f"favourite {r.status} {r.text()[:200]}"


def clear_ratings(*clients):
    """Removes every dislike (songs, albums, artists) and every favourite the checks may have set."""
    for c in clients:
        found = listing(c)
        for i in found["ItemIds"] | found["AlbumIds"] | found["ArtistIds"]:
            rate(c, i, None)
        favs = c.get("/Items", params={"IncludeItemTypes": "Audio,MusicAlbum", "Recursive": "true", "Filters": "IsFavorite", "UserId": c.user_id, "Limit": "5000"}).json()["Items"]
        favs += c.get("/Artists", params={"Filters": "IsFavorite", "UserId": c.user_id, "Limit": "5000"}).json()["Items"]
        for i in favs:
            favourite(c, i["Id"], False)
        found = listing(c)
        assert not (found["ItemIds"] | found["AlbumIds"] | found["ArtistIds"]), found


clear_marks = clear_ratings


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
    collab = {t["Name"]: t for t in tracks if "/collab" in t["Path"]}
    keys = ["L1", "L2", "L3", "L4", "W1", "W2", "M1", "M2", "M3", "T1", "T2", "T3", "T4"]
    c.collab = {k: collab[f"Collab Song {n:02d}"] for n, k in enumerate(keys, start=1)} if len(collab) == 13 else {}
    if c.collab:
        c.cid = {k: norm([t["Id"]]).pop() for k, t in c.collab.items()}
        c.guest_wolf = c.collab["W1"]["AlbumArtists"][0]["Id"]
        c.lead_lynx = c.collab["L1"]["AlbumArtists"][0]["Id"]
        c.solo_sparrow = c.collab["M3"]["ArtistItems"][0]["Id"]
        c.wolf_solo = c.collab["W1"]["AlbumId"]
        c.mixed_bag = c.collab["M1"]["AlbumId"]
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
    check("4  an album rating is not in ItemIds but in AlbumIds", norm([c.small[1]["AlbumId"]]).isdisjoint(disliked_ids(c.alice))
          and norm([c.small[1]["AlbumId"]]) <= listing(c.alice)["AlbumIds"])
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
    """R1 with paging. Since 1.2.0.0 StartIndex counts positions of the unfiltered list and the total of a random query
    can be too high (it never drops below the number of songs that really remain)."""
    clear_ratings(c.alice, c.bob)
    pick_dislikes(c)
    expected = len(c.all_ids) - len(c.da)
    ok, bad = True, ""
    for start in (0, 50, 100):
        r = user_items(c.alice, {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "50", "StartIndex": str(start)})
        ids = item_ids(r)
        total = r.json()["TotalRecordCount"]
        if not set(ids).isdisjoint(c.da) or len(ids) != 50 or not expected <= total <= len(c.all_ids):
            ok, bad = False, f"start={start} got={len(ids)} total={total}"
            break
    tail = len(c.all_ids) - 10
    r = user_items(c.alice, {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "50", "StartIndex": str(tail)})
    ids = item_ids(r)
    if ok and (not set(ids).isdisjoint(c.da) or len(ids) > 10):
        ok, bad = False, f"tail got={len(ids)}"
    check("6  R1 paging: full pages, no disliked id, total between the remaining and all songs", ok, bad)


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


def user_data(client, item_id):
    d = client.get(f"/Items/{item_id}", params={"userId": client.user_id}).json()["UserData"]
    return bool(d.get("IsFavorite")), d.get("Likes") is False


def set_favourite(client, item_id, route):
    if route == "new":
        r = client.post(f"/UserFavoriteItems/{item_id}", params={"userId": client.user_id})
    elif route == "legacy":
        r = client.post(f"/Users/{client.user_id}/FavoriteItems/{item_id}")
    else:
        r = client.post(f"/UserItems/{item_id}/UserData", {"IsFavorite": True}, params={"userId": client.user_id})
    assert r.status == 200, f"favourite {route} {r.status} {r.text()[:200]}"
    return r.json()


def set_dislike(client, item_id, route):
    if route == "new":
        r = client.post(f"/UserItems/{item_id}/Rating", params={"userId": client.user_id, "likes": "false"})
    elif route == "legacy":
        r = client.post(f"/Users/{client.user_id}/Items/{item_id}/Rating", params={"likes": "false"})
    else:
        r = client.post(f"/UserItems/{item_id}/UserData", {"Likes": False}, params={"userId": client.user_id})
    assert r.status == 200, f"dislike {route} {r.status} {r.text()[:200]}"
    return r.json()


def check_15(c):
    """Favourite and dislike exclude each other (D12), on every route a client can use."""
    clear_ratings(c.alice, c.bob)
    a, b, legacy = c.small[0]["Id"], c.small[1]["Id"], c.small[2]["Id"]
    try:
        for route in ("new", "legacy", "userdata"):
            set_favourite(c.alice, a, route)
            check(f"15  {route}: favourite set", user_data(c.alice, a) == (True, False))
            resp = set_dislike(c.alice, a, route)
            check(f"15  {route}: dislike removes the favourite", user_data(c.alice, a) == (False, True) and norm([a]) <= disliked_ids(c.alice))
            check(f"15  {route}: the dislike response already shows no favourite", resp.get("IsFavorite") is False, str(resp.get("IsFavorite")))
            resp = set_favourite(c.alice, a, route)
            check(f"15  {route}: favourite removes the dislike", user_data(c.alice, a) == (True, False) and not (norm([a]) & disliked_ids(c.alice)))
            check(f"15  {route}: the favourite response already shows no dislike", resp.get("Likes") is not False and resp.get("IsFavorite") is True, str(resp.get("Likes")))
            c.alice.delete(f"/UserFavoriteItems/{a}", params={"userId": c.alice.user_id})
            check(f"15  {route}: unmarking the favourite leaves a clean state", user_data(c.alice, a) == (False, False))
        # other user and other song are untouched
        set_dislike(c.bob, b, "new")
        set_favourite(c.alice, b, "new")
        check("15  another user's dislike of the same song stays", user_data(c.bob, b) == (False, True) and user_data(c.alice, b) == (True, False))
        # a thumbs-up rating does not touch the favourite
        c.alice.post(f"/UserItems/{b}/Rating", params={"userId": c.alice.user_id, "likes": "true"})
        check("15  a like keeps the favourite", user_data(c.alice, b)[0] is True)
        # old state with both marks: left alone until the user acts
        c.alice.post(f"/UserItems/{legacy}/UserData", {"IsFavorite": True, "Likes": False}, params={"userId": c.alice.user_id})
        check("15  a song with both marks keeps both (no timestamp to decide)", user_data(c.alice, legacy) == (True, True))
        c.alice.post(f"/UserItems/{legacy}/UserData", {"Played": True}, params={"userId": c.alice.user_id})
        check("15  playing it changes nothing", user_data(c.alice, legacy) == (True, True))
        set_favourite(c.alice, legacy, "new")
        check("15  one click on the heart resolves it", user_data(c.alice, legacy) == (True, False))
    finally:
        for client in (c.alice, c.bob):
            for i in (a, b, legacy):
                client.delete(f"/UserFavoriteItems/{i}", params={"userId": client.user_id})
                client.delete(f"/UserItems/{i}/Rating", params={"userId": client.user_id})
    # the same exclusion on an album and on an artist item (the server does not look at the item type)
    album, artist = c.small[1]["AlbumId"], c.guest_wolf
    try:
        for kind, item_id, key in (("album", album, "AlbumIds"), ("artist", artist, "ArtistIds")):
            n = norm([item_id])
            set_favourite(c.alice, item_id, "new")
            check(f"15  {kind}: favourite set", user_data(c.alice, item_id) == (True, False))
            set_dislike(c.alice, item_id, "new")
            check(f"15  {kind}: dislike removes the favourite, {key} follows", user_data(c.alice, item_id) == (False, True) and n <= listing(c.alice)[key])
            set_favourite(c.alice, item_id, "new")
            check(f"15  {kind}: favourite removes the dislike, {key} follows", user_data(c.alice, item_id) == (True, False) and not (n & listing(c.alice)[key]))
    finally:
        clear_marks(c.alice, c.bob)
    errors = plugin_errors()
    check("15  no plugin error in the server log", not errors, errors[0][:160] if errors else "")


TOOLKIT_GUID = "fd26499b-e4c1-4a7d-8648-a898f06e647b"


def check_14c(c):
    """The playlist "Dislikes" of Playlist Toolkit holds songs disliked one by one, never albums or artists."""
    if not c.coexist:
        skip("14c coexistence of album and artist dislikes", "second plugin not installed (PLAYLIST_TOOLKIT_BUILD)")
        return
    if c.alice.get("/PlaylistToolkit/AutoPlaylists").status == 404:
        skip("14c coexistence of album and artist dislikes", "this Toolkit version has no automatic playlists")
        return
    clear_marks(c.alice, c.bob)
    toolkit = c.admin.get(f"/Plugins/{TOOLKIT_GUID}/Configuration").json()
    try:
        c.admin.post(f"/Plugins/{TOOLKIT_GUID}/Configuration", {**toolkit, "EnableDislikesPlaylist": True, "DislikesPlaylistName": "Dislikes"})
        a_song, b_song = c.small[0]["Id"], c.small[5]["Id"]
        album = c.small[10]["AlbumId"]
        rate(c.alice, a_song, False)
        rate(c.alice, b_song, False)
        rate(c.alice, album, False)
        rate(c.alice, c.guest_wolf, False)
        count = None
        for _ in range(40):
            state = c.alice.post("/PlaylistToolkit/AutoPlaylists/Sync").json()
            pid = (state.get("Dislikes") or {}).get("PlaylistId")
            if pid:
                items = c.alice.get(f"/Playlists/{pid}/Items", params={"userId": c.alice.user_id}).json()["Items"]
                count = len(items)
                if count == 2:
                    break
            time.sleep(0.5)
        check("14c the Toolkit playlist 'Dislikes' holds the 2 songs only (not the album, not the artist)", count == 2, f"items={count}")
    finally:
        c.admin.post(f"/Plugins/{TOOLKIT_GUID}/Configuration", toolkit)
        clear_marks(c.alice, c.bob)


def smart_shuffle_ids(client, playlist_id):
    r = client.get(f"/PlaylistToolkit/Playlists/{playlist_id}/SmartShuffle")
    if r.status in (404, 405):
        r = client.post(f"/PlaylistToolkit/Playlists/{playlist_id}/SmartShuffle", {})
    assert r.status == 200, r.status
    body = r.json()
    return norm(body.get("ItemIds") or body.get("itemIds") or [])


def check_14d(c):
    """Smart shuffle of Playlist Toolkit (1.3.2.0 and later) leaves out the songs of disliked albums and artists."""
    if not c.coexist:
        skip("14d smart shuffle and album/artist dislikes", "second plugin not installed (PLAYLIST_TOOLKIT_BUILD)")
        return
    version = next(p["Version"] for p in c.admin.get("/Plugins").json() if p["Name"] == "Playlist Toolkit")
    if tuple(int(x) for x in version.split(".")[:3]) < (1, 3, 2):
        skip("14d smart shuffle and album/artist dislikes", f"Playlist Toolkit {version} is older than 1.3.2.0")
        return
    clear_marks(c.alice, c.bob)
    keys = ["L1", "L2", "L3", "L4", "W1", "W2", "M1", "M2", "M3"]
    resp = c.alice.post("/Playlists", {"Name": "T-collab", "Ids": [c.collab[k]["Id"] for k in keys], "UserId": c.alice.user_id, "MediaType": "Audio", "IsPublic": False})
    pid = resp.json()["Id"]
    try:
        everything = {c.cid[k] for k in keys}
        check("14d nothing disliked: all songs", smart_shuffle_ids(c.alice, pid) == everything)
        rate(c.alice, c.guest_wolf, False)
        gone = {c.cid[k] for k in ("W1", "W2", "L3", "M1")}
        check("14d disliked artist: its songs (album artist and main artist) are left out", smart_shuffle_ids(c.alice, pid) == everything - gone)
        favourite(c.alice, c.collab["W1"]["Id"], True)
        check("14d a song with a heart stays in", smart_shuffle_ids(c.alice, pid) == everything - (gone - {c.cid["W1"]}))
        favourite(c.alice, c.collab["W1"]["Id"], False)
        rate(c.alice, c.guest_wolf, None)
        rate(c.alice, c.mixed_bag, False)
        check("14d disliked album: its songs are left out", smart_shuffle_ids(c.alice, pid) == everything - {c.cid[k] for k in ("M1", "M2", "M3")})
        rate(c.alice, c.mixed_bag, None)
        rate(c.alice, c.collab["L1"]["Id"], False)
        check("14d a song disliked one by one is left out", smart_shuffle_ids(c.alice, pid) == everything - {c.cid["L1"]})
    finally:
        c.alice.delete(f"/Items/{pid}")
        clear_marks(c.alice, c.bob)


def second_album(c):
    """A small album other than the one pick_dislikes uses: its 4 tracks X1..X4 in track order."""
    album_id, tracks = sorted(c.albums.items())[1]
    tracks = sorted(tracks, key=lambda t: t.get("IndexNumber", 0))
    assert len(tracks) == 4, len(tracks)
    return album_id, [norm([t["Id"]]).pop() for t in tracks], [t["Id"] for t in tracks]


RANDOM_ALL = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "5000"}


def random_ids(client, route="legacy"):
    if route == "items":
        r = client.get("/Items", params={**RANDOM_ALL, "userId": client.user_id})
    else:
        r = user_items(client, RANDOM_ALL)
    assert r.status == 200, r.status
    return item_ids(r), r.json()["TotalRecordCount"]


def plugin_errors():
    log = subprocess.run(["docker", "logs", CONTAINER], capture_output=True, text=True).stdout
    return [line for line in (log or "").splitlines() if ("Dislike:" in line or "Jellyfin.Plugin.Dislike" in line) and "[ERR]" in line]


def check_16(c):
    clear_marks(c.alice, c.bob)
    album, x, ids = second_album(c)
    try:
        rate(c.alice, album, False)
        rate(c.alice, c.guest_wolf, False)
        rate(c.alice, ids[2], False)
        favourite(c.alice, ids[1], True)
        found = listing(c.alice)
        check("16  ItemIds = the song disliked one by one", found["ItemIds"] == {x[2]}, str(found["ItemIds"]))
        check("16  AlbumIds, ArtistIds, ProtectedIds", found["AlbumIds"] == {norm([album]).pop()} and found["ArtistIds"] == norm([c.guest_wolf]) and found["ProtectedIds"] == {x[1]})
        check("16  ExcludedIds absent without the parameter", found["ExcludedIds"] is None)
        expected = {x[0], x[2], x[3]} | {c.cid[k] for k in ("W1", "W2", "L3", "M1")}
        got = excluded_ids(c.alice)
        check("16  ExcludedIds with the parameter", got == expected, f"got {len(got or [])} expected {len(expected)}")
        check_16_truncated(c, ids)
        bob = listing(c.bob, True)
        check("16  bob's lists are empty", not (bob["ItemIds"] | bob["AlbumIds"] | bob["ArtistIds"] | bob["ProtectedIds"]) and bob["ExcludedIds"] == set())
        check("16  401 without login", c.anon.get("/Dislike/Items").status == 401)
        c.admin.post("/Auth/Keys", params={"app": "dislike-e2e16"})
        key = next(k for k in c.admin.get("/Auth/Keys").json()["Items"] if k["AppName"] == "dislike-e2e16")
        try:
            keyed = jf.Client("key", token=key["AccessToken"])
            check("16  403 with an API key, also with the parameter", keyed.get("/Dislike/Items").status == 403 and keyed.get("/Dislike/Items", params={"includeExcluded": "true"}).status == 403)
        finally:
            c.admin.delete(f"/Auth/Keys/{key['AccessToken']}")
        clear_marks(c.alice)
        empty = listing(c.alice, True)
        check("16  removing the marks empties the lists", not (empty["AlbumIds"] | empty["ArtistIds"] | empty["ProtectedIds"] | empty["ItemIds"]) and empty["ExcludedIds"] == set())
    finally:
        clear_marks(c.alice, c.bob)


def check_16_truncated(c, ids):
    """Since 1.2.0.0 there is no upper bound: Truncated stays in the answer but is always false, the lists are complete."""
    def answer(include_excluded=False):
        resp = c.alice.get("/Dislike/Items", params={"includeExcluded": "true"} if include_excluded else None)
        assert resp.status == 200, resp.status
        data = resp.json()
        return data.get("Truncated", data.get("truncated")), len(lst(data, "ItemIds")), len(lst(data, "ExcludedIds") or [])

    check("16  Truncated is false, with and without the parameter", answer()[0] is False and answer(True)[0] is False)
    rate(c.alice, ids[0], False)
    try:
        truncated, songs, excluded = answer(True)
        check("16  Truncated stays false and both lists are complete after one more dislike", truncated is False and songs == 2 and excluded >= songs, f"{truncated} {songs} {excluded}")
        original = get_config(c.admin)
        check("16  the setting MaxExcludedItems is gone from the configuration", "MaxExcludedItems" not in original and "maxExcludedItems" not in original, str(sorted(original)))
        check("16  the new settings have their defaults", [original.get(k) for k in ("FetchMarginPercent", "FetchMarginMinimum", "MaxFetchRounds", "MaxExpectedExcludedShare")] == [10, 10, 4, 0.9], str(original))
    finally:
        rate(c.alice, ids[0], None)


def check_17(c):
    clear_marks(c.alice, c.bob)
    album, x, ids = second_album(c)
    other_album = sorted(c.albums.items())[2][0]
    gone = {x[0], x[2], x[3]}
    try:
        rate(c.alice, album, False)
        rate(c.alice, ids[2], False)
        favourite(c.alice, ids[1], True)
        total = len(c.all_ids)
        for route in ("items", "legacy"):
            ia, ta = random_ids(c.alice, route)
            ib, tb = random_ids(c.bob, route)
            in_b = {i for i in ia if i in set(x)}
            check(f"17  random query, route {route}: of the album only track 2, total - 3", in_b == {x[1]} and ta == total - 3 and set(ia) == c.all_ids - gone, f"{in_b} total={ta}")
            check(f"17  random query, route {route}: bob gets all 4", set(x) <= set(ib) and tb == total)
        lib = [f for f in c.admin.get("/Library/VirtualFolders").json() if f["Name"] == "Music"][0]["ItemId"]
        q = {"ParentId": lib, "Filters": "IsNotFolder", "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio,Video"}
        web = item_ids(user_items(c.alice_web, {**q, **COMMON}))
        plain = item_ids(user_items(c.alice, {**q, **COMMON, "Limit": "5000"}))
        check("17  library play all (R2) = the same request of another client minus the 3 songs", web == [i for i in plain if i not in gone][:300] and len(web) == 300, f"{len(web)}")
        genre = c.alice.get(f"/Items/{ids[0]}", params={"UserId": c.alice.user_id}).json()["GenreItems"][0]["Name"]
        clean = True
        for path in (f"/Albums/{other_album}/InstantMix", f"/MusicGenres/{urllib.parse.quote(genre)}/InstantMix"):
            for _ in range(3):
                r = mix(c.alice, path)
                clean &= r.status == 200 and set(item_ids(r)).isdisjoint(gone)
        check("17  Instant Mix of another album and of the genre: no excluded id", clean)
        r = user_items(c.alice, {"ParentId": album, "SortBy": "ParentIndexNumber,IndexNumber,SortName"})
        check("17  display request for the album's children returns 4", r.status == 200 and len(item_ids(r)) == 4, str(len(item_ids(r))))
        for label, client, extra in (("plain", c.alice, {}), ("queue signature", c.alice_web, COMMON)):
            r = user_items(client, {"Ids": ids[0], **extra})
            check(f"17  Ids=<song of the album> returns it ({label})", item_ids(r) == [x[0]])
        favourite(c.alice, ids[1], False)
        ia, _ = random_ids(c.alice)
        check("17  without the heart track 2 is gone from the next random query", x[1] not in set(ia))
        rate(c.alice, album, None)
        ia, _ = random_ids(c.alice)
        check("17  removing the album dislike: tracks 1, 2, 4 are back, track 3 stays out", {x[0], x[1], x[3]} <= set(ia) and x[2] not in set(ia))
    finally:
        clear_marks(c.alice, c.bob)


COLLAB_EXPECTED = {
    "guest_wolf": {"AlbumArtist": ["W1", "W2"], "AlbumOrMainArtist": ["W1", "W2", "L3", "M1"], "AnyArtist": ["W1", "W2", "L2", "L3", "M1", "M2"]},
    "lead_lynx": {"AlbumArtist": ["L1", "L2", "L3", "L4"], "AlbumOrMainArtist": ["L1", "L2", "L3", "L4", "M2"], "AnyArtist": ["L1", "L2", "L3", "L4", "M2"]},
    "solo_sparrow": {"AlbumArtist": [], "AlbumOrMainArtist": ["M3"], "AnyArtist": ["M3"]},
}


def check_18(c):
    clear_marks(c.alice, c.bob)
    original = get_config(c.admin)
    try:
        for artist, by_scope in COLLAB_EXPECTED.items():
            for scope, keys in by_scope.items():
                set_config(c.admin, {**original, "ArtistDislikeScope": scope})
                rate(c.alice, getattr(c, artist), False)
                expected = {c.cid[k] for k in keys}
                got = excluded_ids(c.alice)
                ids, _ = random_ids(c.alice)
                check(f"18  {artist}, scope {scope}: ExcludedIds {sorted(keys)}", got == expected, f"got {len(got)} expected {len(expected)}")
                check(f"18  {artist}, scope {scope}: random query leaves out exactly those", set(ids) == c.all_ids - expected)
                rate(c.alice, getattr(c, artist), None)
        cfg = c.alice.get("/Dislike/Config").json()
        check("18  /Dislike/Config reports the scope", (cfg.get("ArtistDislikeScope") or cfg.get("artistDislikeScope")) == "AnyArtist")
        set_config(c.admin, {**original, "ArtistDislikeScope": "nonsense"})
        cfg = c.alice.get("/Dislike/Config").json()
        check("18  an unknown scope reads as the default", (cfg.get("ArtistDislikeScope") or cfg.get("artistDislikeScope")) == "AlbumOrMainArtist")
    finally:
        set_config(c.admin, original)
        clear_marks(c.alice, c.bob)


def named_query(c, **extra):
    return {"Filters": "IsNotFolder", "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio", **extra}


def check_19(c):
    clear_marks(c.alice, c.bob)
    original = get_config(c.admin)
    W = lambda *keys: {c.cid[k] for k in keys}  # noqa: E731
    try:
        rate(c.alice, c.guest_wolf, False)

        def parent(album, **extra):
            return set(item_ids(user_items(c.alice_web, {**named_query(c, ParentId=album, **extra), **COMMON})))

        def artist():
            return set(item_ids(user_items(c.alice_web, {**named_query(c, ArtistIds=c.guest_wolf), **COMMON})))

        check("19  Play on the album of a disliked artist returns its songs", parent(c.wolf_solo) == W("W1", "W2"))
        check("19  the same sorted Random", parent(c.wolf_solo, SortBy="Random") == W("W1", "W2"))
        check("19  ArtistIds=<disliked artist> returns all songs where the artist appears", artist() == W("W1", "W2", "L2", "L3", "M1", "M2"))
        rate(c.alice, c.mixed_bag, False)
        check("19  a disliked album of that artist stays out", artist() == W("W1", "W2", "L2", "L3"))
        rate(c.alice, c.wolf_solo, False)
        check("19  Play on a disliked album returns its songs", parent(c.wolf_solo) == W("W1", "W2"))
        rate(c.alice, c.collab["W1"]["Id"], False)
        check("19  a song disliked one by one stays out of it", parent(c.wolf_solo) == W("W2"))
        rate(c.alice, c.collab["W1"]["Id"], None)
        set_config(c.admin, {**original, "ExplicitPlayIgnoresAlbumArtistDislike": False})
        check("19  setting off: Play on the disliked album returns nothing", parent(c.wolf_solo) == set())
        check("19  setting off: ArtistIds=<disliked artist> returns only the song nothing else covers", artist() == W("L2"))
    finally:
        set_config(c.admin, original)
        clear_marks(c.alice, c.bob)


def wait_count(admin, alice, expected, timeout=90):
    end = time.time() + timeout
    n = None
    while time.time() < end:
        n = admin.get("/Items", params={"IncludeItemTypes": "Audio", "Recursive": "true", "Limit": "0", "UserId": admin.user_id}).json()["TotalRecordCount"]
        if n == expected:
            return True
        time.sleep(1)
    return False


def check_20(c):
    clear_marks(c.alice, c.bob)
    original = get_config(c.admin)
    extra = jf.HERE / "music" / "collab" / "Guest Wolf" / "Wolf Solo" / "99 - Extra.opus"
    source = jf.HERE / "music" / "collab" / "Guest Wolf" / "Wolf Solo" / "01 - Collab Song 05.opus"
    album, x, ids = second_album(c)
    try:
        for seconds in (3600, 0):
            set_config(c.admin, {**original, "SnapshotCacheSeconds": seconds})
            tag = f"20  cache {seconds} s"
            ex0 = excluded_ids(c.alice)
            rate(c.alice, album, False)
            check(f"{tag}: dislike an album, excluded in the next request", set(x) <= excluded_ids(c.alice))
            rate(c.alice, album, None)
            check(f"{tag}: removed, back in the next request", not (set(x) & excluded_ids(c.alice)))
            rate(c.alice, c.guest_wolf, False)
            check(f"{tag}: artist dislike, excluded in the next request", c.cid["W1"] in excluded_ids(c.alice))
            favourite(c.alice, c.collab["W1"]["Id"], True)
            check(f"{tag}: heart on, protected in the next request", c.cid["W1"] not in excluded_ids(c.alice))
            favourite(c.alice, c.collab["W1"]["Id"], False)
            check(f"{tag}: heart off, excluded again", c.cid["W1"] in excluded_ids(c.alice))
            set_config(c.admin, {**original, "SnapshotCacheSeconds": seconds, "ArtistDislikeScope": "AlbumArtist"})
            check(f"{tag}: scope change shows in the next request", c.cid["L3"] not in excluded_ids(c.alice) and c.cid["W2"] in excluded_ids(c.alice))
            set_config(c.admin, {**original, "SnapshotCacheSeconds": seconds})
            rate(c.alice, c.guest_wolf, None)
            assert not excluded_ids(c.alice), ex0
        # a library change: a new song by the disliked artist appears while the snapshot is cached
        set_config(c.admin, {**original, "SnapshotCacheSeconds": 3600})
        rate(c.alice, c.guest_wolf, False)
        before = excluded_ids(c.alice)
        count = len(c.all_ids)
        subprocess.run(["cp", str(source), str(extra)], check=True)
        c.admin.post("/Library/Refresh")
        grew = wait_count(c.admin, c.alice, count + 1)
        # the song appears before its tags are read: poll until the scan has finished it
        after = excluded_ids(c.alice)
        for _ in range(30):
            if len(after - before) == 1:
                break
            time.sleep(1)
            after = excluded_ids(c.alice)
        check("20  library change: the new song of the disliked artist is excluded at once (cache 3600 s)", grew and len(after - before) == 1, f"grew={grew} new={len(after - before)}")
        subprocess.run(["gio", "trash", str(extra)], check=True)
        c.admin.post("/Library/Refresh")
        check("20  the copy is gone again", wait_count(c.admin, c.alice, count))
        for _ in range(30):
            if excluded_ids(c.alice) == before:
                break
            time.sleep(1)
        check("20  and no longer excluded", excluded_ids(c.alice) == before)
    finally:
        if extra.exists():
            subprocess.run(["gio", "trash", str(extra)], check=False)
            c.admin.post("/Library/Refresh")
            wait_count(c.admin, c.alice, len(c.all_ids))
        set_config(c.admin, original)
        clear_marks(c.alice, c.bob)
    check("20  no plugin error in the server log", not plugin_errors(), (plugin_errors() or [""])[0][:160])


def check_21(c):
    clear_marks(c.alice, c.bob)
    original = get_config(c.admin)
    album, x, ids = second_album(c)
    try:
        rate(c.alice, album, False)
        rate(c.alice, c.guest_wolf, False)
        rate(c.alice, ids[0], False)
        favourite(c.alice, ids[1], True)
        set_config(c.admin, {**original, "DislikeAlbumsAndArtists": False})
        found = listing(c.alice, True)
        check("21  off: AlbumIds, ArtistIds, ProtectedIds are empty", not (found["AlbumIds"] | found["ArtistIds"] | found["ProtectedIds"]))
        ids_now, _ = random_ids(c.alice)
        songs_of_containers = set(x) | {c.cid[k] for k in ("W1", "W2", "L3", "M1")}
        check("21  off: the songs of the album and the artist are in the random query, the song dislike still works",
              (songs_of_containers - {x[0]}) <= set(ids_now) and x[0] not in set(ids_now))
        check("21  off: /Dislike/Config says so", (c.alice.get("/Dislike/Config").json().get("DislikeAlbumsAndArtists", c.alice.get("/Dislike/Config").json().get("dislikeAlbumsAndArtists"))) is False)
        set_config(c.admin, original)
        ids_now, _ = random_ids(c.alice)
        check("21  on again: excluded again", {x[0], x[2], x[3], c.cid["W1"]}.isdisjoint(ids_now) and x[1] in set(ids_now))
    finally:
        set_config(c.admin, original)
        clear_marks(c.alice, c.bob)


def check_22(c):
    clear_marks(c.alice, c.bob)
    try:
        song_artists = {norm([a["Id"]]).pop() for k in ("T1", "T2", "T3", "T4") for a in c.collab[k]["AlbumArtists"]}
        found = c.alice.get("/Items", params={"IncludeItemTypes": "MusicArtist", "Recursive": "true", "SearchTerm": "Twin Tiger", "UserId": c.alice.user_id}).json()["Items"]
        all_artists = song_artists | {norm([i["Id"]]).pop() for i in found}
        if len(all_artists) < 2:
            skip("22  twins", f"only {len(all_artists)} artist item(s) named Twin Tiger; twins untested")
            return
        rated = sorted(all_artists - song_artists or all_artists)[0]
        rate(c.alice, rated, False)
        got = listing(c.alice, True)
        t = {c.cid[k] for k in ("T1", "T2", "T3", "T4")}
        others = all_artists - {rated}
        check("22  every song of the name is excluded", t <= got["ExcludedIds"], f"{len(t & got['ExcludedIds'])} of 4")
        check("22  ArtistTwins maps every other item to the rated one", all(got["Twins"].get(o) == rated for o in others) and len(got["Twins"]) == len(others), str(got["Twins"]))
    finally:
        clear_marks(c.alice, c.bob)


def check_23(c):
    """1.2.0.0: no upper bound; shuffle and play all fill the limit although the first block is excluded."""
    clear_marks(c.alice, c.bob)
    find_ids(c)
    found = c.alice.get("/Items", params={"IncludeItemTypes": "MusicArtist", "Recursive": "true", "SearchTerm": "Bulk Artist",
                                          "UserId": c.alice.user_id, "Limit": "1000", "SortBy": "SortName"}).json()["Items"]
    artists = [a for a in found if a["Name"].startswith("Bulk Artist")]
    try:
        for a in artists[:150]:
            rate(c.alice, a["Id"], False)
        gone = excluded_ids(c.alice)
        check("23  many artists excluded", len(gone) > 150, str(len(gone)))
        for route in ("items", "legacy"):
            lengths, leaks = [], 0
            for _ in range(3):
                q = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "100"}
                r = c.alice.get("/Items", params={**q, "userId": c.alice.user_id}) if route == "items" else user_items(c.alice, q)
                ids = item_ids(r)
                lengths.append(len(ids))
                leaks += len(set(ids) & gone)
            check(f"23  shuffle Limit=100 ({route}): 100 songs each time, none excluded", lengths == [100, 100, 100] and leaks == 0, f"{lengths} leaks={leaks}")
        q = {"ParentId": c.library_id, "Filters": "IsNotFolder", "Recursive": "true", "SortBy": PLAY_SORT, "MediaTypes": "Audio,Video", **COMMON, "Limit": "100"}
        plain = {k: v for k, v in q.items() if k not in ("Fields", "EnableTotalRecordCount")}
        everything = item_ids(user_items(c.alice, {**plain, "Limit": "5000"}))
        r = user_items(c.alice_web, q)
        ids = item_ids(r)
        survivors = [i for i in everything if i not in gone]
        first_block = everything[:100]
        check("23  play all: the first 100 of the list are excluded, the queue is still full", len(set(first_block) & gone) > 50 and len(ids) == 100 and not set(ids) & gone, f"got {len(ids)}")
        check("23  play all: same songs in the same order as the unfiltered list without the excluded ones", ids == survivors[:100])
        resp = c.alice.get("/Items", params={"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": "100", "userId": c.alice.user_id})
        total = resp.json()["TotalRecordCount"]
        check("23  total of a shuffle is not below the songs that remain", total >= len(c.all_ids) - len(gone), f"{total}")
        check("23  no plugin error in the server log", not plugin_errors(), str(plugin_errors()[:2]))
    finally:
        clear_marks(c.alice, c.bob)


CHECKS = {1: check_1, 2: check_2, 3: check_3, 4: check_4, 5: check_5, 6: check_6, 7: check_7, 8: check_8, 9: check_9,
          10: check_10, 11: check_11, 12: check_12, 13: check_13, 14: check_14, 15: check_15,
          16: check_16, 17: check_17, 18: check_18, 19: check_19, 20: check_20, 21: check_21, 22: check_22, 23: check_23}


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
                if number == 14:
                    check_14c(c)
                    check_14d(c)
    finally:
        set_config(c.admin, original)
        clear_ratings(c.alice, c.bob)
    failed = [r for r in RESULTS if not r[1]]
    print(f"\n{len(RESULTS) - len(failed)} of {len(RESULTS)} checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
