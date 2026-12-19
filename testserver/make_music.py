#!/usr/bin/env python3
"""Generates tagged test tracks (short sine tones) under testserver/music.

Sets, every track carries a genre (three genres, so Instant Mix has seeds):
  small/    a handful of artists and albums
  collab/   13 songs with guest artists, a compilation album and 2 albums of one artist name ("Twin Tiger"),
  collab2/  the second folder of that artist (check 22); the tag "A;B" holds 2 artists (library option)
  bulk/     BULK_TRACKS tracks (default 400, more than the web client's limit of 300 per queue)
"""
import concurrent.futures
import os
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent / "music"
GENRES = ["Test Rock", "Test Jazz", "Test Folk"]
BULK_TRACKS = int(os.environ.get("BULK_TRACKS", "400"))
BULK_ARTISTS = int(os.environ.get("BULK_ARTISTS", "300"))
DURATIONS = [2, 3, 4, 5, 6]


def base_file(seconds: int) -> pathlib.Path:
    path = ROOT / ".base" / f"tone{seconds}.opus"
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(
            ["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", f"sine=frequency={200 + 60 * seconds}:duration={seconds}",
             "-c:a", "libopus", "-b:a", "24k", str(path)],
            check=True)
    return path


def make(track):
    path, title, artist, album, number, seconds, genre, *rest = track
    album_artist = rest[0] if rest else artist
    if path.exists():
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run(
        ["ffmpeg", "-v", "error", "-y", "-i", str(base_file(seconds)), "-c", "copy",
         "-metadata", f"title={title}", "-metadata", f"artist={artist}", "-metadata", f"album_artist={album_artist}",
         "-metadata", f"album={album}", "-metadata", f"track={number}", "-metadata", f"genre={genre}", str(path)],
        check=True)


def small_set():
    tracks = []
    artists = ["Amber Fox", "Blue Heron", "Crimson Tide Trio", "Dusty Owl", "Echo Lynx", "Frost Wolf"]
    for a, artist in enumerate(artists):
        for album_no in range(1, 3):
            album = f"{artist} Album {album_no}"
            for n in range(1, 5):
                title = f"{artist.split()[0]} Song {album_no}{n}"
                path = ROOT / "small" / artist / album / f"{n:02d} - {title}.opus"
                tracks.append((path, title, artist, album, n, DURATIONS[(a + n) % len(DURATIONS)], GENRES[a % 3]))
    return tracks


def collab_set():
    """The collaboration songs of the album and artist checks (keys L1..T4 as in the plan)."""
    rows = [
        # set, album artist, album, artist tag
        ("collab", "Lead Lynx", "Lynx and Friends", "Lead Lynx"),                  # L1
        ("collab", "Lead Lynx", "Lynx and Friends", "Lead Lynx;Guest Wolf"),       # L2
        ("collab", "Lead Lynx", "Lynx and Friends", "Guest Wolf;Lead Lynx"),       # L3
        ("collab", "Lead Lynx", "Lynx and Friends", "Lead Lynx"),                  # L4
        ("collab", "Guest Wolf", "Wolf Solo", "Guest Wolf"),                       # W1
        ("collab", "Guest Wolf", "Wolf Solo", "Guest Wolf"),                       # W2
        ("collab", "Various Collab", "Mixed Bag", "Guest Wolf"),                   # M1
        ("collab", "Various Collab", "Mixed Bag", "Lead Lynx;Guest Wolf"),         # M2
        ("collab", "Various Collab", "Mixed Bag", "Solo Sparrow"),                 # M3
        ("collab", "Twin Tiger", "Tiger One", "Twin Tiger"),                       # T1
        ("collab", "Twin Tiger", "Tiger One", "Twin Tiger"),                       # T2
        ("collab2", "Twin Tiger", "Tiger Two", "Twin Tiger"),                      # T3
        ("collab2", "Twin Tiger", "Tiger Two", "Twin Tiger"),                      # T4
    ]
    tracks = []
    counters = {}
    for i, (folder, album_artist, album, artist) in enumerate(rows, start=1):
        n = counters[album] = counters.get(album, 0) + 1
        title = f"Collab Song {i:02d}"
        path = ROOT / folder / album_artist / album / f"{n:02d} - {title}.opus"
        tracks.append((path, title, artist, album, n, DURATIONS[i % len(DURATIONS)], GENRES[i % 3], album_artist))
    return tracks


def bulk_set():
    tracks = []
    for i in range(BULK_TRACKS):
        artist_no = (i * 7919) % BULK_ARTISTS  # spread tracks unevenly over artists
        artist = f"Bulk Artist {artist_no:03d}"
        album = f"Bulk Album {artist_no:03d}-{(i // BULK_ARTISTS) // 10 + 1}"
        title = f"Bulk Track {i:04d}"
        path = ROOT / "bulk" / artist / album / f"{i:04d} - {title}.opus"
        tracks.append((path, title, artist, album, i % 99 + 1, DURATIONS[i % len(DURATIONS)], GENRES[i % 3]))
    return tracks


def main():
    for seconds in DURATIONS:
        base_file(seconds)
    tracks = small_set() + collab_set() + bulk_set()
    with concurrent.futures.ThreadPoolExecutor(max_workers=os.cpu_count() or 4) as pool:
        list(pool.map(make, tracks))
    print(f"{len(tracks)} tracks under {ROOT}")


if __name__ == "__main__":
    sys.exit(main())
