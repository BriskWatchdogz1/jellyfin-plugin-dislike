# Dislike: architecture

State: plugin 1.1.1.0, Jellyfin server and web client 12.4.0.

## Overview

```
browser (jellyfin-web)                      Jellyfin server
  index.html  <---------------------------- ScriptInjectionMiddleware (startup filter, adds one script tag)
  client.js: songs, albums, artists,   <--- DislikeController   GET /Dislike/ClientScript | Config | Items
             twins, protected ids           CachedDislikeStore --- per-user snapshot (memory) ---> UserDataDislikeStore
             header button, menu entry                              reads UserData, AncestorIds, ItemValuesMap, BaseItems
             queue guard (player object)    CacheInvalidator: UserDataSaved, ItemAdded/Updated/Removed drop snapshots
  toggle --> stock PUT/DELETE rating        DislikeQueryFilter (global MVC action filter)
                                                Items.GetItems / GetItemsByUserIdLegacy: removes excluded songs
                                                from the result (more rounds when too few are left)
                                                InstantMix.*: removes excluded songs from the result
```

One assembly, `Jellyfin.Plugin.Dislike.dll`; `client.js` is an embedded resource (no JavaScript build step).

## Rules

A song is **excluded** for a user when

- X1: the song itself is disliked, or
- X2: it has no heart of that user, and
  - X3: a `MusicAlbum` among its ancestors is disliked, or
  - X4: a disliked artist counts for it.

X1 wins over the heart (a song with both marks from before 1.0.1.0 stays excluded).

Which artist counts (X4), setting `ArtistDislikeScope`:

| Value | A disliked artist counts for a song when it is |
|-------|-------------------------------------------------|
| `AlbumArtist` | one of the song's album artists |
| `AlbumOrMainArtist` (default) | one of the album artists, or the first track artist (the main artist) |
| `AnyArtist` | one of the album artists or any track artist, guests included |

Matching is by clean name like the server's own artist filter, so it does not matter which of several
same-named artist items was rated. The main artist is the first entry of the `Artists` column.

X5, playing on purpose (setting `ExplicitPlayIgnoresAlbumArtistDislike`, default on): a request that names the
album or artist itself plays it. Play, Shuffle and "Add to queue" on its page, card or menu, and a click on a
track of the album, do not apply X3/X4 to that album's songs (respectively X4 to that artist). X1 still applies,
and on an artist page a disliked album of that artist stays out. Off: only songs with a heart play. Instant Mix
and shuffle over everything are filtered in both cases. Display requests, search, requests with `ids` and the
playlist endpoint are never filtered; album and artist items are never excluded themselves.

## Decisions

- D1: A dislike is Jellyfin's per-user rating (`Likes = false`, stored as `Rating = 1`), also on an album or
  artist item (D14). The plugin writes nothing except for decision D12; the web client uses the stock rating
  endpoints.
- D12: Favourite and dislike of an item exclude each other (owner decision). `ExclusivityFilter` (global MVC action
  filter) watches the stock actions that set a mark, on the new and the legacy routes: `MarkFavoriteItem[Legacy]`
  (heart: `POST /UserFavoriteItems/{id}`, `POST /Users/{u}/FavoriteItems/{id}`) removes the rating,
  `UpdateUserItemRating[Legacy]` with `likes=false` removes the favourite, and `UpdateItemUserData[Legacy]`
  (`POST /UserItems/{id}/UserData`) does either depending on its body (a body that sets both is left alone). The
  opposite mark is removed before the action runs, through `IUserDataManager`, so the action's own response is
  already consistent and every client is covered. Neither the filter nor `UserDataEditor` looks at the item type,
  so this holds for albums and artists as well (end-to-end check 15). Only the caller's own data; API keys and
  requests naming another user are left alone. Items that already have both marks stay as they are: `UserData`
  has no timestamp. The web client mirrors this at once: disliking sets the heart of that item to "not a
  favourite"; a click on a heart that makes a favourite drops the dislike from the page state and re-reads
  `/Dislike/Items` 1.5 seconds later. Not covered: a heart on a twin of a disliked artist does not remove the
  dislike on the rated item.
- D14: Album and artist dislikes are the stock rating on the album or artist item. No own storage, no write endpoint.
- D15: The server expands album and artist dislikes to song ids and removes them from the result of an item query
  and from the Instant Mix result (since 1.2.0.0, D24; before that the ids went into `excludeItemIds`), the same
  mechanism as for songs. The stock argument `excludeArtistIds` was rejected: it cannot express the heart exception, the main-artist rule or albums.
- D16: Songs of a disliked album are found through `AncestorIds`, not through `ParentId` or the album name. This
  matches the `AlbumId` of an item DTO, also for albums with disc folders.
- D17: Songs of a disliked artist are found through `ItemValuesMap` by clean name (type album artist, and track
  artist unless the scope is `AlbumArtist`); the main artist is decided in memory from the `Artists` column of the
  candidates, because the item values carry no order.
