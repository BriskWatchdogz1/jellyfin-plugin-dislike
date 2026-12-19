# Dislike — Frequently asked questions

State: plugin 1.2.0.0, Jellyfin 12.4.0. Button and menu names are those of the English web client; the plugin's own
labels follow the browser language (English or German). The feature list is in the [README](../README.md), the
technical background in [architecture.md](architecture.md).

## Using it

### How do I dislike a song, an album or an artist?

- **Song:** click the thumbs-down button next to the heart (song rows, album and playlist rows, the now-playing bar
  and page, the details page of a song), or open the song's `…` menu and choose **Dislike**.
- **Album:** open the album page and click the thumbs-down button in the header next to the heart, or use the `…`
  menu of the album (card or page) → **Dislike album**.
- **Artist:** the same on the artist page, or `…` → **Dislike artist**.

Click again (or choose **Remove dislike**, **Remove album dislike**, **Remove artist dislike**) to take it back. A
dislike belongs to you; other users are not affected.

Albums and artists can only be disliked in the web client. The list rows of the modern layout have no thumbs-down
button; the `…` menu entry works there.

### What does a dislike do?

Disliked music stays out of three things:

- **Shuffle** in a library, genre or playlist (every client that asks the server for a random order).
- **Play all** in the web client (a queue started from a library, genre, artist, album or playlist).
- **Instant Mix** (every client).

It stays visible in albums, playlists, search and lists, and it plays when you pick it yourself (click the song, or
play that one song).

### What is the difference between disliking a song, an album and an artist?

- A **song** dislike leaves out that song.
- An **album** dislike leaves out every song of the album.
- An **artist** dislike leaves out the songs that artist counts for. By default that is the songs where the artist is
  the album artist or the first-named artist; a guest on a song does not remove it. An administrator can change this
  (see below).

A song with a **heart** from you is the exception: it still plays when its album or artist is disliked. A heart on
the album or the artist does not protect its songs, only a heart on the song itself does. A song you disliked
yourself is left out even if it also has a heart.

### Why did my heart disappear when I clicked the thumb (and the other way round)?

Heart and dislike of one item exclude each other. Disliking removes your heart on it; marking it as a favourite
(the heart, in any client or app) removes your dislike. An item that already has both marks keeps both until you
click the heart or the thumb once, because Jellyfin stores no time for either.

### How do I play a disliked album or artist on purpose?

Open its page and press **Play**, **Shuffle** or **Add to queue** (also from its card or `…` menu), or click one of
its tracks. It plays, without the songs you disliked one by one. Shuffle over everything and Instant Mix still leave
it out. If an administrator switched this off, only songs with a heart play.

### What happens when I dislike the song that is playing?

The player skips to the next song. If you dislike an album or artist that covers the playing song, it skips as well.
This is a setting; an administrator can switch it off. It does not apply to "repeat one" or to remote players.

From 1.1.1.0 this also works when you dislike the song somewhere else: in another browser tab, in another browser or
on another device. The browser tab that plays the song skips it as soon as it learns of the change: after about 2
seconds, at the latest after about 20 seconds when the server's live message does not reach it. A paused song is not skipped (the player would
otherwise start the next one); it plays on when you resume it.

### Can I still find a disliked song?

Yes. Disliked songs, albums and artists are not hidden in lists or search. Only a library view sorted by "Random"
does not list excluded songs.

## Other apps

### Does it work in Finamp, Wholphin and other apps?

It depends on how the app builds its queue.

- **Filters on the server work for every app:** a shuffle over everything (anything that asks the server for a random
  order) and Instant Mix leave out disliked songs, including the songs of disliked albums and artists (with the heart
  exception).
- **Queues an app builds itself are not filtered:** an app that loads an album or playlist for display and queues it
  itself plays the disliked songs in that queue. The same holds for a "play all" in an app whose client name is not
  in the administrator's list (see below).
- **Buttons and the queue guard exist only in the web client** (a browser, or an app that shows the web client).
  Album and artist dislikes can only be set there. A heart set in any app still counts.

Finamp and Wholphin are not specially adapted: the server filters act there as far as those apps use the requests
described above ([architecture.md](architecture.md), "Other clients and Playlist Toolkit"). Lists those apps load
for display stay unfiltered.

### Why is a disliked song still in the queue?

A disliked song, or a song of a disliked album or artist, can stay visible in the queue until it is next; the web
client removes it when it would play next. "Previous" can go back to one. Remote players are not guarded.

## For administrators

### Which settings can I change?

