# Dislike for Jellyfin

A Jellyfin server plugin that gives every user a **per-user dislike for songs, albums and artists**: a
thumbs-down button next to the heart, and disliked music stays out of shuffle, "play all" and Instant Mix.

The code of this plugin was written by Claude (Anthropic), an AI model, and is provided as is.

## Features

| # | Feature | Where |
|---|---------|-------|
| 1 | Thumbs-down button next to the heart; click again to remove the dislike | Web client: song rows, album and playlist rows, now-playing bar and page |
| 2 | The same button in the header of an album page and an artist page | Web client: item details page of an album or artist (and of a song) |
| 3 | Context menu entry "Dislike" / "Remove dislike" (album: "Dislike album", artist: "Dislike artist") | Web client: menu of a song, an album card or page, an artist card or page |
| 4 | Shuffle never plays a disliked song, or a song of a disliked album or artist | Shuffle in a library, genre or playlist (every client that asks the server for a random order) |
| 5 | "Play all" leaves them out | Web client (client names are configurable, see Settings) |
| 6 | Instant Mix leaves them out | Every client |
| 7 | Disliking something that makes the playing song excluded skips to the next one (setting), also when the dislike comes from another tab or device | Web client (the tab that plays) |

Questions? See the [FAQ](docs/faq.md).

## How it behaves

- A dislike belongs to one user. Other users are not affected.
- A disliked song, album or artist stays visible in albums, playlists, search and lists, and it plays when you
  pick it yourself (click it, or play that one song).
- A dislike is Jellyfin's own per-user rating (`Likes = false`), written through the stock rating
  endpoints, on the song, the album or the artist item. The plugin has no storage of its own (it keeps a short-lived
  per-user list in memory); its only write is removing the opposite mark described below. Uninstalling it loses
  nothing.
- Favourite and dislike of an item exclude each other: disliking removes your favourite, marking a favourite
  (the heart, in any client or app) removes your dislike. An item that already has both marks keeps both until
  you click the heart or the thumb once; Jellyfin stores no time for either, so the newer one is not known.
- **Songs left out.** A song is left out of shuffle, play all and Instant Mix when
  - you disliked the song itself, or
  - you disliked its album, or an artist that counts for it, and the song has no heart from you.
  A song with a heart always plays, even when its album or artist is disliked; a heart on the album or the artist
  does not protect its songs, only a heart on the song itself does.
- **Which artist counts** (setting): the artist is the song's album artist (default and always), or the first-named
  artist of the song (default), or any artist on the song (including guests). With the default, disliking a guest
  does not remove another artist's song.
- **Playing a disliked album or artist on purpose.** Play, Shuffle or "Add to queue" on its own page, card or menu,
  and a click on one of its tracks, play it (setting, on by default), without the songs you disliked one by one.
  Shuffle over everything and Instant Mix still leave it out. With the setting off, only songs with a heart play.
- On the server, excluded songs are left out of item queries sorted by "Random" (every client), out of the
  web player's queue requests (play all), and are removed from Instant Mix results.
- A queue guard in the web client removes an excluded song from the queue when it would play next.
- If anything in the plugin's part of a request goes wrong, the error is logged and the request runs
  unfiltered, so the plugin cannot break playback.

## Settings

Dashboard → Plugins → Dislike. The switches are on by default.

| Setting | Meaning |
|---------|---------|
| Inject client script | Add the plugin's script to the web client |
| Filter random queries | Leave excluded songs out of queries sorted by "Random" |
| Filter queue queries | Leave excluded songs out of the web player's "play all" queue requests |
| Client names for the play all rule | Clients the previous switch applies to (default `Jellyfin Web`; empty means every client) |
| Filter Instant Mix | Remove excluded songs from Instant Mix |
| Dislikes of albums and artists take effect | Off: album and artist dislikes are ignored, and the web client shows no button or menu entry for them |
| Songs a disliked artist covers | Album artist; album artist or first-named artist (default); every song the artist appears on |
| A disliked album or artist plays when played on purpose | Play, Shuffle, "Add to queue" on its own page, card or menu, or a click on one of its tracks play it |
| Seconds the server remembers a user's dislikes | Longest age of the in-memory list (default 300; 0 reads on every request). Changes to ratings, favourites and the library are noticed at once |
| Extra songs to fetch, in percent of the requested number | Filtering: a shuffle or play-all request is answered by the server and the excluded songs are removed afterwards; this is the safety margin the plugin adds to the number it asks for (default 10) |
| Extra songs to fetch, at least | Songs added to that number (default 10) |
| Maximum number of fetches per request | When too few songs are left, the plugin fetches again, up to this many times in all (default 4) |
| Largest share of disliked songs the first fetch plans for (0 to 0.99) | Keeps the first fetch finite when almost the whole library is disliked (default 0.9) |
| Show buttons | Thumbs-down button next to the heart |
| Show menu entry | Context menu entry |
| Queue guard | Remove an excluded song from the queue when it would play next |
| Skip the current song on dislike | Disliking something that excludes the playing song skips it, also from another tab or device (not while paused) |

## Limits