- D18: Per user a snapshot (song dislikes, songs per disliked album and artist, twins, protected songs) is kept in
  memory and thrown away on rating changes (`UserDataSaved` with reason `UpdateUserRating`, `UpdateUserData` or
  `Import` for a song, album or artist) and on library changes (`ItemAdded`, `ItemUpdated`, `ItemRemoved` of
  those types). `SnapshotCacheSeconds` is a maximum age. A snapshot built while a change happened is used for
  that request and not kept. Building one takes up to 6 queries; the web client reads the list every 20 seconds
  per tab that is visible or plays music.
- D19: The web client gets the small sets (song, album and artist ids, twins, protected ids), not the expanded
  song list, and decides per queue entry from the entry's own fields (`AlbumId`, `AlbumArtists`, `ArtistItems`,
  `Artists`).
- D20: X5 is a setting, so the owner can switch without a new build.
- D21 (replaced by D24 in 1.2.0.0): `MaxExcludedItems` was the upper bound of song ids put into `excludeItemIds`
  (default 5000, clamped to 30000). Measured on 40,061 songs: EF Core writes one parameter per id
  (`"b"."Id" NOT IN (@p1, ..., @pN)`), the cost grows faster than N (shuffle with total 0.25 s at 0, 1.15 s at 10,000,
  7.74 s at 30,000 excluded songs), and the bound left songs of a disliked artist playing.
- D22: The header button is added only on the item details page (songs, albums, artists). Album and artist
  cards and rows get no button, only the menu entry; a hover button on every album card invites accidental
  dislikes with a large effect.
- D24 (1.2.0.0): No excluded song id goes to the database any more; there is no upper bound. For a filtered `/Items`
  query (rules R1, R2; not when `includeItemTypes` or `mediaTypes` is set without audio) the filter asks the action
  for more than the requested `limit`, removes the excluded songs from the result with a hash set and cuts to the
  requested limit.
  - Round 1: `limit` = `ceil(L * (1 + FetchMarginPercent / 100) / (1 - p)) + FetchMarginMinimum`, `p` = excluded
    songs / songs in the library (the snapshot carries the count), capped at `MaxExpectedExcludedShare`. No limit
    asked: one round, nothing cut.
  - Done when enough songs are kept, or the round returned fewer items than it asked for (scope exhausted).
    Otherwise up to `MaxFetchRounds` rounds in all; further rounds call the same action method again through
    reflection on the controller (`ControllerActionDescriptor.MethodInfo`, arguments by parameter name from the
    request, a missing one with its default, `enableTotalRecordCount = false`, `Task` and `ActionResult<T>`
    unwrapped). Size of a further round: missing / observed share kept * (1 + margin) + minimum; nothing kept so
    far: twice the previous size. Random order: same `startIndex`, a fresh draw, duplicates dropped by id. Any other
    order: `startIndex` = start + items fetched so far.
  - `StartIndex` counts positions of the unfiltered list (the web client sends none with its queue and shuffle
    requests). `TotalRecordCount` (only when asked for): exact (`startIndex` + kept) when the scope was exhausted in
    a non-random order, otherwise the server's total minus the excluded songs seen, never below `startIndex` + the
    returned items; it can therefore be too high.
  - Fail open: an error before round 1 runs the action unchanged; an error in a further round returns what was
    kept; the result never contains an excluded song once round 1 was filtered. The response header
    `X-Dislike-Rounds` carries the number of rounds (for the measurements).
  - Consequences: a queue can come out shorter than requested when nearly everything in its scope is excluded (the
    rounds are capped); a long contiguous block of excluded songs at the start of an ordered list costs rounds
    (see P2). The settings `FetchMarginPercent` (10), `FetchMarginMinimum` (10), `MaxFetchRounds` (4),
    `MaxExpectedExcludedShare` (0.9) are clamped in code (0..1000, 0..10000, 1..10, 0..0.99). The Instant Mix filter
    removes every excluded song (already in memory). Alternatives rejected: raising the bound (measurement), stock
    `excludeArtistIds` (D15), one JSON parameter for EF Core collections (a global change of every server query).
- D23: Several artist items with one name: the server reports the other items as "twins" of the rated one, so
  buttons and the guard agree with the server's name matching.
- "Disliked" on the server: a `UserData` row of the user with a rating below `UserItemData.MinLikeValue`. (The
  stock filter `Filters=Dislikes` means "not liked" and also returns unrated items.)
- `/Items` is filtered after the action ran (D24). Never when `ids` or
  `searchTerm` is set. Rule R1: `SortBy` contains `Random` (every client). Rule R2: the queue signature of the web
  player (`Fields` contains `MediaSources`, `EnableTotalRecordCount=false`) from a configured client name
  (default `Jellyfin Web`).
- Instant Mix: every action of `InstantMixController` is filtered after the action; `limit` is cleared before
  and applied after filtering; a song seed stays first even if excluded.
