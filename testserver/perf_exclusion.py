#!/usr/bin/env python3
"""Measurement P2 (decision D24): shuffle and "play all" with many excluded songs, and the cold path after a rating
change. Run on a library made with BULK_TRACKS=40000 BULK_ARTISTS=2000 (see docs/architecture.md); the regular checks
are not valid on that library. Local test server only (same safety rules as jf.py).

alice dislikes a number of bulk artists (20 songs each). Per step, 5 runs (all values from the environment):
  - shuffle: /Items, SortBy=Random, Limit=100, with total
  - play all: the web client's library queue, Limit=300, no total
each with seconds, the number of fetch rounds (response header X-Dislike-Rounds, only the 1.2.x build sends it), the
returned count and a leak check (no song of a disliked artist). Cold path: a rating change (a song is disliked or
cleared) followed by a timed shuffle, and GET /Dislike/Items?includeExcluded=true after a change.
Settings and marks are restored at the end.

Environment (defaults in brackets):
  PERF_STEPS          disliked artists per step, comma separated (0,500,1500)
  PERF_COLD_STEPS     steps for the cold path (empty = none)
  PERF_RUNS           runs per measurement (5)
  PERF_SHUFFLE_LIMIT  (100)   PERF_PLAYALL_LIMIT (300)
  PERF_LAYOUT         spread (every k-th artist) or block (the first artists, so the whole start of the play-all
                      list is excluded) (spread)
  PERF_PLAYALL_SCOPE  library (ParentId = the music library, as the web client sends it) or all (no ParentId: every song;
                      use this when the library scan of a big bulk library did not finish and some songs have no
                      ancestors yet) (library)
  PERF_MAX_EXCLUDED   when set, written to the old build's setting MaxExcludedItems (old build only)
  PERF_OUT            file for the results as JSON
"""
import json
import os
import statistics
import sys
import time

import jf
import test_api as t

STEPS = [int(x) for x in os.environ.get("PERF_STEPS", "0,500,1500").split(",") if x.strip()]
COLD_STEPS = [int(x) for x in os.environ.get("PERF_COLD_STEPS", "").split(",") if x.strip()]
RUNS = int(os.environ.get("PERF_RUNS", "5"))
SHUFFLE_LIMIT = int(os.environ.get("PERF_SHUFFLE_LIMIT", "100"))
PLAYALL_LIMIT = int(os.environ.get("PERF_PLAYALL_LIMIT", "300"))
LAYOUT = os.environ.get("PERF_LAYOUT", "spread")
MAX_EXCLUDED = os.environ.get("PERF_MAX_EXCLUDED")
PLAYALL_SCOPE = os.environ.get("PERF_PLAYALL_SCOPE", "library")


def timed(call):
    start = time.time()
    resp = call()
    return resp, time.time() - start


