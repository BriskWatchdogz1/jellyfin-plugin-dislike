#!/usr/bin/env python3
"""Creates demo playlists and dislikes for browser tests (owner: alice). Prints names and ids.

Playlists: "Demo Small" (24 tracks), "Demo Long" (all bulk tracks).
Dislikes: alice 3 tracks of one small album, 5 tracks of "Demo Small", 20 bulk tracks; bob 2 other tracks.
Albums and artists: alice dislikes one small album that has no single dislikes ("Demo Album", prints its tracks),
hearts its track 2, and dislikes the artist Guest Wolf (collab set).
"""
import jf


def main():
    alice = jf.login("alice")
    bob = jf.login("bob")
    items = alice.get("/Items", params={"IncludeItemTypes": "Audio", "Recursive": "true", "UserId": alice.user_id,
                                        "SortBy": "SortName", "Limit": "5000", "Fields": "Path"}).json()["Items"]
    small = [i for i in items if "/small/" in i["Path"]]
    bulk = [i["Id"] for i in items if "/bulk/" in i["Path"]]
    albums = {}
    for t in small:
        albums.setdefault(t["AlbumId"], []).append(t)
    album_id, album_tracks = sorted(albums.items())[0]
    album_tracks.sort(key=lambda t: t.get("IndexNumber", 0))
    demo_small = [t["Id"] for t in small[:24]]
    existing = {p["Name"]: p["Id"] for p in alice.get("/Items", params={"IncludeItemTypes": "Playlist", "Recursive": "true", "UserId": alice.user_id}).json()["Items"]}
    for name, ids in (("Demo Small", demo_small), ("Demo Long", bulk)):
        if name not in existing:
            resp = alice.post("/Playlists", {"Name": name, "Ids": ids, "UserId": alice.user_id, "MediaType": "Audio", "IsPublic": False})
            existing[name] = resp.json()["Id"]
        print(name, existing[name])
    for t in album_tracks[:3]:
        alice.post(f"/UserItems/{t['Id']}/Rating", params={"userId": alice.user_id, "likes": "false"})
    five = [i for i in demo_small if i not in {t["Id"] for t in album_tracks[:3]}][:5]
    for i in five:
        alice.post(f"/UserItems/{i}/Rating", params={"userId": alice.user_id, "likes": "false"})
    for i in bulk[:20]:
        alice.post(f"/UserItems/{i}/Rating", params={"userId": alice.user_id, "likes": "false"})
    for i in bulk[100:102]:
        bob.post(f"/UserItems/{i}/Rating", params={"userId": bob.user_id, "likes": "false"})
    print("album with 3 disliked tracks", album_id, [t["Name"] for t in album_tracks])

    # a second small album without single dislikes: disliked as a whole, track 2 hearted
    other_id, other_tracks = next((k, v) for k, v in sorted(albums.items()) if k != album_id and not ({t["Id"] for t in v} & set(five)))
    other_tracks.sort(key=lambda t: t.get("IndexNumber", 0))
    alice.post(f"/UserItems/{other_id}/Rating", params={"userId": alice.user_id, "likes": "false"})
    alice.post(f"/UserFavoriteItems/{other_tracks[1]['Id']}", params={"userId": alice.user_id})
    print("disliked album", other_id, [(t["Name"], t["Id"]) for t in other_tracks], "(track 2 hearted)")
    wolf = next((t for t in items if t["Name"] == "Collab Song 05"), None)
    if wolf:
        wolf_id = wolf["AlbumArtists"][0]["Id"]
        alice.post(f"/UserItems/{wolf_id}/Rating", params={"userId": alice.user_id, "likes": "false"})
        print("disliked artist Guest Wolf", wolf_id, "album Wolf Solo", wolf["AlbumId"])


if __name__ == "__main__":
    main()
