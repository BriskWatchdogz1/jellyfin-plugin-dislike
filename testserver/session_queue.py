#!/usr/bin/env python3
"""Prints the play queue of alice's browser session and how many disliked ids it contains."""
import jf

alice = jf.login("alice", device_id="queue-probe")
disliked = {i.replace("-", "").lower() for i in alice.get("/Dislike/Items").json()["ItemIds"]}
for session in alice.get("/Sessions").json():
    if session.get("Client") == "Jellyfin Web" and session.get("UserName") == "alice" and session.get("NowPlayingQueue"):
        queue = [q["Id"].replace("-", "").lower() for q in session["NowPlayingQueue"]]
        now = session.get("NowPlayingItem", {}).get("Name")
        print(f"queue={len(queue)} disliked-in-queue={sum(1 for i in queue if i in disliked)} now={now} (dislikes of alice: {len(disliked)})")
        marks = ["D" if i in disliked else "." for i in queue]
        print("".join(marks[:80]))
