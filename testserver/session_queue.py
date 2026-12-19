#!/usr/bin/env python3
"""Prints the play queue of alice's browser session: entries that are disliked one by one (D) and entries that the
server's random queries leave out because of a disliked album or artist (A, from ExcludedIds)."""
import jf

alice = jf.login("alice", device_id="queue-probe")
listing = alice.get("/Dislike/Items", params={"includeExcluded": "true"}).json()


def ids(name):
    values = listing.get(name) if name in listing else listing.get(name[0].lower() + name[1:])
    return {i.replace("-", "").lower() for i in (values or [])}


disliked = ids("ItemIds")
excluded = ids("ExcludedIds")
for session in alice.get("/Sessions").json():
    if session.get("Client") == "Jellyfin Web" and session.get("UserName") == "alice" and session.get("NowPlayingQueue"):
        queue = [q["Id"].replace("-", "").lower() for q in session["NowPlayingQueue"]]
        now = session.get("NowPlayingItem", {}).get("Name")
        print(f"queue={len(queue)} disliked-in-queue={sum(1 for i in queue if i in disliked)} "
              f"excluded-in-queue={sum(1 for i in queue if i in excluded)} now={now} "
              f"(dislikes of alice: {len(disliked)}, excluded: {len(excluded)})")
        print("".join("D" if i in disliked else ("A" if i in excluded else ".") for i in queue[:80]))