- Fail open: any error in the plugin's part of a request is logged and the request runs unfiltered (an error in a further fetch round returns what was kept).
- Web client queue guard: `play()` of the player object is wrapped (several items and no start index: excluded
  audio entries are dropped, `ids` are never touched; a new queue clears the set of containers named on purpose and
  adds the album or artist the call names, and the common album of several items); `queue` and `queueNext` are
  wrapped only to add the container they name; on every `playbackstart` an excluded entry that would play next is
  removed from the queue, and the first start after a `play()` also treats the album shared by the whole queue
  as named on purpose. A song the user starts is the current entry and always plays. Disliking something that
  makes the playing song excluded moves on to the next entry (setting `SkipCurrentOnDislike`).
- D11 for dislikes from elsewhere (1.1.1.0): a dislike set in another tab or on another device reaches the playing
  tab through the `UserDataChanged` message (at once), a message from another tab of the same browser, or the next
  read of `/Dislike/Items` (every 20 seconds; a hidden tab keeps reading while it plays). Tabs of one browser tell
  each other: the script wraps the API client's `updateUserItemRating` and `clearUserItemRating` and posts on the
  `BroadcastChannel` `jellyfin-plugin-dislike`; the other tabs of that user read the list at once. Reason: on the
  test server the websocket message did not reach the playing tab when the dislike came from another tab (3 of 3
  runs), while a dislike from another device did arrive. The tab compares the state before and after the change: it skips the
  playing entry only when that entry is excluded now, was not before, and the change added a song, album or artist
  dislike (`core.excludedByChange`), and only while its own player plays (not paused; a paused player would start
  the next song). A dislike made with this plugin's button or menu in the same tab is already in the state before,
  so it skips once. The queue is cleaned first, so the skip lands on an entry that is not excluded. The skip waits
  1.5 seconds and happens only if the same queue entry still plays: Playlist Toolkit skips by itself after a dislike
  in its own table (in queues it started from a playlist), and a second `nextTrack()` would skip one more song.
  Measured on the test server (browser check below): another tab 2.0 to 2.6 seconds, another device 2.2 seconds with
  the websocket, up to about 20 seconds without it.
- Web client heart click: a click that makes a favourite is remembered (`favOverride`) until the next list from
  the server, so a favourite song of a disliked album plays at once.

## Server classes

