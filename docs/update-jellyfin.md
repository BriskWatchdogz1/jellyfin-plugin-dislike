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
   next track leaves the queue, disliking the playing track skips it.
6. If everything works: set `JellyfinVersion` in `Directory.Build.props` to the new version.

## Where to look when something changed

Web client (`jellyfin-web`, tag of the version): `src/components/playback/playbackmanager.js`
(`getItemsForPlayback`, `translateItemsForPlayback`), `src/elements/emby-ratingbutton/`,
`src/components/actionSheet/`, `src/components/itemContextMenu.js`. Server (`jellyfin`):
`Jellyfin.Api/Controllers/ItemsController.cs`, `InstantMixController.cs`, `UserLibraryController.cs`, the
`UserData` entity.
