# After a Jellyfin update

A plugin build targets one Jellyfin version (`JellyfinVersion` in `Directory.Build.props`, written into
`targetAbi` in `meta.json`).

## What can happen after an update

- **Plugin not loaded:** Jellyfin marks a plugin it cannot load or whose services fail to register as
  "Malfunctioned" or "NotSupported" and starts without it.
- **Filter silently not applied:** the server-side rules rely on the names of the server's item and
  Instant Mix actions and their arguments. If one of them changes, requests run unfiltered (the plugin
  fails open); disliked songs then play in shuffle again. The end-to-end checks 5 to 10 catch this.
- **A web feature missing:** if the web client changed, single additions (button, menu entry, queue guard)
  are missing; Jellyfin's own interface keeps working. The places the script relies on are listed in
  [architecture.md](architecture.md), section "What depends on Jellyfin internals".

## Procedure

1. Read the new server version and look at the plugin's status in Dashboard → Plugins.
2. Build against the new version (example 12.5.0; it must exist as NuGet package `Jellyfin.Controller`):

   ```sh
   JELLYFIN_VERSION=12.5.0 ./build.sh
   ```

3. Set up the test server with the same version:

   ```sh
   JELLYFIN_IMAGE=lscr.io/linuxserver/jellyfin:version-12.5ubu2604 ./testserver/reset.sh
   ```

4. Run the end-to-end checks and the web client unit tests (expected: all passed):

   ```sh
   python3 testserver/test_api.py
   ./test-js.sh
   ```

5. Check the web part in the browser on the test server (`http://localhost:18097`, demo data with
   `python3 testserver/seed_demo.py`) with the tab muted (the test tracks are beeps): thumbs-down buttons
   next to the heart, menu entry on a song row, shuffle and play all without disliked songs, a disliked
   next track leaves the queue, disliking the playing track skips it. The skip after a dislike from another tab or
   device has its own check, `python3 testserver/browser/skip_check.py` (headless LibreWolf or Firefox, no sound;
   see `testserver/browser/README.md`).
6. If everything works: set `JellyfinVersion` in `Directory.Build.props` to the new version.

## Where to look when something changed

Web client (`jellyfin-web`, tag of the version): `src/components/playback/playbackmanager.js`
(`getItemsForPlayback`, `translateItemsForPlayback`), `src/elements/emby-ratingbutton/`,
`src/components/actionSheet/`, `src/components/itemContextMenu.js`. Server (`jellyfin`):
`Jellyfin.Api/Controllers/ItemsController.cs`, `InstantMixController.cs`, `UserLibraryController.cs`, the
`UserData` entity.

## Added in 1.1.0.0 (albums and artists)

Server internals that the album and artist dislikes rely on (end-to-end checks 16 to 22 fail when one changes):
the stored type names of albums and artists; the table `AncestorIds` (a song's ancestors include its album); the
tables `ItemValuesMap` and `ItemValues` (artist and album artist values and their clean values equal the artist
item's `CleanName`); the `Artists` column of `BaseItems` joined with `|` in tag order; the rating endpoints accepting
album and artist ids; the argument names `parentId`, `albumIds`, `artistIds`, `albumArtistIds`,
`contributingArtistIds`; the events `IUserDataManager.UserDataSaved` and `ILibraryManager.ItemAdded` / `ItemUpdated`
/ `ItemRemoved`. Web client: the item details page (`.itemDetailPage .mainDetailButtons` and its heart),
`ApiClient.getItem`, `.card[data-type]`, the fields `AlbumId`, `ArtistItems`, `AlbumArtists` of queue entries, and
the shape of `play`, `queue` and `queueNext` calls on a container. The full list is in
[architecture.md](architecture.md), section "What depends on Jellyfin internals". Browser checks A1 to A17 of the
architecture document are the ones to repeat after an update.