| File | Job |
|------|-----|
| `Plugin.cs`, `PluginServiceRegistrator.cs` | plugin id, services, startup filter, MVC filters |
| `Configuration/PluginConfiguration.cs`, `configPage.html`, `ArtistDislikeScope.cs` | settings, their dashboard page, the scope enum and its parser |
| `Web/ScriptInjectionMiddleware.cs`, `ScriptInjectionStartupFilter.cs`, `ClientScript.cs` | script tag in `index.html` |
| `Api/DislikeController.cs`, `Api/Models.cs` | `ClientScript`, `Config`, `Items` (the caller's lists, 403 for API keys) |
| `Services/DislikeSnapshot.cs` | what a user disliked, in the small form the filter needs |
| `Services/ISnapshotReader.cs`, `UserDataDislikeStore.cs` | the read-only queries (no cache) |
| `Services/IDislikeStore.cs`, `CachedDislikeStore.cs`, `SnapshotCache.cs`, `CacheInvalidator.cs` | the per-user snapshot cache and its invalidation |
| `Services/IItemKindLookup.cs`, `LibraryItemKindLookup.cs` | tells whether an id is a music album |
| `Services/UserDataEditor.cs` | removes one mark through `IUserDataManager` (decision D12) |
| `Filtering/ItemsQueryFacts.cs`, `QueryClassifier.cs`, `InstantMixFilter.cs` | pure rules |
| `Filtering/RefillRunner.cs`, `RefillSettings.cs` | pure logic of the filter after the query (round sizes, stop, total) |
| `Filtering/ArtistRule.cs`, `ExplicitContainers.cs`, `ExclusionCalculator.cs` | pure rules X1 to X5 |
| `Filtering/DislikeQueryFilter.cs` | the MVC filter that applies them (thin glue: arguments, reflection call of further rounds) |
| `Filtering/ExclusivityRule.cs`, `ExclusivityFilter.cs` | favourite and dislike exclude each other (pure rule, MVC filter) |

`GET /Dislike/Items[?includeExcluded=true]` returns `ItemIds` (songs disliked one by one, complete), `AlbumIds`, `ArtistIds` (the rated items), `ArtistTwins` (`{Id, RatedId}`), `ProtectedIds`
(favourite songs that a disliked album or artist covers), only with the parameter `ExcludedIds` (every song a random
query leaves out, from `ExclusionCalculator` with no container named, complete), and `Truncated` (1.1.1.0: true when
a list was cut at `MaxExcludedItems`; since 1.2.0.0 there is no bound, the field stays for stable clients and is
always `false`). The plugin's web client never sets the parameter; other clients and the test scripts do.

This answer is a client interface and stays stable: field names in Pascal case, ids as 32 lower-case hexadecimal
characters without dashes (Jellyfin's JSON form for `Guid`; compare ids from other endpoints only after removing
dashes and lower-casing), the caller's own lists only, 403 for API keys, 401 without login. New fields may be added;
existing fields keep their name and meaning.

## Settings

| Setting | Default | Meaning |
|---------|---------|---------|
| `InjectClientScript` | on | add the script tag to `index.html` |
| `FilterRandomQueries` | on | rule R1 |
| `FilterQueueQueries` | on | rule R2 |
| `QueueQueryClients` | `Jellyfin Web` | client names for R2, empty = every client |
| `FilterInstantMix` | on | Instant Mix filter |
| `FetchMarginPercent` | 10 | percent more songs than requested that a filtered query fetches (0..1000) |
| `FetchMarginMinimum` | 10 | songs added to the number fetched (0..10000) |
| `MaxFetchRounds` | 4 | maximum fetch rounds of one filtered query (1..10) |
| `MaxExpectedExcludedShare` | 0.9 | largest share of excluded songs the first fetch plans for (0..0.99) |
| `DislikeAlbumsAndArtists` | on | album and artist dislikes take effect (off: ignored, no header button, no menu entry for them) |
| `ArtistDislikeScope` | `AlbumOrMainArtist` | which songs a disliked artist covers |
| `ExplicitPlayIgnoresAlbumArtistDislike` | on | X5: playing a disliked album or artist on purpose plays it |
| `SnapshotCacheSeconds` | 300 | maximum age of the per-user snapshot; 0 = read on every use |
| `ShowButtons` | on | thumbs-down next to the heart |
| `ShowMenuEntry` | on | context menu entry |
| `EnableQueueGuard` | on | queue guard |
| `SkipCurrentOnDislike` | on | disliking the playing song skips it |

## Requests of the web client and the rule that applies

| User action | Request (query part) | Rule |
|-------------|----------------------|------|
| Shuffle (library, genre, playlist) | `SortBy=Random` + common part | R1 |
| Shuffle on a disliked album or artist page | `SortBy=Random` + `ParentId=<album>` or `ArtistIds=<artist>` | R1; X5 applies |
| Play all (album, artist, genre, library, playlist) | queue signature, sorted by album/track | R2 |
| Play on a disliked album or artist page | queue signature + `ParentId` or `ArtistIds` | R2; X5 applies |
| Click a track of a disliked album | the list's display query with a start index, or `Ids=...` | none; the guard treats the album as named on purpose |
| Instant Mix | `GET /Items/{id}/InstantMix?Limit=200` | Instant Mix filter |
| Click a track in a list | `Ids=...` + common part, or the list's display query with a start index | none (explicit pick; the queue guard removes an excluded next entry) |
| Play one track | `GET /Items/{id}` | none |
| Album, playlist, search, display queries | no random order, no queue signature | none |

Common part: `Limit=300`, `Fields=Chapters,MediaSources,Trickplay`, `ExcludeLocationTypes=Virtual`,
`EnableTotalRecordCount=false`, `CollapseBoxSetItems=false`.

## Other clients and Playlist Toolkit

- Finamp and Wholphin (released versions) are not adapted. The server filters act there as far as they act today:
  shuffle-all, genre play and mixes of Finamp (R1) and Instant Mix of both apps leave out the songs of disliked albums
  and artists (with the heart exception). Finamp's album mix and artist mix name the container and therefore fall
  under X5. Lists that those apps load for display stay unfiltered. An album or artist can only be disliked in the
  web client.
- A Wholphin fork reads `GET /Dislike/Items?includeExcluded=true` as the user and skips excluded songs in its music
  queues with the same distinction as X5 (a song started on purpose plays; an album or artist started on purpose
  leaves out only the songs disliked one by one, `ItemIds`). It relies on the stable answer described under "Server
  classes".
- A fork of the Harmonie plugin (sound analysis, Instant Mix and generated playlists) applies rules X1 to X4 itself:
  it reads the same tables (`UserData`, `AncestorIds`, `ItemValuesMap`, `BaseItems`) with its own settings
  (dislikes on or off, albums and artists on or off, artist scope, cache seconds), so it works with or without this
  plugin. Excluded songs stay out of its Instant Mix and of the playlists it fills, and are not used as a starting
  song; a song the mix was asked for stays first, as here. It replaces the server's music manager behind the stock
  `InstantMix` actions, so this plugin's Instant Mix filter applies to its mixes as well.
- Playlist Toolkit: no dependency in either direction. Its automatic playlist "Dislikes" holds only songs disliked
  one by one (it reads song rows of `UserData`; end-to-end check 14c). Its smart shuffle (version 1.3.2.0 and
  later) reads the album and artist ratings itself and leaves out the same songs with the same rule (heart on the
  song protects; artist scope setting `SmartShuffleArtistDislikeScope`, default `AlbumOrMainArtist`); end-to-end
  check 14d. Older versions skip only songs disliked one by one; this plugin's queue guard then removes such a
  song when it is next.

## Limits

- The web client's limit of 300 tracks per shuffle or play-all stays.
- Guests: with the default scope a disliked guest artist does not remove the song.
- A heart on an album does not protect its songs from an artist dislike; only a heart on the song does.
- The header button needs one extra item request per details page (type lookup). In the modern layout's React rows
  nothing changes (menu entry only).
- Same-named artist items are one artist for the filter.
- A song of a disliked album or artist can be visible in a queue until it is next; "Previous" can go back to one.
- Clients that load an album or playlist for display and queue it themselves play excluded tracks in that queue;
  their shuffle-all and Instant Mix are filtered.
- A library view sorted by "Random" does not list excluded songs (side effect of rule R1).
- Remote players are not guarded. With `RepeatOne`, disliking the playing song does not skip it.
- A song disliked elsewhere while it is paused is not skipped; it plays on when resumed (the queue guard removes the
  excluded entries after it). From another device without a websocket message, the skip comes with the next read
  of the list, up to 20 seconds later.
- Instant Mix: a full-size mix can be shorter by the number of excluded tracks drawn; `TotalRecordCount` is the
  number of entries returned.
- No upper bound of excluded songs (D24). A queue or shuffle can be shorter than requested when nearly everything in
  its scope is excluded (at most `MaxFetchRounds` fetches). The `TotalRecordCount` of a filtered query can be too
  high. `StartIndex` counts positions of the unfiltered list.
- `MaxExcludedItems` (1.1.x) is gone; an old value in the stored settings is ignored.
- Client-side matching uses the queue entry's fields; an entry without `AlbumId` or artist items is not removed by
  the guard (the server filter still applied when the queue was built).
- During a library scan every request that needs the snapshot rebuilds it (up to 6 indexed queries).
- The modern layout's list rows (React) get no thumbs-down button; the context menu entry works there. Reason: the
  heart there is not an `emby-ratingbutton` element, so the anchor of the observer is missing.
- Live updates: the plugin listens to the web client's `UserDataChanged` messages and then re-reads the lists
  once 300 ms later (the message does not tell the item type). The websocket of the stock client was refused on
  the 12.4.0 test server (the stock client puts the token in `api_key`; the server answered "Token is required",
  while `ApiKey=` was accepted); with `EnableLegacyAuthorization` set to true in its `system.xml` the socket
  connects (the browser check below switches it for its websocket cases). Therefore the script also reads
  `/Dislike/Items` again when a view is shown, when the tab becomes visible and every 20 seconds (a tab that plays
  music also while it is hidden), and tabs of one browser tell each other about ratings at once (D11 from
  elsewhere, under Decisions).

## What depends on Jellyfin internals

Compile time (the build fails): `IPluginServiceRegistrator`, `IAuthorizationContext`, `AuthorizationInfo`,
`UserItemData.MinLikeValue`, `QueryResult<BaseItemDto>`, `ItemSortBy`, `ItemFields`,
`IUserManager.GetUserById`, `ILibraryManager.{GetItemById, ItemAdded, ItemUpdated, ItemRemoved}`,
`ItemChangeEventArgs.Item`, `IUserDataManager.{GetUserData, SaveUserData, UserDataSaved}`,
`UserDataSaveEventArgs.{UserId, Item, SaveReason}`, `UserDataSaveReason`, `UserItemData.{Rating, IsFavorite}`,
`MusicAlbum`, `MusicArtist`, `Audio`, `StringExtensions.GetCleanValue`, `JellyfinDbContext.{UserData, AncestorIds,
BaseItems, ItemValuesMap}`, `UserData.{UserId, ItemId, Rating, IsFavorite, Item}`, `AncestorId.{ItemId, ParentItemId,
Item}`, `ItemValueMap.{ItemId, Item, ItemValue}`, `ItemValue.{Type, CleanValue}`, `ItemValueType.{Artist,
AlbumArtist}`, `BaseItemEntity.{Id, Type, CleanName, Artists}`.

Run time on the server (end-to-end checks 5 to 10 and 16 to 22 fail): registrators run before the host is built;
global MVC filters from `Configure<MvcOptions>` apply to the server's controllers; controller and action names
`Items` (`GetItems`, `GetItemsByUserIdLegacy`) and `InstantMix`; action names `MarkFavoriteItem`,
`UpdateUserItemRating`, `UpdateItemUserData` (each also with the suffix `Legacy`; check 15); argument names
`userId`, `ids`, `searchTerm`, `sortBy`, `fields`, `enableTotalRecordCount`, `excludeItemIds`, `limit`, `itemId`,
`parentId`, `albumIds`, `artistIds`, `albumArtistIds`, `contributingArtistIds`, `includeItemTypes`, `mediaTypes`,
`startIndex`; the action methods of `Items` take `startIndex`, `limit` and `enableTotalRecordCount` and can be called
again with the same controller instance (D24); `limit` and `startIndex` apply in the database; the stored type names of songs, albums and artists; the ancestors of a song include its album; the artist
item values of songs and their clean values equal the artist item's `CleanName`; the `Artists` column is joined
with `|` in tag order; the rating endpoints accept album and artist ids; the events fire for ratings, favourites
and scans; `/web/` serves `index.html` with `</body>`.

Run time in the web client (a feature disappears silently, the stock client keeps working):

| Used | For |
|------|-----|
| Queue requests carry `Fields=...MediaSources...` and `EnableTotalRecordCount=false`; shuffles carry `SortBy=Random` | R2, R1 |
| `button[is="emby-ratingbutton"]` with `data-id`, `data-itemtype`; class `ratingbutton-icon-withrating` | song buttons |
| `.itemDetailPage`, `.mainDetailButtons`, the header heart `button[is="emby-ratingbutton"][data-id]`, class `hide`, inner markup `.detailButton-content` / `.detailButton-icon`; stock code addresses the heart by the class `btnUserRating` (the plugin's button does not carry it) | header button |
| `ApiClient.getItem(userId, id)` returning `Type` | kind lookup |
| `.actionSheet`, `.actionSheetMenuItem[data-id]`, the command ids of `isItemMenu`; callers of the item menu ignore a rejected command | menu entry |
| `.card[data-id][data-type]` with `MusicAlbum` / `MusicArtist`, `.listItem[data-id][data-type]`, `.nowPlayingBar`, `.nowPlayingPage` | menu target |
| `window.ApiClient`: `getCurrentUserId`, `getUrl`, `getJSON`, `getItem`, `updateUserItemRating`, `clearUserItemRating`; `window.Events`, message `UserDataChanged` | state and toggle |
| `window.webpackChunk`, the text `Remote players are disabled`, the player's `play`, `queue`, `queueNext`, `getPlaylist`, `getCurrentPlaylistIndex`, `removeFromPlaylist`, `nextTrack`, `getRepeatMode` | queue guard |
| the player's `isPlaying`, `paused`, `getCurrentPlayer().isLocalPlayer` | skip after a dislike from elsewhere, reads in a hidden tab |
| `ApiClient.updateUserItemRating` and `clearUserItemRating` (wrapped), `BroadcastChannel` | other tabs of the browser learn of a rating at once |
| Queue entries carry `AlbumId`, `Artists`, `ArtistItems[].{Name, Id}`, `AlbumArtists[].{Name, Id}` | guard |
| Play on a container passes one container item or one id to `play`, `queue`, `queueNext`; album requests use `ParentId`, artist requests `ArtistIds` | X5 |
| Icon class `material-icons thumb_down`; DOM event `viewshow` | icon, user change |

## Tests

Unit tests (`./build.sh`): 138 (classifier and facts, query filter with a fake action method and the real
reflection call of further rounds, round sizes, stop rules and totals of the filter after the query, Instant Mix
filter without bound, injection incl. nested injection with a second plugin, exclusion filter and rule, artist rule,
exclusion calculator, snapshot cache, cache invalidator relevance). Web client functions (`./test-js.sh`): 40.
End-to-end (`python3 testserver/test_api.py`): checks 1 to 15 for songs (15 is the exclusion, now also on an album and
an artist), 16 to 22 for albums and artists (lists, `Truncated` always false, album, artist scope, explicit play, cache
and library change, switch off, twins), 23 for 1.2.0.0 (150 disliked artists: shuffle `Limit=100` returns 100 songs
and none excluded, play all fills to the limit although the first 100 entries of the list are excluded, the order
equals the unfiltered list without the excluded songs); check 6 (paging) accepts a total that is too high; 191
assertions with Playlist Toolkit (checks 14, 14c, 14d). Run on 2026-12-18 against Jellyfin 12.4.0 with Playlist
Toolkit 1.8.0.1: all passed. Earlier, on 2026-11-30 (1.1.1.0): all passed in 5 of 6 runs; one run right after a fresh
start had 1 failed assertion (not identified), which did not come back in the other runs. Browser check of the skip after a dislike from elsewhere: `python3
testserver/browser/skip_check.py` (polling path) and `--websocket` (see its README and "Browser checks" below). Test data: `testserver/make_music.py` (`collab_set`: 13 songs with
guest artists, a compilation album and 2 albums of one artist name in 2 folders) and the library option
`UseCustomTagDelimiters` in `testserver/setup.py` (the tag `A;B` holds 2 artists).

### Measurement P2: filter after the query (1.2.0.0)

`testserver/perf_exclusion.py` (steps, runs, limits, layout in the environment, see its docstring) on a bulk library of
40,061 songs made with `BULK_TRACKS=40000 BULK_ARTISTS=2000 python3 testserver/make_music.py` (2,000 artists of 20
songs; Jellyfin 12.4.0 in the Docker test server). alice dislikes
every k-th bulk artist (layout `spread`), 5 runs per cell after one warm-up request, shown as median / maximum in
seconds. Shuffle: `/Items?IncludeItemTypes=Audio&Recursive=true&SortBy=Random&Limit=100` with total. Play all: the
web client's queue request (`Limit=300`, `Fields` with `MediaSources`, no total, `SortBy=Album,ParentIndexNumber,
IndexNumber,SortName`, client `Jellyfin Web`) over all songs (no `ParentId`: the library scan of the 40,000-song
library did not finish: it stood at 76 % after about 40 minutes of scanning and was cancelled, and a `ParentId`
query over the library found only 28,970 of the 40,061 songs). Old = commit 2dfffe0 (plugin 1.1.1.0, `MaxExcludedItems` 30000); new = 1.2.0.0; the same
library and database for both. In every cell no excluded song was returned and the full limit came back.

| Excluded songs (artists) | Shuffle old | Shuffle new | Rounds new (median / max) | Play all old | Play all new | Rounds new |
|--------------------------|-------------|-------------|---------------------------|--------------|--------------|------------|
| 0 | 0.28 / 0.34 | 0.29 / 0.30 | 0 / 0 | 0.42 / 0.44 | 0.47 / 0.48 | 0 / 0 |
| 10,000 (500) | 1.07 / 1.10 | 0.30 / 0.31 | 1 / 1 | 0.88 / 0.89 | 0.54 / 0.55 | 1 / 1 |
| 16,000 (800) | 2.18 / 2.23 | 0.34 / 0.35 | 1 / 1 | 1.55 / 1.56 | 0.66 / 0.67 | 1 / 1 |
| 30,000 (1,500) | 6.58 / 6.71 | 0.43 / 0.57 | 1 / 2 | 4.19 / 4.47 | 1.15 / 1.61 | 1 / 1 |

Target of the plan (new build within 0.2 s of its own 0-excluded median): met at 10,000 (shuffle +0.01 s, play all
+0.07 s) and at 16,000 (+0.05 s, +0.19 s); at 30,000 (75 % of the library excluded) met for the shuffle (+0.14 s) and
missed for play all (+0.68 s). Cause: the first fetch asks for `300 * 1.1 / (1 - 0.75) + 10` = about 1,330 songs and
the server builds a DTO with media sources for each of them, so the cost follows the number of songs fetched, not
the number of excluded ones; the rounds only add when the estimate is too small. Not part of the old build's numbers:
it stayed correct only while the ids fitted (`MaxExcludedItems` 30000 held all 30,000 here). A first run of the same
measurement (with `ParentId` on the library) gave the same picture; between two runs the old build's 30,000 cells
differed by 2 s (shuffle 4.54 and 6.58 s), the new build's by 0.1 s.

Cold path (a rating change throws the snapshot away; time of the next shuffle, and of
`GET /Dislike/Items?includeExcluded=true` right after a change; 5 runs, median / maximum):

| Excluded songs | Shuffle after a change, old | Shuffle after a change, new | `/Dislike/Items?includeExcluded=true` cold, old | same, new |
|----------------|-----------------------------|-----------------------------|-------------------------------------------------|-----------|
| 16,000 | 2.84 / 2.99 | 1.00 / 1.04 | 0.67 / 0.73 | 0.70 / 0.71 |
| 30,000 | 7.83 / 8.23 | 1.43 / 1.46 | 1.05 / 1.11 | 1.02 / 1.04 |

The snapshot rebuild (6 queries and, new, one count of the songs in the library) costs about 0.55 s at 16,000 and
about 1.0 s at 30,000 excluded songs, the same as in the old build; the new build's warm shuffle then adds 0.05 to
0.14 s. A user who dislikes often pays this once after each change.

Layout `block` (the first 500 and 1,500 artists, so a block of excluded songs sits at one end of the sorted list),
same setup: new shuffle 0.30 / 0.31 s and 0.91 / 1.08 s, new play all 0.57 / 0.60 s and 2.36 / 2.73 s (1 round);
old shuffle 1.17 s and 8.08 s, old play all 0.97 s and 5.05 s. Without `ParentId` the block cost no extra round. In the first run of this measurement (play all with `ParentId` on the library, the 76 % scan state
above), a block of 10,000 and of 16,000 excluded songs at the start of the ordered list cost the new build 4.94 s
and 6.10 s (2 rounds) against 0.89 s and 1.71 s for the old one: a long block of
excluded songs at the start of an ordered list is the weak case of the filter after the query (the first rounds
fetch only excluded songs, and the rounds are capped, so a block larger than the rounds reach leaves the queue
short). A shuffle (random order) does not have this case. It is not known how often a real list looks like this;
excluded artists are usually spread over an album-sorted list.

Not measured: a library of 125,000 songs with 50,000 excluded (BULK_TRACKS=125000, BULK_ARTISTS=6250). Reason: the
library scan of 40,000 songs already did not finish (76 % after about 40 minutes), so a scan of 125,000 would be
expected to take hours (not tried); the songs and their tags were readable after about 6 minutes, but the links to the
library that a `ParentId` query needs were not complete. The cold and warm cost at 30,000 of 40,000 excluded songs (75 %) is the nearest
measured case to 40 % of 125,000; the per-song cost of the snapshot and of the fetch grows with the library.

### Measurement P1: large exclusion lists (about 1.1.x)

Measured with 1.1.x and `excludeItemIds` (superseded by D24 and P2). The script of that time was `perf_exclusion.py` on a library of 6,061 songs (`BULK_TRACKS=6000`, 300 bulk artists, 20 songs each),
`MaxExcludedItems` 10000, user disliking 50, 150 and 280 artists; per step a random query with `Limit=100` on both
routes (3 times each), a library "play all" request of the web client and an Instant Mix:

| Disliked artists | Excluded song ids | Slowest request | Result |
|------------------|-------------------|-----------------|--------|
| 50 | 1,000 | 0.39 s | all status 200, no excluded song returned |
| 150 | 3,000 | 0.35 s | all status 200, no excluded song returned |
| 280 | 5,600 | 0.48 s | all status 200, no excluded song returned |

All steps passed (every status 200, every request under 5 seconds), so the default of `MaxExcludedItems` stays
5000; the clamp stays 30000. Sizes above 5,600 ids were not measured; do not raise the clamp without a new
measurement.

### Browser checks

Results of the browser checks on 2026-11-20 (jellyfin-web 12.4.0, plugin 1.1.0.0, test server). The browser ran
muted at system level; before every playback the page's media elements were forced to volume 0 and muted, and after
every start `pactl list sink-inputs` showed no unmuted browser stream; playback was paused after each check.

| Check | Result |
|-------|--------|
| A1 album page: thumbs-down in the header next to the heart; state active for a disliked album, click removes it, click sets it (server list agrees each time), state survives a reload; no console error when opening other detail pages | passed |
| A2 artist page: button of kind artist, title "Remove artist dislike", state agrees with the server list | passed (state; the toggle itself ran on albums and through the menu entry) |
| A3 song details page: button of kind song, same state as the song | passed |
| A4 exclusion on an album page: thumb then heart: thumb off, heart on; heart then thumb: heart off, thumb on; server agrees | passed (album; the artist route is covered by end-to-end check 15) |
| A5 card menus in the album, artist and song lists: "Dislike album", "Dislike artist", "Remove dislike" (disliked song); the playlist card has no entry (a first run showed "Dislike" on it; fixed, run again) | passed |
| A6 menu button in the header of an album and an artist page: "Dislike album" and "Remove artist dislike"; the entry sets the rating | passed |
| A7 `DislikeAlbumsAndArtists` off: no header button and no menu entry for an album; the song page keeps its button | passed |
| A8 shuffle over the library (3 runs): 300 entries, none excluded; the hearted track of the disliked album appeared in 1 of 3 | passed |
| A9 Play and Shuffle on the disliked album page: queue of its 4 songs | passed |
| A10 click track 1 of the disliked album: all 4 stay in the queue when track 2 and 3 start | passed |
| A11 `ExplicitPlayIgnoresAlbumArtistDislike` off: Play on the disliked album queues only the hearted track; a click on track 1 queues all, the unhearted ones leave when next | passed |
| A12 Play on the disliked artist's page (default scope): 6 songs (W1 W2 L2 L3 M1 M2); Play on another artist's page: L1 L2 L4 M2 (L3 missing: the disliked artist is its main artist); Shuffle on the disliked artist's page: the same 6 | passed |
| A13 click the first track of a playlist after disliking the album of a later track: the track is in the queue at first and leaves when it is next; the hearted track stays | passed |
| A14 Instant Mix of a song: 140 entries, none excluded | passed |
| A15 during a library shuffle, dislike the album of the playing song on its page: playback moved on | passed |
| A16 both plugins installed: no console error from either script; the Toolkit playlist "Dislikes" lists only the 28 songs disliked one by one (album and artist dislikes not in it); the smart shuffle part is covered by end-to-end check 14d | passed (playing through a smart shuffle in the browser not done) |
| A17 settings page: scope, cache seconds and both new checkboxes load, save and reload; defaults restored | passed |
| Phone width layout, modern-layout rows, TV layout | not run |

Skip after a dislike from elsewhere (1.1.1.0), 2026-11-30, `testserver/browser/skip_check.py`: headless LibreWolf 161
over WebDriver BiDi, test server with Playlist Toolkit 1.8.0.1, test songs slowed to a tenth of their speed, the
browser started without a sound server (no audio stream at all). Times from the dislike to the song change; every
skip happened clearly before the end of the song (server log "stopped playback ... at" 360 to 480 ms of 5 s).

| Case | Expected | Result |
|------|----------|--------|
| P1 dislike clicked in tab B, playing tab A hidden | skip | passed, 2.6 s |
| P2 dislike from another device (API), tab A visible, no websocket | skip | passed, 14.3 s (next 20-second read) |
| P3 another song disliked | no skip for 30 s | passed |
| P4 playing song disliked while paused | no skip, stays paused for 30 s | passed |
| P5 album of the playing song disliked, queue from a playlist of 2 albums | skip, later songs of the album leave the queue | passed, 14.3 s |
| P6 as P5, the playing song has a heart | no skip for 30 s | passed |
| P7 thumbs-down in the playing tab's now-playing bar | exactly one skip | passed, 0.2 s, no second change in 30 s |
| TK Playlist Toolkit's table thumb in the playing tab, queue from the Toolkit's Play button | exactly one skip | passed, 0.2 s, no second change in 8 s |
| W1 to W4 and TK with the websocket (`EnableLegacyAuthorization` true) | as P2, P1, P7, P3, TK | passed: W1 2.2 s, W2 2.6 s and 2.0 s, W3 0.2 s, W4 no skip, TK one skip |

Before the tab message existed, W2 passed only through the 20-second read (7.5 s in 3 of 3 runs): the websocket
message for a dislike from another tab did not reach the playing tab. Not run: album or artist dislike clicked in
another tab, repeat modes.
