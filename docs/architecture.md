# Dislike: architecture

State: plugin 1.0.0.0, Jellyfin server and web client 12.4.0.

## Overview

```
browser (jellyfin-web)                      Jellyfin server
  index.html  <---------------------------- ScriptInjectionMiddleware (startup filter, adds one script tag)
  client.js: state set of disliked ids <--- DislikeController   GET /Dislike/ClientScript | Config | Items
             buttons, menu entry            DislikeStore  --- read only ---> UserData table (Rating)
             queue guard (player object)    DislikeQueryFilter (global MVC action filter)
  toggle --> stock PUT/DELETE rating            Items.GetItems / GetItemsByUserIdLegacy: adds excludeItemIds
                                                InstantMix.*: removes disliked songs from the result
```

One assembly, `Jellyfin.Plugin.Dislike.dll`; `client.js` is an embedded resource (no JavaScript build step).

## Decisions

- A dislike is Jellyfin's per-user rating (`Likes = false`, stored as `Rating = 1`). The plugin writes nothing
  itself; the web client uses the stock rating endpoints. Favourite and dislike are independent.
- "Disliked" on the server: a `UserData` row of the user with a rating below `UserItemData.MinLikeValue` on a
  song. Read with one query per use through `IDbContextFactory<JellyfinDbContext>`, no cache.
  (The stock filter `Filters=Dislikes` means "not liked" and also returns unrated items.)
- `/Items` is filtered by adding the disliked ids to `excludeItemIds` before the action runs, so paging and
  `TotalRecordCount` stay exact. Never when `ids` or `searchTerm` is set. Rule R1: `SortBy` contains `Random`
  (every client). Rule R2: the queue signature of the web player (`Fields` contains `MediaSources`,
  `EnableTotalRecordCount=false`) from a configured client name (default `Jellyfin Web`).
- Instant Mix: every action of `InstantMixController` is filtered after the action; `limit` is cleared before
  and applied after filtering; a song seed stays first even if disliked.
- Fail open: any error in the plugin's part of a request is logged and the request runs unfiltered.
- Web client queue guard: `play()` of the player object is wrapped (several items and no start index: disliked
  audio entries are dropped, `ids` are never touched); on every `playbackstart` a disliked entry that would
  play next is removed from the queue. A song the user starts is the current entry and always plays.
  Disliking the playing song skips to the next one (setting).

## Server classes