- The web client loads at most 300 tracks per shuffle or play-all; that stays.
- Clients that load an album or playlist for display and build the queue themselves play excluded songs
  in that queue; their shuffle-all and Instant Mix are filtered. Album and artist dislikes can only be set in the
  web client.
- Artists are matched by name, like Jellyfin's own artist filter: artist items with the same name are one artist.
- A disliked song, or a song of a disliked album or artist, can stay visible in the queue until it is next;
  "Previous" can go back to one.
- A library view sorted by "Random" does not list excluded songs.
- Remote players are not guarded. With "repeat one", disliking the playing song does not skip it.
- An Instant Mix of full size can be shorter by the number of disliked songs it drew.
- There is no upper bound of excluded songs. A queue or shuffle can be shorter than requested when nearly everything
  in its scope is excluded (at most the maximum number of fetches is made). The total count of a filtered query can
  be too high, and a start index counts positions of the unfiltered list.
- The header button needs one extra request per details page.
- The list rows of the modern layout get no thumbs-down button; the context menu entry works there.
- Changes made in another tab of the same browser show up at once. Changes made in another browser or app show up
  through the server's live connection; without it, the web client re-reads the list when a view is shown, when the
  tab becomes visible and every 20 seconds (a tab that plays music also while it is hidden).
- Playing through a long shuffle, the phone-width layout and some combinations with other plugins were not
  tested; the full list of what was checked is in [docs/architecture.md](docs/architecture.md).

## Compatibility

Tested with Jellyfin **12.4.0** (server and web client). The plugin is maintained for the current Jellyfin
release only; older versions are not supported. A plugin build targets one Jellyfin version; see
[docs/update-jellyfin.md](docs/update-jellyfin.md) for building it against another one.

- It works next to other plugins that add scripts to the web client, tested together with
  [Playlist Toolkit](https://github.com/BriskWatchdogz1/jellyfin-plugin-playlist-toolkit). From Playlist Toolkit
  1.3.2.0 its smart shuffle leaves out the same songs; the two plugins do not depend on each other.
- The buttons, the menu entry and the queue guard exist in the web client (browser, and apps that show
  the web client). The server-side filters (shuffle, Instant Mix) work for every client.
- The plugin depends on some internals of Jellyfin and its web client; they are listed in
  [docs/architecture.md](docs/architecture.md). If one changes, a feature disappears and the stock client
  keeps working.

## Install

1. Download `dislike_<version>.zip` from the
   [releases](https://github.com/BriskWatchdogz1/jellyfin-plugin-dislike/releases) page.
2. Unpack it into the `plugins` folder of Jellyfin's data directory, so that the folder `Dislike_<version>/`
   with `Jellyfin.Plugin.Dislike.dll` and `meta.json` lies directly in `plugins`. With the linuxserver.io
   container image, that is `/config/data/plugins` inside the container. Give the folder the same owner
   as the other files there.
3. Restart Jellyfin. Dashboard → Plugins lists "Dislike" as active.
4. Reload the web client in the browser.

To update, remove the old `Dislike_…` folder, unpack the new one and restart; only one `Dislike_…` folder
may be in `plugins`. Settings are kept.

## Uninstall

Dashboard → Plugins → Dislike → Uninstall, then restart Jellyfin. The dislikes stay as ratings in
Jellyfin itself and have no effect without the plugin. If the web client no longer loads, moving the plugin
folder out of `plugins` and restarting has the same effect.

## Building

No .NET SDK is needed on the host; the build runs in the official SDK container (Docker).

```sh
./build.sh                          # unit tests, then dist/Dislike_<version>/ and dist/dislike_<version>.zip
JELLYFIN_VERSION=12.5.0 ./build.sh  # build against another Jellyfin version
./test-js.sh                        # tests of the web client functions (Node)
```

A local test server (Jellyfin in Docker, bound to `127.0.0.1:18097`) with generated music and test users:

```sh
./testserver/deploy.sh              # copy the build into the server, start it, set it up
python3 testserver/test_api.py      # end-to-end checks
```

The scripts refuse to run against any server that is not on `localhost`.

## Documentation

- [docs/faq.md](docs/faq.md): frequently asked questions for users
- [docs/architecture.md](docs/architecture.md): how it works, limits, what depends on Jellyfin internals, test results
- [docs/update-jellyfin.md](docs/update-jellyfin.md): procedure after a Jellyfin update
- [CONTRIBUTING.md](CONTRIBUTING.md): issues and pull requests
- [SECURITY.md](SECURITY.md): reporting a vulnerability

## Credits

**This is AI-written code, and that is not hidden here.** The plugin, the web client part, the test server,
the tests and this documentation were written by Claude (Anthropic), working from my requirements, my bug
reports and my judgement about what the plugin should do: I specified, tested and decided; Claude wrote.
If that is a dealbreaker for you, you know it before you clone rather than after.

Built on [Jellyfin](https://github.com/jellyfin/jellyfin) and its web client. This plugin is not affiliated
with or endorsed by the Jellyfin project.

## License

Copyright (C) 2026 BriskWatchdogz1.

GPL-3.0-or-later, see [LICENSE](LICENSE). The plugin links against Jellyfin, which is licensed under the
GPL. It comes without any warranty.
