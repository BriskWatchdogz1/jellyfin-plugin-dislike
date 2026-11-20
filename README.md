# Dislike for Jellyfin

A Jellyfin server plugin that gives every user a **per-user dislike for songs**: a thumbs-down button next to
the heart, and disliked songs stay out of shuffle, "play all" and Instant Mix.

The code of this plugin was written by Claude (Anthropic), an AI model, and is provided as is.

## Features

| # | Feature | Where |
|---|---------|-------|
| 1 | Thumbs-down button next to the heart; click again to remove the dislike | Web client: song rows, album and playlist rows, now-playing bar and page |
| 2 | Context menu entry "Dislike" / "Remove dislike" | Web client: menu of a song |
| 3 | Shuffle never plays a disliked song | Shuffle in a library, album, artist, genre or playlist (every client that asks the server for a random order) |
| 4 | "Play all" leaves disliked songs out | Web client (client names are configurable, see Settings) |
| 5 | Instant Mix leaves disliked songs out | Every client |
| 6 | Disliking the song that is playing skips to the next one (setting) | Web client |

## How it behaves

- A dislike belongs to one user. Other users are not affected.
- A disliked song stays visible in albums, playlists, search and lists, and it plays when you pick it
  yourself (click it, or play that one song).
- A dislike is Jellyfin's own per-user rating (`Likes = false`), written through the stock rating
  endpoints. The plugin has no storage of its own and never writes by itself; uninstalling it loses
  nothing. Favourite and dislike are independent.
- On the server, disliked songs are left out of item queries sorted by "Random" (every client), out of the
  web player's queue requests (play all), and are removed from Instant Mix results.
- A queue guard in the web client removes a disliked song from the queue when it would play next.
- If anything in the plugin's part of a request goes wrong, the error is logged and the request runs
  unfiltered, so the plugin cannot break playback.

## Settings

Dashboard → Plugins → Dislike. All switches are on by default.

| Setting | Meaning |
|---------|---------|
| Inject client script | Add the plugin's script to the web client |
| Filter random queries | Leave disliked songs out of queries sorted by "Random" |
| Filter queue queries | Leave disliked songs out of the web player's "play all" queue requests |
| Client names for the play all rule | Clients the previous switch applies to (default `Jellyfin Web`; empty means every client) |
| Filter Instant Mix | Remove disliked songs from Instant Mix |
| Maximum excluded items | Upper bound of disliked ids added to one query (default 5000) |
| Show buttons | Thumbs-down button next to the heart |
| Show menu entry | Context menu entry |
| Queue guard | Remove a disliked song from the queue when it would play next |
| Skip the current song on dislike | Disliking the playing song skips it |

## Limits

- The web client loads at most 300 tracks per shuffle or play-all; that stays.
- Clients that load an album or playlist for display and build the queue themselves play disliked songs
  in that queue; their shuffle-all and Instant Mix are filtered.
- A disliked song can stay visible in the queue until it is next; "Previous" can go back to one.
- A library view sorted by "Random" does not list disliked songs.
- Remote players are not guarded. With "repeat one", disliking the playing song does not skip it.
- An Instant Mix of full size can be shorter by the number of disliked songs it drew.
- With more dislikes than the maximum above, only that many are excluded per query.
- The list rows of the modern layout get no thumbs-down button; the context menu entry works there.
- Changes made in another browser show up after a short delay (the web client re-reads the list when a
  view is shown, when the tab becomes visible and every 20 seconds).
- Playing through a long shuffle, the phone-width layout and some combinations with other plugins were not
  tested; the full list of what was checked is in [docs/architecture.md](docs/architecture.md).

## Compatibility

Tested with Jellyfin **12.4.0** (server and web client). The plugin is maintained for the current Jellyfin
release only; older versions are not supported. A plugin build targets one Jellyfin version; see
[docs/update-jellyfin.md](docs/update-jellyfin.md) for building it against another one.

- It works next to other plugins that add scripts to the web client, tested together with
  [Playlist Toolkit](https://github.com/BriskWatchdogz1/jellyfin-plugin-playlist-toolkit).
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
