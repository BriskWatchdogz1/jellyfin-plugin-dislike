/*
 * Dislike - web client part.
 *
 * Loaded into jellyfin-web by the plugin's script injection. It adds a thumbs-down button next to the
 * heart (songs, and the header of album and artist pages), a context menu entry, and a queue guard that keeps
 * disliked songs, and the songs of disliked albums and artists, from playing on their own.
 * A dislike is Jellyfin's own per-user rating (Likes = false); this script only reads and writes it
 * through the stock API and reads the plugin's endpoints under /Dislike. It is written against
 * jellyfin-web 12.4; see docs/architecture.md for the places that depend on stock markup.
 *
 * The pure functions live in "core". When the file is loaded by Node (unit tests) it exports core
 * and stops before it touches the browser.
 */
(function () {
    'use strict';

    // ------------------------------------------------------------------ texts

    var STRINGS = {
        en: {
            dislike: 'Dislike',
            removeDislike: 'Remove dislike',
            dislikeAlbum: 'Dislike album',
            removeDislikeAlbum: 'Remove album dislike',
            dislikeArtist: 'Dislike artist',
            removeDislikeArtist: 'Remove artist dislike',
            failed: 'That did not work ({0}).'
        },
        de: {
            dislike: 'Gefällt mir nicht',
            removeDislike: 'Abneigung entfernen',
            dislikeAlbum: 'Album gefällt mir nicht',
            removeDislikeAlbum: 'Album-Abneigung entfernen',
            dislikeArtist: 'Künstler gefällt mir nicht',
            removeDislikeArtist: 'Künstler-Abneigung entfernen',
            failed: 'Das hat nicht geklappt ({0}).'
        }
    };

    // ------------------------------------------------------------------ core (pure)

    var KINDS = { Audio: 'song', MusicAlbum: 'album', MusicArtist: 'artist' };
    var MENU_COMMANDS = ['addtoplaylist', 'queue', 'queuenext', 'instantmix', 'album', 'artist', 'stopPlayback'];

    function normalizeId(id) {
        return String(id || '').replace(/-/g, '').toLowerCase();
    }

    var core = {
        normalizeId: normalizeId,

        // Likes === false adds the item, anything else removes it. Entries without an item id are ignored.
        // Returns true when the set changed.
        applyUserDataChanges: function (set, userDataList) {
            var changed = false;
            (userDataList || []).forEach(function (entry) {
                if (!entry || !entry.ItemId) {
                    return;
                }
                var id = normalizeId(entry.ItemId);
                if (entry.Likes === false) {
                    if (!set.has(id)) {
                        set.add(id);
                        changed = true;
                    }
                } else if (set.delete(id)) {
                    changed = true;
                }
            });
            return changed;
        },

        // Favourite and dislike exclude each other (server side too). From a list of user data entries: the item
        // ids whose heart has to be shown as "not a favourite" because the entry says disliked.
        unfavouriteIds: function (userDataList) {
            var ids = [];
            (userDataList || []).forEach(function (entry) {
                if (entry && entry.ItemId && entry.Likes === false && entry.IsFavorite !== true) {
                    ids.push(normalizeId(entry.ItemId));
                }
            });
            return ids;
        },

        // The index of the entry that plays after "current", or null when nothing follows.
        nextIndex: function (current, length, repeatMode) {
            if (!(length > 0) || !(current >= 0) || current >= length) {
                return null;
            }
            if (repeatMode === 'RepeatOne') {
                return null;
            }
            if (repeatMode === 'RepeatAll') {
                return length < 2 ? null : (current + 1) % length;
            }
            return current + 1 < length ? current + 1 : null;
        },

        // Decision D10 (a): for a call with several items and no start index, the excluded audio entries are
        // dropped (isExcludedItem gets the item). Returns the reduced items array, or the original one when the
        // call is not such a call or the reduction would leave nothing. "ids" are explicit picks and are never touched.
        filterBulkItems: function (options, isExcludedItem) {
            if (!options || !Array.isArray(options.items) || options.items.length < 2) {
                return options && options.items;
            }
            if (typeof options.startIndex === 'number' || (options.ids && options.ids.length)) {
                return options.items;
            }
            var kept = options.items.filter(function (item) {
                return !(item && (item.Type === 'Audio' || item.MediaType === 'Audio') && isExcludedItem(item));
            });
            return kept.length === 0 || kept.length === options.items.length ? options.items : kept;
        },

        // The kind of an item type: 'song', 'album', 'artist', or null.
        kindOfType: function (type) {
            return Object.prototype.hasOwnProperty.call(KINDS, type) ? KINDS[type] : null;
        },

        // The id a dislike of an artist is stored under: the rated item when the id is a twin (another artist
        // item with the same name), else the id itself. twins maps normalised ids to normalised ids.
        artistKey: function (id, twins) {
            var key = normalizeId(id);
            return (twins && twins.get(key)) || key;
        },

        // The normalised ids of the artists of a queue entry that count for an artist dislike (decision X4):
        // all album artists; for 'AlbumOrMainArtist' also the main artist (the first name of Artists, found among
        // ArtistItems by name, else the first ArtistItem); for 'AnyArtist' all artist items.
        countingArtistIds: function (entry, scope) {
            var ids = [];
            if (!entry) {
                return ids;
            }
            (entry.AlbumArtists || []).forEach(function (artist) {
                if (artist && artist.Id) {
                    ids.push(normalizeId(artist.Id));
                }
            });
            var items = (entry.ArtistItems || []).filter(function (artist) { return artist && artist.Id; });
            if (scope === 'AnyArtist') {
                items.forEach(function (artist) { ids.push(normalizeId(artist.Id)); });
            } else if (scope !== 'AlbumArtist' && items.length) {
                var first = entry.Artists && entry.Artists[0];
                var main = items.filter(function (artist) { return artist.Name === first; })[0] || items[0];
                ids.push(normalizeId(main.Id));
            }
            return ids;
        },

        // The rules X1 to X5 for one queue entry. state: songs, albums, artists (Sets of normalised ids), twins
        // (Map), protectedIds (Set), favOverride (Map id -> bool, newer than protectedIds), scope, containers
        // (bool), exempt (Set of container ids the running queue was asked for on purpose).
        isExcluded: function (entry, state) {
            if (!entry || !entry.Id) {
                return false;
            }
            var id = normalizeId(entry.Id);
            if (state.songs.has(id)) {
                return true;
            }
            if (!(entry.Type === 'Audio' || entry.MediaType === 'Audio') || !state.containers) {
                return false;
            }
            var override = state.favOverride && state.favOverride.get(id);
            if (override !== undefined ? override : state.protectedIds.has(id)) {
                return false;
            }
            var album = normalizeId(entry.AlbumId);
            if (album && state.exempt.has(album)) {
                return false;
            }
            if (album && state.albums.has(album)) {
                return true;
            }
            if (state.artists.size === 0) {
                return false;
            }
            var named = new Set();
            state.exempt.forEach(function (exemptId) { named.add(core.artistKey(exemptId, state.twins)); });
            return core.countingArtistIds(entry, state.scope).some(function (artistId) {
                var key = core.artistKey(artistId, state.twins);
                return state.artists.has(key) && !named.has(key);
            });
        },

        // A change made elsewhere (another tab, another device) skips the playing entry only when a new dislike
        // excludes it: excluded now, not excluded before, and a song, album or artist was added to the dislikes
        // (taking back a heart alone does not skip). before and after are states as for isExcluded.
        excludedByChange: function (entry, before, after) {
            function added(old, now) {
                return Array.from(now).some(function (id) { return !old.has(id); });
            }
            return core.isExcluded(entry, after) && !core.isExcluded(entry, before)
                && (added(before.songs, after.songs) || added(before.albums, after.albums) || added(before.artists, after.artists));
        },

        // The album shared by all audio entries (normalised id), or null.
        commonAlbumId: function (entries) {
            var common = null;
            var seen = false;
            for (var i = 0; i < (entries || []).length; i++) {
                var entry = entries[i];
                if (!entry || !(entry.Type === 'Audio' || entry.MediaType === 'Audio')) {
                    continue;
                }
                var album = normalizeId(entry.AlbumId);
                if (!album || (seen && album !== common)) {
                    return null;
                }
                common = album;
                seen = true;
            }
            return seen ? common : null;
        },

        // The container (album or artist) a play, queue or queueNext call names itself: the one album or artist
        // item in options.items, else the one entry of options.ids; normalised, or null.
        singleContainerId: function (options) {
            if (!options) {
                return null;
            }
            if (Array.isArray(options.items) && options.items.length === 1) {
                var item = options.items[0];
                var kind = item && core.kindOfType(item.Type);
                if (item && item.Id && (kind === 'album' || kind === 'artist')) {
                    return normalizeId(item.Id);
                }
            }
            if (Array.isArray(options.ids) && options.ids.length === 1 && options.ids[0]) {
                return normalizeId(options.ids[0]);
            }
            return null;
        },

        // The state from the answer of /Dislike/Items (property names in either casing).
        stateFromResponse: function (result) {
            function list(name) {
                var value = result && (result[name] !== undefined ? result[name] : result[name.charAt(0).toLowerCase() + name.slice(1)]);
                return Array.isArray(value) ? value : [];
            }
            var twins = new Map();
            list('ArtistTwins').forEach(function (twin) {
                var id = twin && (twin.Id !== undefined ? twin.Id : twin.id);
                var rated = twin && (twin.RatedId !== undefined ? twin.RatedId : twin.ratedId);
                if (id && rated) {
                    twins.set(normalizeId(id), normalizeId(rated));
                }
            });
            return {
                songs: new Set(list('ItemIds').map(normalizeId)),
                albums: new Set(list('AlbumIds').map(normalizeId)),
                artists: new Set(list('ArtistIds').map(normalizeId)),
                twins: twins,
                protectedIds: new Set(list('ProtectedIds').map(normalizeId))
            };
        },

        // True when two states (stateFromResponse) hold the same data.
        sameState: function (a, b) {
            function sameSet(x, y) {
                return x.size === y.size && Array.from(x).every(function (id) { return y.has(id); });
            }
            return sameSet(a.songs, b.songs) && sameSet(a.albums, b.albums) && sameSet(a.artists, b.artists)
                && sameSet(a.protectedIds, b.protectedIds) && a.twins.size === b.twins.size
                && Array.from(a.twins).every(function (pair) { return b.twins.get(pair[0]) === pair[1]; });
        },

        // True when an action sheet holds the commands of an item menu.
        isItemMenu: function (commandIds) {
            return (commandIds || []).some(function (id) { return MENU_COMMANDS.indexOf(id) >= 0; });
        },

        texts: function (language) {
            var lang = String(language || '').toLowerCase().split(/[-_]/)[0];
            return STRINGS[lang] || STRINGS.en;
        }
    };

    if (typeof module === 'object' && module && module.exports) {
        module.exports = core;
        return;
    }
    if (typeof window === 'undefined' || window.__dislike) {
        return;
    }
    window.__dislike = true;

    // ------------------------------------------------------------------ browser part

    var LOG = '[Dislike]';
    var PLAYER_MARKER = 'Remote players are disabled'; // a text that only the player module contains
    var TARGET_MEMORY_MS = 2000;
    var KIND_CACHE_LIMIT = 500;
    var REFRESH_AFTER_CHANGE_MS = 300;
    var REFRESH_AFTER_HEART_MS = 1500;
    var SKIP_ELSEWHERE_DELAY_MS = 1500; // see afterChange()
    var TAB_CHANNEL = 'jellyfin-plugin-dislike';
    var HEART = 'button[is="emby-ratingbutton"][data-id]';
    var HEADER_HEART = '.itemDetailPage .mainDetailButtons button[is="emby-ratingbutton"][data-id]';

    var songs = new Set();
    var albums = new Set();
    var artists = new Set();
    var twins = new Map();
    var protectedIds = new Set();
    var favOverride = new Map(); // id -> bool: the user clicked a heart and the server list is not newer yet
    var exempt = new Set(); // containers the running queue was asked for on purpose (rule X5)
    var contextPending = false;
    var itemKinds = new Map(); // id -> 'song' | 'album' | 'artist' | 'other'
    var kindRequests = new Set();
    var settings = null;
    var userId = null;
    var loadGeneration = 0;
    var texts = core.texts(navigator.language);
    var player = null;
    var playerSearched = false;
    var menuTarget = null;

    function log() {
        var args = Array.prototype.slice.call(arguments);
        args.unshift(LOG);
        console.log.apply(console, args);
    }

    function format(template, value) {
        return String(template).replace('{0}', value);
    }

    // ------------------------------------------------------------------ toast and styles

    function addStyles() {
        var style = document.createElement('style');
        style.setAttribute('data-dislike-style', '');
        style.textContent =
            '.dislike-toast{position:fixed;left:50%;bottom:6em;transform:translateX(-50%);z-index:10000002;max-width:90vw;padding:.8em 1.2em;border-radius:.3em;background:#303030;color:#fff;box-shadow:0 .2em 1em rgba(0,0,0,.6)}' +
            '.dislikeButton .ratingbutton-icon-withrating{color:#cc3333}';
        document.head.appendChild(style);
    }

    var toastTimer = null;
    function toast(message) {
        var element = document.querySelector('.dislike-toast');
        if (!element) {
            element = document.createElement('div');
            element.className = 'dislike-toast';
            document.body.appendChild(element);
        }
        element.textContent = message;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () { element.remove(); }, 5000);
    }

    // ------------------------------------------------------------------ state

    function client() {
        return window.ApiClient && typeof window.ApiClient.getCurrentUserId === 'function' ? window.ApiClient : null;
    }

    function fetchJson(path) {
        var api = client();
        return api.getJSON(api.getUrl(path));
    }

    function pick(object, name) {
        return object && (object[name] !== undefined ? object[name] : object[name.charAt(0).toLowerCase() + name.slice(1)]);
    }

    function stateObject() {
        return {
            songs: songs,
            albums: albums,
            artists: artists,
            twins: twins,
            protectedIds: protectedIds,
            favOverride: favOverride,
            scope: settings ? settings.scope : 'AlbumOrMainArtist',
            containers: !!(settings && settings.containers),
            exempt: exempt
        };
    }

    function isExcludedEntry(entry) {
        return core.isExcluded(entry, stateObject());
    }

    // A copy of the state to compare with after a change (onUserDataChanged changes the song set in place).
    function stateCopy() {
        var state = stateObject();
        state.songs = new Set(songs);
        state.favOverride = new Map(favOverride);
        return state;
    }

    function currentState() {
        return { songs: songs, albums: albums, artists: artists, twins: twins, protectedIds: protectedIds };
    }

    function applyState(fresh) {
        songs = fresh.songs;
        albums = fresh.albums;
        artists = fresh.artists;
        twins = fresh.twins;
        protectedIds = fresh.protectedIds;
        favOverride.clear();
    }

    // Is the item disliked? Artists are looked up under the rated item (a twin shares its name's dislike).
    function isActive(id, kind) {
        var key = core.normalizeId(id);
        if (kind === 'album') {
            return albums.has(key);
        }
        if (kind === 'artist') {
            return artists.has(core.artistKey(key, twins));
        }
        return songs.has(key);
    }

    function load() {
        var api = client();
        var current = api ? api.getCurrentUserId() : null;
        if (!current || current === userId) {
            return;
        }
        userId = current;
        var generation = ++loadGeneration;
        Promise.all([fetchJson('Dislike/Config'), fetchJson('Dislike/Items')]).then(function (results) {
            if (generation !== loadGeneration) {
                return;
            }
            settings = {
                showButtons: pick(results[0], 'ShowButtons') !== false,
                showMenuEntry: pick(results[0], 'ShowMenuEntry') !== false,
                enableQueueGuard: pick(results[0], 'EnableQueueGuard') !== false,
                skipCurrentOnDislike: pick(results[0], 'SkipCurrentOnDislike') !== false,
                containers: pick(results[0], 'DislikeAlbumsAndArtists') === true,
                scope: pick(results[0], 'ArtistDislikeScope') || 'AlbumOrMainArtist',
                explicitPlay: pick(results[0], 'ExplicitPlayIgnoresAlbumArtistDislike') !== false
            };
            applyState(core.stateFromResponse(results[1]));
            if (settings.enableQueueGuard) {
                installGuard();
            } else if (settings.skipCurrentOnDislike) {
                findPlayer(); // skipping needs the player even without the guard
            }
            renderAll();
            guardQueue();
        }).catch(function (error) {
            userId = null; // try again at the next view
            console.warn(LOG, 'could not load the plugin state', error);
        });
    }

    var changeTimer = null;
    function onUserDataChanged(event, apiClient, message) {
        var data = message && (message.Data || message);
        var list = data && (data.UserDataList || data.userDataList);
        var before = stateCopy();
        core.unfavouriteIds(list).forEach(function (id) { setHeart(id, false); });
        if (core.applyUserDataChanges(songs, list)) {
            renderAll();
            afterChange(before);
        }
        // The message does not tell the item type: one list request brings albums, artists and protected songs.
        clearTimeout(changeTimer);
        changeTimer = setTimeout(refresh, REFRESH_AFTER_CHANGE_MS);
    }

    // The server's websocket messages reach the page as "message" events of the API client.
    var subscribedClient = null;
    // Fallback when no websocket message arrives (observed on the 12.4.0 test server: the stock client's
    // socket URL is refused there): read the list again when a view is shown, when the tab becomes
    // visible and every 20 seconds while it is visible or plays music itself (a dislike set elsewhere skips there).
    function refresh() {
        if (!userId || !settings || (document.visibilityState === 'hidden' && !isPlayingHere())) {
            return;
        }
        var generation = loadGeneration;
        fetchJson('Dislike/Items').then(function (result) {
            if (generation !== loadGeneration) {
                return;
            }
            var fresh = core.stateFromResponse(result);
            var before = stateCopy();
            var same = core.sameState(fresh, currentState());
            if (!same) {
                [fresh.songs, fresh.albums, fresh.artists].forEach(function (set) {
                    set.forEach(function (id) {
                        if (!songs.has(id) && !albums.has(id) && !artists.has(id)) {
                            setHeart(id, false); // newly disliked elsewhere: the server removed the favourite
                        }
                    });
                });
            }
            var hadOverrides = favOverride.size > 0;
            applyState(fresh);
            if (!same || hadOverrides) {
                renderAll();
                afterChange(before);
            }
        }).catch(function () { /* the next round tries again */ });
    }

    // Tabs of one browser: a rating set in one tab makes the others read the list at once. The server's websocket
    // message did not reach the playing tab when the dislike came from another tab of the same browser (test server,
    // 3 of 3 runs); without this the tab that plays would learn of it only at its next 20-second read.
    var tabChannel = null;
    function openTabChannel() {
        if (tabChannel || typeof BroadcastChannel !== 'function') {
            return;
        }
        try {
            tabChannel = new BroadcastChannel(TAB_CHANNEL);
            tabChannel.onmessage = function (event) {
                if (userId && event.data && event.data.userId === userId) {
                    refresh();
                }
            };
        } catch (error) {
            tabChannel = null;
        }
    }

    function announceRatingChange() {
        try {
            if (tabChannel && userId) {
                tabChannel.postMessage({ userId: userId });
            }
        } catch (error) { /* another tab reads the list at its next round */ }
    }

    // Every rating the web client sets goes through these two calls (this script's buttons and menu, the stock ones,
    // Playlist Toolkit's table).
    function hookRatingCalls(api) {
        if (api.__dislikeRatings) {
            return;
        }
        api.__dislikeRatings = true;
        ['updateUserItemRating', 'clearUserItemRating'].forEach(function (name) {
            var original = api[name];
            if (typeof original !== 'function') {
                return;
            }
            api[name] = function () {
                var result = original.apply(this, arguments);
                Promise.resolve(result).then(announceRatingChange, function () { /* nothing changed */ });
                return result;
            };
        });
    }

    function subscribe() {
        var api = client();
        if (api) {
            hookRatingCalls(api);
        }
        if (!api || api === subscribedClient) {
            return !!api;
        }
        if (window.Events && typeof window.Events.on === 'function') {
            window.Events.on(api, 'message', function (event, message) {
                if (message && message.MessageType === 'UserDataChanged') {
                    onUserDataChanged(event, api, message);
                }
            });
        } else if (typeof api.subscribe === 'function') {
            api.subscribe(['UserDataChanged'], onUserDataChanged);
        } else {
            return false;
        }
        subscribedClient = api;
        return true;
    }

    // ------------------------------------------------------------------ item kinds

    // The type of an item: the page's own hearts carry no item type, so one request per id tells it.
    function lookupKind(id) {
        var key = core.normalizeId(id);
        if (itemKinds.has(key)) {
            return itemKinds.get(key);
        }
        var api = client();
        if (!api || !userId || kindRequests.has(key) || typeof api.getItem !== 'function') {
            return null;
        }
        kindRequests.add(key);
        Promise.resolve(api.getItem(userId, id)).then(function (item) {
            return core.kindOfType(item && item.Type) || 'other';
        }).catch(function () {
            return 'other';
        }).then(function (kind) {
            kindRequests.delete(key);
            if (itemKinds.size >= KIND_CACHE_LIMIT) {
                itemKinds.clear();
            }
            itemKinds.set(key, kind);
            renderAll();
        });
        return null;
    }

    function allowedKind(kind) {
        return kind === 'song' || ((kind === 'album' || kind === 'artist') && !!(settings && settings.containers));
    }

    // ------------------------------------------------------------------ heart (stock favourite button)

    // Shows the heart of an item as favourite or not, the way jellyfin-web's own rating button does
    // (attribute data-isfavorite, class of the icon and of the button).
    function setHeart(id, favourite) {
        var key = core.normalizeId(id);
        Array.prototype.forEach.call(document.querySelectorAll(HEART), function (heart) {
            if (core.normalizeId(heart.getAttribute('data-id')) !== key) {
                return;
            }
            var icon = heart.querySelector('.material-icons');
            if (icon) {
                icon.classList.toggle('ratingbutton-icon-withrating', favourite);
            }
            heart.classList.toggle('ratingbutton-withrating', favourite);
            heart.setAttribute('data-isfavorite', favourite ? 'true' : 'false');
        });
    }

    // A click on a heart that makes an item a favourite removes its dislike on the server; the page follows at
    // once and checks with the server a moment later (the click may fail). A favourite song plays even when its
    // album or artist is disliked: the click is remembered until the server's list is newer.
    function onHeartClick(event) {
        var heart = event.target && event.target.closest && event.target.closest(HEART);
        if (!heart || !settings) {
            return;
        }
        var key = core.normalizeId(heart.getAttribute('data-id'));
        var wasFavourite = heart.getAttribute('data-isfavorite') === 'true';
        if (wasFavourite) {
            favOverride.set(key, false);
        } else {
            songs.delete(key);
            albums.delete(key);
            artists.delete(core.artistKey(key, twins));
            favOverride.set(key, true);
        }
        renderAll();
        guardQueue();
        setTimeout(refresh, REFRESH_AFTER_HEART_MS);
    }

    // ------------------------------------------------------------------ toggle

    function setOf(kind) {
        return kind === 'album' ? albums : (kind === 'artist' ? artists : songs);
    }

    function toggle(id, kind) {
        var api = client();
        if (!api || !userId) {
            return Promise.resolve();
        }
        var key = kind === 'artist' ? core.artistKey(id, twins) : core.normalizeId(id);
        var set = setOf(kind);
        var was = set.has(key);
        if (was) {
            set.delete(key);
        } else {
            set.add(key);
        }
        if (!was) {
            setHeart(id, false); // the server removes the favourite of a disliked item
        }
        renderAll();
        var target = was && kind === 'artist' ? key : id;
        var request = was ? api.clearUserItemRating(userId, target) : api.updateUserItemRating(userId, id, false);
        return Promise.resolve(request).then(function () {
            if (!was) {
                onDisliked();
            }
            guardQueue();
            setTimeout(refresh, REFRESH_AFTER_CHANGE_MS); // brings the protected songs and the twins
        }).catch(function (error) {
            if (was) {
                set.add(key);
            } else {
                set.delete(key);
            }
            renderAll();
            toast(format(texts.failed, (error && error.status) || (error && error.message) || '?'));
        });
    }

    // ------------------------------------------------------------------ buttons

    function titleFor(kind, active) {
        if (kind === 'album') {
            return active ? texts.removeDislikeAlbum : texts.dislikeAlbum;
        }
        if (kind === 'artist') {
            return active ? texts.removeDislikeArtist : texts.dislikeArtist;
        }
        return active ? texts.removeDislike : texts.dislike;
    }

    function updateButton(button) {
        var id = button.getAttribute('data-dislike-id');
        var kind = button.getAttribute('data-dislike-kind') || 'song';
        var active = isActive(id, kind);
        var icon = button.querySelector('.material-icons');
        if (icon) {
            icon.classList.toggle('ratingbutton-icon-withrating', active);
        }
        var title = titleFor(kind, active);
        button.setAttribute('title', title);
        button.setAttribute('aria-label', title);
        button.setAttribute('aria-pressed', active ? 'true' : 'false');
    }

    function bindButton(button) {
        button.addEventListener('click', function (event) {
            event.preventDefault();
            event.stopPropagation();
            toggle(button.getAttribute('data-dislike-id'), button.getAttribute('data-dislike-kind') || 'song');
        });
    }

    // The button of a song row, the player bar and the now playing page.
    function makeRowButton(heart) {
        var button = document.createElement('button');
        button.type = 'button';
        button.className = (heart.className || '').replace(/\bemby-ratingbutton\b/, '').trim() + ' dislikeButton';
        button.setAttribute('data-dislike-id', heart.getAttribute('data-id'));
        button.setAttribute('data-dislike-kind', 'song');
        var icon = document.createElement('span');
        icon.className = 'material-icons thumb_down';
        icon.setAttribute('aria-hidden', 'true');
        button.appendChild(icon);
        bindButton(button);
        updateButton(button);
        return button;
    }

    // The button in the header of a details page: it looks like the heart next to it. The class btnUserRating is
    // left out, because the page code calls setItem() on every element that has it.
    function makeHeaderButton(heart, kind) {
        var button = document.createElement('button');
        button.type = 'button';
        var classes = (heart.className || '').split(/\s+/).filter(function (name) {
            return name && ['btnUserRating', 'hide', 'ratingbutton-withrating', 'emby-ratingbutton'].indexOf(name) < 0;
        });
        classes.push('dislikeButton');
        button.className = classes.join(' ');
        button.innerHTML = heart.innerHTML;
        Array.prototype.forEach.call(button.querySelectorAll('.material-icons'), function (icon) {
            icon.classList.remove('favorite');
            icon.classList.remove('ratingbutton-icon-withrating');
            icon.classList.add('thumb_down');
        });
        button.setAttribute('data-dislike-id', heart.getAttribute('data-id'));
        button.setAttribute('data-dislike-kind', kind);
        bindButton(button);
        updateButton(button);
        return button;
    }

    function followingButton(heart) {
        var next = heart.nextElementSibling;
        return next && next.classList.contains('dislikeButton') ? next : null;
    }

    function renderRowButtons() {
        var hearts = document.querySelectorAll('button[is="emby-ratingbutton"][data-itemtype="Audio"]');
        Array.prototype.forEach.call(hearts, function (heart) {
            var id = heart.getAttribute('data-id');
            var next = followingButton(heart);
            if (next) {
                if (next.getAttribute('data-dislike-id') !== id) {
                    next.setAttribute('data-dislike-id', id); // the heart was reused for another item
                }
                return;
            }
            heart.insertAdjacentElement('afterend', makeRowButton(heart));
        });
    }

    function renderHeaderButtons() {
        Array.prototype.forEach.call(document.querySelectorAll(HEADER_HEART), function (heart) {
            var next = followingButton(heart);
            if (heart.classList.contains('hide')) {
                if (next) {
                    next.remove();
                }
                return;
            }
            var id = heart.getAttribute('data-id');
            var kind = lookupKind(id);
            if (kind === null) {
                return; // the lookup is under way and renders again when it is done
            }
            if (!allowedKind(kind)) {
                if (next) {
                    next.remove();
                }
                return;
            }
            if (next) {
                next.setAttribute('data-dislike-id', id);
                next.setAttribute('data-dislike-kind', kind);
                return;
            }
            heart.insertAdjacentElement('afterend', makeHeaderButton(heart, kind));
        });
    }

    function renderButtons() {
        if (!settings || !settings.showButtons) {
            return;
        }
        renderRowButtons();
        renderHeaderButtons();
        Array.prototype.forEach.call(document.querySelectorAll('.dislikeButton'), function (button) {
            var heart = button.previousElementSibling;
            if (!heart || !heart.matches('button[is="emby-ratingbutton"]')) {
                button.remove(); // its heart is gone
                return;
            }
            updateButton(button);
        });
    }

    // ------------------------------------------------------------------ context menu

    function targetFromElement(element) {
        var type = element.getAttribute('data-type') || element.getAttribute('data-itemtype');
        // A known item type decides; the media type only helps elements that carry no item type (a playlist of songs is not a song).
        var kind = type ? core.kindOfType(type) : (element.getAttribute('data-mediatype') === 'Audio' ? 'song' : null);
        return allowedKind(kind) ? { id: element.getAttribute('data-id'), kind: kind } : null;
    }

    function rememberTarget(event) {
        var node = event.target;
        if (!node || !node.closest) {
            return;
        }
        var found = null;
        var header = node.closest('.itemDetailPage .mainDetailButtons');
        var row = node.closest('[data-id][data-type], [data-id][data-itemtype], [data-id][data-mediatype]');
        if (header) {
            // The page's own menu button: the item is the one of the page's heart (its kind comes from a lookup).
            var heart = header.querySelector('button[is="emby-ratingbutton"][data-id]');
            if (heart) {
                found = { id: heart.getAttribute('data-id'), kind: null };
                lookupKind(found.id);
            }
        } else if (row) {
            found = targetFromElement(row); // the nearest element only: a playlist card has no entry
        } else if (node.closest('.nowPlayingBar, .nowPlayingPage, .remoteControlContent')) {
            var playing = document.querySelector('.nowPlayingBar button[is="emby-ratingbutton"][data-itemtype="Audio"], .nowPlayingPage button[is="emby-ratingbutton"][data-itemtype="Audio"]');
            found = playing ? { id: playing.getAttribute('data-id'), kind: 'song' } : null;
        }
        menuTarget = found ? { id: found.id, kind: found.kind, time: Date.now() } : null;
    }

    function currentTarget() {
        if (!menuTarget || Date.now() - menuTarget.time >= TARGET_MEMORY_MS) {
            return null;
        }
        var kind = menuTarget.kind || lookupKind(menuTarget.id);
        return allowedKind(kind) ? { id: menuTarget.id, kind: kind } : null;
    }

    function extendSheet(sheet) {
        if (!settings || !settings.showMenuEntry || sheet.querySelector('[data-id="dislike"]')) {
            return;
        }
        var items = sheet.querySelectorAll('.actionSheetMenuItem');
        if (!items.length || document.body.classList.contains('layout-tv')) {
            return;
        }
        var commands = Array.prototype.map.call(items, function (item) { return item.getAttribute('data-id'); });
        var target = currentTarget();
        if (!core.isItemMenu(commands) || !target) {
            return;
        }
        var entry = items[items.length - 1].cloneNode(true);
        entry.setAttribute('data-id', 'dislike');
        var icon = entry.querySelector('.material-icons');
        if (icon) {
            icon.className = (icon.className || '').split(/\s+/).filter(function (name) {
                return /^actionsheet|^listItemIcon|^material-icons$/.test(name);
            }).concat('thumb_down').join(' ');
        }
        var label = entry.querySelector('.actionSheetItemText, .listItemBodyText');
        if (label) {
            label.textContent = titleFor(target.kind, isActive(target.id, target.kind));
        }
        entry.addEventListener('click', function () { toggle(target.id, target.kind); });
        items[items.length - 1].insertAdjacentElement('afterend', entry);
    }

    function renderSheets() {
        Array.prototype.forEach.call(document.querySelectorAll('.actionSheet'), extendSheet);
    }

    // ------------------------------------------------------------------ queue guard

    function looksLikePlayer(value) {
        return !!value && typeof value === 'object'
            && ['play', 'queue', 'queueNext', 'getPlaylist', 'getCurrentPlaylistIndex'].every(function (name) { return typeof value[name] === 'function'; });
    }

    // The player object is not exposed globally; it is looked up in the web client's module registry.
    function findPlayer() {
        if (playerSearched) {
            return player;
        }
        playerSearched = true;
        try {
            var chunks = window.webpackChunk;
            var require = null;
            if (chunks && typeof chunks.push === 'function') {
                chunks.push([[Symbol('dislike')], {}, function (r) { require = r; }]);
            }
            var ids = require && require.m ? Object.keys(require.m) : [];
            for (var i = 0; i < ids.length && !player; i++) {
                if (Function.prototype.toString.call(require.m[ids[i]]).indexOf(PLAYER_MARKER) < 0) {
                    continue;
                }
                // The module belongs to the start bundle, so require() only hands out its exports. Should it
                // not be loaded yet, require() would run it here, ahead of the web client: the wrapper
                // notices that and the player is then not used.
                var id = ids[i];
                var factory = require.m[id];
                var ranNow = false;
                var exported = null;
                require.m[id] = function () {
                    ranNow = true;
                    return factory.apply(this, arguments);
                };
                try {
                    exported = require(id);
                } finally {
                    require.m[id] = factory;
                }
                if (ranNow) {
                    console.warn(LOG, 'the player module was not loaded by the web client yet; the queue guard stays off');
                    break;
                }
                Object.keys(exported || {}).forEach(function (key) {
                    if (!player && looksLikePlayer(exported[key])) {
                        player = exported[key];
                    }
                });
            }
        } catch (error) {
            console.warn(LOG, 'looking up the web player failed', error);
        }
        if (!player) {
            console.warn(LOG, 'web player not found; the queue guard is off (buttons, menu and the server filters keep working)');
        }
        return player;
    }

    function addExempt(id) {
        if (id) {
            exempt.add(id);
        }
    }

    var guardInstalled = false;
    function installGuard() {
        if (guardInstalled) {
            return;
        }
        guardInstalled = true;
        var p = findPlayer();
        if (!p) {
            return;
        }
        var originalPlay = p.play;
        p.play = function (options) {
            var args = arguments;
            try {
                // A new queue: what the caller names itself (an album or an artist, or a whole album picked by a
                // click on one of its tracks) plays although it is disliked; songs disliked one by one never do.
                exempt = new Set();
                contextPending = true;
                if (settings && settings.explicitPlay) {
                    addExempt(core.singleContainerId(options));
                    if (options && Array.isArray(options.items) && options.items.length > 1) {
                        addExempt(core.commonAlbumId(options.items));
                    }
                }
                if (settings && settings.enableQueueGuard && options && Array.isArray(options.items)) {
                    var items = core.filterBulkItems(options, isExcludedEntry);
                    if (items !== options.items) {
                        args = Array.prototype.slice.call(arguments);
                        args[0] = Object.assign({}, options, { items: items });
                    }
                }
            } catch (error) {
                console.warn(LOG, 'queue guard failed on play()', error);
            }
            return originalPlay.apply(this, args);
        };
        ['queue', 'queueNext'].forEach(function (name) {
            var original = p[name];
            p[name] = function (options) {
                try {
                    if (settings && settings.explicitPlay) {
                        addExempt(core.singleContainerId(options));
                    }
                } catch (error) {
                    console.warn(LOG, 'queue guard failed on ' + name + '()', error);
                }
                return original.apply(this, arguments);
            };
        });
        if (window.Events && typeof window.Events.on === 'function') {
            window.Events.on(p, 'playbackstart', function () { guardQueue(true); });
        }
    }

    function isLocalPlayback() {
        try {
            var active = player.getCurrentPlayer && player.getCurrentPlayer();
            return !active || active.isLocalPlayer !== false;
        } catch (error) {
            return true;
        }
    }

    function isAudio(entry) {
        return !!entry && (entry.Type === 'Audio' || entry.MediaType === 'Audio');
    }

    var guarding = false;
    // D10 (b): the entry that plays next is removed from the queue while it is excluded. The current entry stays.
    function guardQueue(fromPlaybackStart) {
        if (!player || !settings || !settings.enableQueueGuard || guarding || !isLocalPlayback()) {
            return Promise.resolve();
        }
        guarding = true;
        function step(rounds) {
            return Promise.resolve(player.getPlaylist()).then(function (list) {
                list = list || [];
                var current = player.getCurrentPlaylistIndex();
                var mode = typeof player.getRepeatMode === 'function' ? player.getRepeatMode() : 'RepeatNone';
                var next = core.nextIndex(current, list.length, mode);
                if (next === null || next === current || rounds <= 0) {
                    return null;
                }
                var entry = list[next];
                if (!isAudio(entry) || !isExcludedEntry(entry) || !entry.PlaylistItemId) {
                    return null;
                }
                return Promise.resolve(player.removeFromPlaylist([entry.PlaylistItemId])).then(function () { return step(rounds - 1); });
            });
        }
        return Promise.resolve(player.getPlaylist()).then(function (list) {
            list = list || [];
            if (fromPlaybackStart === true && contextPending && list.length) {
                // The queue the player built from a request: when it is one album, that album was picked on purpose.
                contextPending = false;
                if (settings.explicitPlay) {
                    addExempt(core.commonAlbumId(list));
                }
            }
            return step(list.length);
        }).catch(function (error) {
            console.warn(LOG, 'queue guard failed', error);
        }).then(function () { guarding = false; });
    }

    // D11: disliking something that makes the playing track excluded moves on to the next entry.
    function onDisliked() {
        if (!player || !settings || !settings.skipCurrentOnDislike || !isLocalPlayback()) {
            return;
        }
        try {
            Promise.resolve(player.getPlaylist()).then(function (list) {
                list = list || [];
                var current = player.getCurrentPlaylistIndex();
                var entry = list[current];
                var mode = typeof player.getRepeatMode === 'function' ? player.getRepeatMode() : 'RepeatNone';
                if (entry && isExcludedEntry(entry) && core.nextIndex(current, list.length, mode) !== null) {
                    player.nextTrack();
                }
            });
        } catch (error) {
            console.warn(LOG, 'could not skip the disliked track', error);
        }
    }

    // True while this tab's own player plays (not paused, not a remote player).
    function isPlayingHere() {
        try {
            return !!player && isLocalPlayback() && typeof player.isPlaying === 'function' && !!player.isPlaying()
                && !(typeof player.paused === 'function' && player.paused());
        } catch (error) {
            return false;
        }
    }

    // The playing entry, its index and whether a next entry exists (promise).
    function playingEntry() {
        return Promise.resolve(player.getPlaylist()).then(function (list) {
            list = list || [];
            var current = player.getCurrentPlaylistIndex();
            var mode = typeof player.getRepeatMode === 'function' ? player.getRepeatMode() : 'RepeatNone';
            return { entry: list[current], hasNext: core.nextIndex(current, list.length, mode) !== null };
        });
    }

    function sameEntry(a, b) {
        return !!a && !!b && a.PlaylistItemId === b.PlaylistItemId && core.normalizeId(a.Id) === core.normalizeId(b.Id);
    }

    // After the lists changed (websocket message or a fresh read): clean the queue, then apply D11 to a dislike set
    // in another tab or on another device. before: the state ahead of the change. A dislike made with this script's
    // button or menu is already in it (toggle() changes the state first and skips itself), so it does not skip
    // twice. Only while this tab plays: a paused player would otherwise start the next song. The skip waits
    // SKIP_ELSEWHERE_DELAY_MS and happens only if the same entry still plays: another script of this tab (Playlist
    // Toolkit skips after a dislike in its table) may have moved on already, and a second nextTrack() would skip
    // one more song.
    function afterChange(before) {
        return guardQueue().then(function () {
            if (!settings || !settings.skipCurrentOnDislike || !isPlayingHere()) {
                return null;
            }
            return playingEntry().then(function (first) {
                if (!isAudio(first.entry) || !first.hasNext || !core.excludedByChange(first.entry, before, stateObject())) {
                    return;
                }
                setTimeout(function () {
                    if (!isPlayingHere()) {
                        return;
                    }
                    playingEntry().then(function (now) {
                        if (sameEntry(now.entry, first.entry) && now.hasNext && isExcludedEntry(now.entry)) {
                            log('the playing song was disliked elsewhere; skipping it');
                            player.nextTrack();
                        }
                    }).catch(function (error) {
                        console.warn(LOG, 'could not skip the disliked track', error);
                    });
                }, SKIP_ELSEWHERE_DELAY_MS);
            });
        }).catch(function (error) {
            console.warn(LOG, 'could not skip the disliked track', error);
        });
    }

    // ------------------------------------------------------------------ start

    var renderQueued = false;
    function renderAll() {
        if (renderQueued) {
            return;
        }
        renderQueued = true;
        requestAnimationFrame(function () {
            renderQueued = false;
            try {
                renderButtons();
                renderSheets();
            } catch (error) {
                console.warn(LOG, 'render failed', error);
            }
        });
    }

    function start() {
        addStyles();
        openTabChannel();
        document.addEventListener('click', rememberTarget, true);
        document.addEventListener('contextmenu', rememberTarget, true);
        document.addEventListener('click', onHeartClick, true);
        document.addEventListener('viewshow', function () { load(); refresh(); renderAll(); });
        document.addEventListener('visibilitychange', refresh);
        setInterval(refresh, 20000);
        // The attribute data-id: a details page is reused for the next item, and its heart gets a new id.
        new MutationObserver(renderAll).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-id'] });
        var subscribed = subscribe();
        var tries = 0;
        var timer = setInterval(function () {
            tries++;
            if (client() && client().getCurrentUserId()) {
                if (!subscribed) {
                    subscribed = subscribe();
                }
                load();
            }
            if ((subscribed && userId) || tries > 600) {
                clearInterval(timer);
            }
        }, 500);
        log('client script loaded');
    }

    if (document.body) {
        start();
    } else {
        document.addEventListener('DOMContentLoaded', start);
    }
})();