def pick(artists, n):
    if LAYOUT == "block":
        return artists[:n]
    return [artists[j * len(artists) // n] for j in range(n)] if n else []


def main():
    alice = jf.login("alice")
    web = jf.login("alice", client_name=t.WEB)
    admin = jf.login("testadmin")
    original = t.get_config(admin)
    found = alice.get("/Items", params={"IncludeItemTypes": "MusicArtist", "Recursive": "true", "SearchTerm": "Bulk Artist",
                                        "UserId": alice.user_id, "Limit": "10000", "SortBy": "SortName"}).json()["Items"]
    artists = [a for a in found if a["Name"].startswith("Bulk Artist")]
    songs = alice.get("/Items", params={"IncludeItemTypes": "Audio", "Recursive": "true", "Limit": "0", "UserId": alice.user_id}).json()["TotalRecordCount"]
    print(f"{len(artists)} bulk artists, {songs} songs, layout {LAYOUT}, {RUNS} runs")
    lib = [f for f in admin.get("/Library/VirtualFolders").json() if f["Name"] == "Music"][0]["ItemId"]
    probe = alice.get("/Items", params={"IncludeItemTypes": "Audio", "Recursive": "true", "UserId": alice.user_id, "Limit": "1", "SortBy": "SortName", "SortOrder": "Descending"}).json()["Items"][0]["Id"]
    shuffle_q = {"IncludeItemTypes": "Audio", "Recursive": "true", "SortBy": "Random", "Limit": str(SHUFFLE_LIMIT), "userId": alice.user_id}
    playall_q = {"Filters": "IsNotFolder", "Recursive": "true", "SortBy": t.PLAY_SORT, "MediaTypes": "Audio,Video", **t.COMMON, "Limit": str(PLAYALL_LIMIT)}
    if PLAYALL_SCOPE == "library":
        playall_q["ParentId"] = lib
    else:
        playall_q["IncludeItemTypes"] = "Audio"
    results = []
    current = set()

    def apply(target):
        for a in current - target:
            t.rate(alice, a, None)
        for a in target - current:
            t.rate(alice, a, False)
        current.clear()
        current.update(target)

    def measure(call, names, limit):
        times, rounds, counts, leaks = [], [], [], 0
        call()  # warm up: builds the snapshot of this step
        for _ in range(RUNS):
            resp, took = timed(call)
            assert resp.status == 200, resp.status
            items = resp.json()["Items"]
            times.append(took)
            counts.append(len(items))
            rounds.append(int(resp.headers.get("X-Dislike-Rounds", 0)))
            leaks += sum(1 for i in items if any(x["Name"] in names for x in i.get("AlbumArtists", [])))
        return {"median": statistics.median(times), "max": max(times), "rounds_median": statistics.median(rounds), "rounds_max": max(rounds),
                "full": all(c == limit for c in counts), "counts": sorted(set(counts)), "leaks": leaks}

    ok_all = True
    try:
        t.clear_marks(alice)
        if MAX_EXCLUDED:
            t.set_config(admin, {**original, "MaxExcludedItems": int(MAX_EXCLUDED)})
        for step in STEPS:
            chosen = pick(artists, step)
            apply({a["Id"] for a in chosen})
            names = {a["Name"] for a in chosen}
            row = {"artists": step, "excluded": step * 20}
            row["shuffle"] = measure(lambda: alice.get("/Items", params=shuffle_q), names, SHUFFLE_LIMIT)
            row["playall"] = measure(lambda: t.user_items(web, playall_q), names, PLAYALL_LIMIT)
            if step in COLD_STEPS:
                cold, cold_list = [], []
                for i in range(RUNS):
                    t.rate(alice, probe, False if i % 2 == 0 else None)  # a rating change throws the snapshot away
                    resp, took = timed(lambda: alice.get("/Items", params=shuffle_q))
                    assert resp.status == 200, resp.status
                    cold.append(took)
                    t.rate(alice, probe, None if i % 2 == 0 else False)
                    resp, took = timed(lambda: alice.get("/Dislike/Items", params={"includeExcluded": "true"}))
                    assert resp.status == 200, resp.status
                    cold_list.append(took)
                t.rate(alice, probe, None)
                row["cold_shuffle"] = {"median": statistics.median(cold), "max": max(cold)}
                row["cold_list"] = {"median": statistics.median(cold_list), "max": max(cold_list)}
            results.append(row)
            bad = row["shuffle"]["leaks"] + row["playall"]["leaks"]
            ok = bad == 0 and row["shuffle"]["full"] and row["playall"]["full"]
            ok_all &= ok
            line = (f"{step:5d} artists {step * 20:6d} excluded | shuffle {row['shuffle']['median']:.2f}/{row['shuffle']['max']:.2f} s "
                    f"rounds {row['shuffle']['rounds_median']:g}/{row['shuffle']['rounds_max']} full={row['shuffle']['full']} | "
                    f"play all {row['playall']['median']:.2f}/{row['playall']['max']:.2f} s rounds {row['playall']['rounds_median']:g}/{row['playall']['rounds_max']} "
                    f"full={row['playall']['full']} {row['playall']['counts']} | leaks {bad}")
            if "cold_shuffle" in row:
                line += (f" | cold shuffle {row['cold_shuffle']['median']:.2f}/{row['cold_shuffle']['max']:.2f} s, "
                         f"cold list {row['cold_list']['median']:.2f}/{row['cold_list']['max']:.2f} s")
            print(line + f" -> {'PASS' if ok else 'FAIL'}", flush=True)
    finally:
        t.set_config(admin, original)
        t.clear_marks(alice)
        if os.environ.get("PERF_OUT"):
            with open(os.environ["PERF_OUT"], "w") as out:
                json.dump(results, out, indent=1)
    return 0 if ok_all else 1


if __name__ == "__main__":
    sys.exit(main())