| File | Job |
|------|-----|
| `Plugin.cs`, `PluginServiceRegistrator.cs` | plugin id, services, startup filter, MVC filter |
| `Configuration/PluginConfiguration.cs`, `configPage.html` | settings and their dashboard page |
| `Web/ScriptInjectionMiddleware.cs`, `ScriptInjectionStartupFilter.cs`, `ClientScript.cs` | script tag in `index.html` |
| `Api/DislikeController.cs`, `Api/Models.cs` | `ClientScript`, `Config`, `Items` (the caller's disliked ids; 403 for API keys) |
| `Services/UserDataDislikeStore.cs` | the read-only query |
| `Filtering/ItemsQueryFacts.cs`, `QueryClassifier.cs`, `ExcludeList.cs`, `InstantMixFilter.cs` | pure rules |
| `Filtering/DislikeQueryFilter.cs` | the MVC filter that applies them |

## Settings

| Setting | Default | Meaning |
|---------|---------|---------|
| `InjectClientScript` | on | add the script tag to `index.html` |
| `FilterRandomQueries` | on | rule R1 |
| `FilterQueueQueries` | on | rule R2 |
| `QueueQueryClients` | `Jellyfin Web` | client names for R2, empty = every client |
| `FilterInstantMix` | on | Instant Mix filter |
| `MaxExcludedItems` | 5000 | upper bound of ids added to one query |
| `ShowButtons` | on | thumbs-down next to the heart |
| `ShowMenuEntry` | on | context menu entry |
| `EnableQueueGuard` | on | queue guard |
| `SkipCurrentOnDislike` | on | disliking the playing song skips it |

## Requests of the web client and the rule that applies

| User action | Request (query part) | Rule |
|-------------|----------------------|------|
| Shuffle (library, album, artist, genre, playlist) | `SortBy=Random` + common part | R1 |
| Play all (album, artist, genre, library, playlist) | queue signature, sorted by album/track | R2 |
| Instant Mix | `GET /Items/{id}/InstantMix?Limit=200` | Instant Mix filter |
| Click a track in a list | `Ids=...` + common part, or the list's display query with a start index | none (explicit pick; the queue guard removes a disliked next entry) |
| Play one track | `GET /Items/{id}` | none |
| Album, playlist, search, display queries | no random order, no queue signature | none |

Common part: `Limit=300`, `Fields=Chapters,MediaSources,Trickplay`, `ExcludeLocationTypes=Virtual`,
`EnableTotalRecordCount=false`, `CollapseBoxSetItems=false`.

## Limits

- The web client's limit of 300 tracks per shuffle or play-all stays.
- Clients that load an album or playlist for display and queue it themselves play disliked tracks in that
  queue; their shuffle-all and Instant Mix are filtered.
- A disliked track can stay visible in the queue until it is next; "Previous" can go back to one.
- A library view sorted by "Random" does not list disliked songs (side effect of rule R1).
- Remote players are not guarded. With `RepeatOne`, disliking the playing song does not skip it.
- Instant Mix: a full-size mix can be shorter by the number of disliked tracks drawn; `TotalRecordCount` is the
  number of entries returned.
- More than `MaxExcludedItems` dislikes of one user: only that many are excluded per query.
- The modern layout's list rows (React) get no thumbs-down button; the context menu entry works there.
  Reason: the heart there is not an `emby-ratingbutton` element, so the anchor of the observer is missing.
  The planned optional setting for it was not built.
- Live updates: the plugin listens to the web client's `UserDataChanged` messages. The websocket of the stock
  client was refused on the 12.4.0 test server (the stock client puts the token in `api_key`; the server
  answered "Token is required", while `ApiKey=` was accepted). Therefore the script also reads
  `/Dislike/Items` again when a view is shown, when the tab becomes visible and every 20 seconds.

## What depends on Jellyfin internals

Compile time (the build fails): `IPluginServiceRegistrator`, `IAuthorizationContext`, `AuthorizationInfo`,
`UserItemData.MinLikeValue`, `QueryResult<BaseItemDto>`, `ItemSortBy`, `ItemFields`,
`JellyfinDbContext.UserData`, `UserData.{UserId, ItemId, Rating, Item}`, `BaseItemEntity.Type`.

Run time on the server (end-to-end checks 5 to 10 fail): registrators run before the host is built; global MVC
filters from `Configure<MvcOptions>` apply to the server's controllers; controller and action names `Items`
(`GetItems`, `GetItemsByUserIdLegacy`) and `InstantMix`; argument names `userId`, `ids`, `searchTerm`, `sortBy`,
`fields`, `enableTotalRecordCount`, `excludeItemIds`, `limit`, `itemId`; `excludeItemIds` applies before paging;
the stored type name of songs; `/web/` serves `index.html` with `</body>`.

Run time in the web client (a feature disappears silently, the stock client keeps working):

| Used | For |
|------|-----|
| Queue requests carry `Fields=...MediaSources...` and `EnableTotalRecordCount=false`; shuffles carry `SortBy=Random` | R2, R1 |
| `button[is="emby-ratingbutton"]` with `data-id`, `data-itemtype`; class `ratingbutton-icon-withrating` | buttons |
| `.actionSheet`, `.actionSheetMenuItem[data-id]`, the command ids of `isItemMenu`; callers of the item menu ignore a rejected command | menu entry |
| `.listItem[data-id][data-type]`, `.nowPlayingBar`, `.nowPlayingPage` | menu target |
| `window.ApiClient`: `getCurrentUserId`, `getUrl`, `getJSON`, `updateUserItemRating`, `clearUserItemRating`; `window.Events`, message `UserDataChanged` | state and toggle |
| `window.webpackChunk`, the text `Remote players are disabled`, the player's `play`, `queue`, `queueNext`, `getPlaylist`, `getCurrentPlaylistIndex`, `removeFromPlaylist`, `nextTrack`, `getRepeatMode` | queue guard |
| Icon class `material-icons thumb_down`; DOM event `viewshow` | icon, user change |

## Tests

Unit tests (`./build.sh`): 48 (classifier, query filter with fakes, Instant Mix filter, injection incl. nested
injection with a second plugin). Web client functions (`./test-js.sh`): 15. End-to-end (`python3
testserver/test_api.py`, checks 1 to 14 of the plan): 75 assertions, 14 of them with a second plugin installed
(Playlist Toolkit). Results of the browser checks on 2026-11-20 (jellyfin-web 12.4.0, test server):

| Check | Result |
|-------|--------|
| B1 button next to the heart, toggle writes/clears the rating, icon class `thumb_down` renders | passed |
| B3 album and playlist rows have the button, state survives a reload | passed |
| B4 change made elsewhere shows up without reload (through the periodic read, see Limits) | passed |
| B5 menu entry on an album track row ("Remove dislike" for a disliked track, sheet closes, no console error) | passed |
| B7 shuffle of a 400-track playlist with 20 disliked tracks: queue of 300, none disliked | passed |
| B8 play on an album with 3 of 4 tracks disliked: queue of 1 | passed |
| B10 click the first track of an album whose track 3 is disliked: track 3 is in the queue at first and leaves it when track 2 starts | passed |
| B2 now-playing page shows the button (title area and queue rows), same state as the bar | passed |
| B6 menus of an album, an artist and a playlist have no dislike entry (the sort menu is covered by the `isItemMenu` unit test only) | passed |
| B9 Instant Mix from a song row: queue of 15 entries, none disliked | passed |
| B11 disliking the playing song: playback moves on with the setting on, stays with it off | passed |
| C1 no console error from either script (both plugins installed) on load, on a playlist page, during playback | passed |
| C2 smart shuffle of a 400-song playlist with 20 disliked songs: toast reports 380 queued, no disliked song in the queue snapshot, Playlist Toolkit table visible | passed (first 140 entries; playing through 30 tracks not done) |
| B12 phone width (the window could not be resized in the test tooling), C3 endless mode, C4 play from here on a disliked row, C5 duplicate warning | not run |

Browser checks ran with the browser muted at system level and the player volume set to 0 in the page.
The server part of C2 (smart shuffle with Playlist Toolkit) is covered by end-to-end check 14.