Dashboard → Plugins → Dislike. The switches are on by default.

- **Client names for the "play all" rule** (one per line, default `Jellyfin Web`): the web player's queue requests
  have no random order, so the server recognises them by their shape and the client name. The Dashboard page
  Devices shows the names; apps that embed the web client may use another name. Empty means every client.
- **Songs a disliked artist covers:** only the album artist; album artist or first-named artist (default); or every
  song the artist appears on, guests included.
- **Seconds the server remembers a user's dislikes** (default 300, 0 = read on every request): the longest time an
  old list is kept. Changes to ratings, favourites and the library are noticed at once, so this is only a safety
  limit.
- **Extra songs to fetch, in percent of the requested number** (default 10), **Extra songs to fetch, at least**
  (default 10), **Maximum number of fetches per request** (default 4) and **Largest share of disliked songs the first
  fetch plans for (0 to 0.99)** (default 0.9), section Filtering: since 1.2.0.0 there is no upper bound of excluded
  songs. The server answers a shuffle or "play all" request as usual, and the plugin removes the excluded songs from
  the answer; to still fill the list it asks for a little more than needed, and fetches again (up to the maximum
  number of fetches) when too few are left. The defaults fit most libraries; change them only if shuffles come back
  short or the server is slow with very many dislikes. The setting *Maximum number of song ids excluded per query*
  of 1.1.x is gone; an old stored value is ignored.
- **Dislikes of albums and artists take effect:** off ignores album and artist dislikes and hides their buttons and
  menu entries.
- **A disliked album or artist plays when played on purpose**, **Show buttons**, **Show menu entry**, **Queue
  guard**, **Skip the current song on dislike**, and the switches for the three filters (random queries, queue
  queries, Instant Mix) and the script injection.

### Does uninstalling lose my users' dislikes?

No. A dislike is Jellyfin's own per-user rating (`Likes = false`); the plugin has no storage of its own. Without the
plugin the ratings stay but have no effect.

### Does it work with Playlist Toolkit?

Yes, they do not depend on each other. From Playlist Toolkit 1.3.2.0 its smart shuffle leaves out the same songs.

## For client authors

### Is there an endpoint that lists what a user disliked?

`GET /Dislike/Items` (read-only, needs a user token; an API key gets 403). It returns the caller's own lists:

| Field | Content |
|-------|---------|
| `ItemIds` | songs disliked one by one (complete) |
| `AlbumIds` | disliked albums |
| `ArtistIds` | disliked artists (the rated items) |
| `ArtistTwins` | `{Id, RatedId}`: other artist items with the same name as a disliked artist |
| `ProtectedIds` | favourite songs covered by a disliked album or artist, which therefore play |
| `ExcludedIds` | only with `?includeExcluded=true`: every song a random query leaves out (complete) |

Ids are written as 32 lower-case hexadecimal characters without dashes (checked against a Jellyfin 12.4.0 server: all
66 ids of a test response matched that form). Other Jellyfin endpoints may use another form, so remove dashes and
lower-case ids before you compare ids from different sources, as the plugin's own web client does.

### Can the list be cut, and how do I tell?

Not since 1.2.0.0: there is no upper bound, and `ItemIds`, `ExcludedIds`, `AlbumIds`, `ArtistIds`, `ArtistTwins` and
`ProtectedIds` are complete. The field `Truncated` (added in 1.1.1.0, when the lists were cut at a maximum) stays in
the answer so that clients written for 1.1.x keep working; it is always `false`. Versions before 1.1.1.0 have no such
field.

### Will this answer change?

It is meant to stay stable for clients: field names keep their name and meaning, ids keep the form above, and new
fields may be added. Read fields by name and ignore unknown ones.

### Which request does the server filter?

- Item queries sorted by `Random` (every client), and the web player's queue requests from a configured client name:
  the server adds the excluded song ids to `excludeItemIds`. Requests with `ids` or `searchTerm` are never changed.
- Every Instant Mix action: excluded songs are removed from the result.
- If the plugin's part of a request fails, the error is logged and the request runs unfiltered.

## Limits

- The web client loads at most 300 tracks per shuffle or play-all.
- Artists are matched by name, like Jellyfin's own artist filter: artist items with the same name count as one
  artist.
- An Instant Mix of full size can be shorter by the number of disliked songs it drew.
- Changes made in another tab of the same browser show up at once; changes made in another browser or app usually
  at once through the server's live connection, otherwise after up to about 20 seconds.
- Tested with Jellyfin 12.4.0 only; the full list of what was checked is in [architecture.md](architecture.md).
