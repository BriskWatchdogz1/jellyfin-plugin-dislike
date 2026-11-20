/*
 * Dislike - web client part.
 *
 * Loaded into jellyfin-web by the plugin's script injection. It adds a thumbs-down button next to the
 * heart, a context menu entry, and a queue guard that keeps disliked songs from playing on their own.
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
            failed: 'That did not work ({0}).'
        },
        de: {
            dislike: 'Gefällt mir nicht',
            removeDislike: 'Abneigung entfernen',
            failed: 'Das hat nicht geklappt ({0}).'
        }
    };

    // ------------------------------------------------------------------ core (pure)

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

        // Decision D10 (a): for a call with several items and no start index, the disliked audio entries are
        // dropped. Returns the reduced items array, or the original one when the call is not such a call
        // or the reduction would leave nothing. "ids" are explicit picks and are never touched.
        filterBulkItems: function (options, isDisliked) {
            if (!options || !Array.isArray(options.items) || options.items.length < 2) {
                return options && options.items;
            }
            if (typeof options.startIndex === 'number' || (options.ids && options.ids.length)) {
                return options.items;
            }
            var kept = options.items.filter(function (item) {
                return !(item && (item.Type === 'Audio' || item.MediaType === 'Audio') && isDisliked(item.Id));
            });
            return kept.length === 0 || kept.length === options.items.length ? options.items : kept;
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

    var disliked = new Set();
    var settings = null;
    var userId = null;
    var loadToken = 0;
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

    function isDisliked(id) {
        return disliked.has(core.normalizeId(id));
    }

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

    function load() {
        var api = client();
        var current = api ? api.getCurrentUserId() : null;
        if (!current || current === userId) {
            return;
        }
        userId = current;
        var token = ++loadToken;
        Promise.all([fetchJson('Dislike/Config'), fetchJson('Dislike/Items')]).then(function (results) {
            if (token !== loadToken) {
                return;
            }
            settings = {
                showButtons: pick(results[0], 'ShowButtons') !== false,
                showMenuEntry: pick(results[0], 'ShowMenuEntry') !== false,
                enableQueueGuard: pick(results[0], 'EnableQueueGuard') !== false,
                skipCurrentOnDislike: pick(results[0], 'SkipCurrentOnDislike') !== false
            };
            disliked = new Set((pick(results[1], 'ItemIds') || []).map(core.normalizeId));
            if (settings.enableQueueGuard) {
                installGuard();
            }
            renderAll();
            guardQueue();
        }).catch(function (error) {
            userId = null; // try again at the next view
            console.warn(LOG, 'could not load the plugin state', error);
        });
    }

    function onUserDataChanged(event, apiClient, message) {
        var data = message && (message.Data || message);
        var list = data && (data.UserDataList || data.userDataList);
        if (core.applyUserDataChanges(disliked, list)) {
            renderAll();
            guardQueue();
        }
    }

    // The server's websocket messages reach the page as "message" events of the API client.
    var subscribedClient = null;
    // Fallback when no websocket message arrives (observed on the 12.4.0 test server: the stock client's
    // socket URL is refused there): read the list again when a view is shown, when the tab becomes
    // visible and every 20 seconds while it is visible.
    function refresh() {
        if (!userId || !settings || document.visibilityState === 'hidden') {
            return;
        }
        var generation = loadToken;
        fetchJson('Dislike/Items').then(function (result) {
            if (generation !== loadToken) {
                return;
            }
            var fresh = new Set((pick(result, 'ItemIds') || []).map(core.normalizeId));
            var same = fresh.size === disliked.size && Array.from(fresh).every(function (id) { return disliked.has(id); });
            if (!same) {
                disliked = fresh;
                renderAll();
                guardQueue();
            }
        }).catch(function () { /* the next round tries again */ });
    }

    function subscribe() {
        var api = client();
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

    // ------------------------------------------------------------------ toggle

    function toggle(id) {
        var api = client();
        if (!api || !userId) {
            return Promise.resolve();
        }
        var key = core.normalizeId(id);
        var was = disliked.has(key);
        if (was) {
            disliked.delete(key);
        } else {
            disliked.add(key);
        }
        renderAll();
        var request = was ? api.clearUserItemRating(userId, id) : api.updateUserItemRating(userId, id, false);
        return Promise.resolve(request).then(function () {
            if (!was) {
                onDisliked(key);
            }
            guardQueue();
        }).catch(function (error) {
            if (was) {
                disliked.add(key);
            } else {
                disliked.delete(key);
            }
            renderAll();
            toast(format(texts.failed, (error && error.status) || (error && error.message) || '?'));
        });
    }

    // ------------------------------------------------------------------ buttons

    function buttonTitle(id) {
        return isDisliked(id) ? texts.removeDislike : texts.dislike;
    }

    function updateButton(button) {
        var id = button.getAttribute('data-dislike-id');
        var active = isDisliked(id);
        var icon = button.querySelector('.material-icons');
        if (icon) {
            icon.classList.toggle('ratingbutton-icon-withrating', active);
        }
        button.setAttribute('title', buttonTitle(id));
        button.setAttribute('aria-label', buttonTitle(id));
        button.setAttribute('aria-pressed', active ? 'true' : 'false');
    }

    function makeButton(heart) {
        var button = document.createElement('button');
        button.type = 'button';
        button.className = (heart.className || '').replace(/\bemby-ratingbutton\b/, '').trim() + ' dislikeButton';
        button.setAttribute('data-dislike-id', heart.getAttribute('data-id'));
        var icon = document.createElement('span');
        icon.className = 'material-icons thumb_down';
        icon.setAttribute('aria-hidden', 'true');
        button.appendChild(icon);
        button.addEventListener('click', function (event) {
            event.preventDefault();
            event.stopPropagation();
            toggle(button.getAttribute('data-dislike-id'));
        });
        updateButton(button);
        return button;
    }

    function renderButtons() {
        if (!settings || !settings.showButtons) {
            return;
        }
        var hearts = document.querySelectorAll('button[is="emby-ratingbutton"][data-itemtype="Audio"]');
        Array.prototype.forEach.call(hearts, function (heart) {
            var id = heart.getAttribute('data-id');
            var next = heart.nextElementSibling;
            if (next && next.classList.contains('dislikeButton')) {
                if (next.getAttribute('data-dislike-id') !== id) {
                    next.setAttribute('data-dislike-id', id); // the heart was reused for another item
                }
                return;
            }
            heart.insertAdjacentElement('afterend', makeButton(heart));
        });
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

    function rememberTarget(event) {
        var node = event.target;
        if (!node || !node.closest) {
            return;
        }
        var id = null;
        var row = node.closest('[data-id][data-type="Audio"], [data-id][data-itemtype="Audio"], [data-id][data-mediatype="Audio"]');
        if (row) {
            id = row.getAttribute('data-id');
        } else if (node.closest('.nowPlayingBar, .nowPlayingPage, .remoteControlContent')) {
            var heart = document.querySelector('.nowPlayingBar button[is="emby-ratingbutton"][data-itemtype="Audio"], .nowPlayingPage button[is="emby-ratingbutton"][data-itemtype="Audio"]');
            id = heart && heart.getAttribute('data-id');
        }
        menuTarget = id ? { id: id, time: Date.now() } : null;
    }

    function currentTarget() {
        return menuTarget && Date.now() - menuTarget.time < TARGET_MEMORY_MS ? menuTarget.id : null;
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
        var id = currentTarget();
        if (!core.isItemMenu(commands) || !id) {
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
            label.textContent = buttonTitle(id);
        }
        entry.addEventListener('click', function () { toggle(id); });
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
                if (settings && settings.enableQueueGuard && options && Array.isArray(options.items)) {
                    var items = core.filterBulkItems(options, isDisliked);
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
        if (window.Events && typeof window.Events.on === 'function') {
            window.Events.on(p, 'playbackstart', function () { guardQueue(); });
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
    // D10 (b): the entry that plays next is removed from the queue while it is disliked. The current entry stays.
    function guardQueue() {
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
                if (!isAudio(entry) || !isDisliked(entry.Id) || !entry.PlaylistItemId) {
                    return null;
                }
                return Promise.resolve(player.removeFromPlaylist([entry.PlaylistItemId])).then(function () { return step(rounds - 1); });
            });
        }
        return Promise.resolve(player.getPlaylist()).then(function (list) {
            return step((list || []).length);
        }).catch(function (error) {
            console.warn(LOG, 'queue guard failed', error);
        }).then(function () { guarding = false; });
    }

    // D11: disliking the track that plays moves on to the next entry.
    function onDisliked(key) {
        if (!player || !settings || !settings.skipCurrentOnDislike || !isLocalPlayback()) {
            return;
        }
        try {
            Promise.resolve(player.getPlaylist()).then(function (list) {
                list = list || [];
                var current = player.getCurrentPlaylistIndex();
                var entry = list[current];
                var mode = typeof player.getRepeatMode === 'function' ? player.getRepeatMode() : 'RepeatNone';
                if (entry && core.normalizeId(entry.Id) === key && core.nextIndex(current, list.length, mode) !== null) {
                    player.nextTrack();
                }
            });
        } catch (error) {
            console.warn(LOG, 'could not skip the disliked track', error);
        }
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
        document.addEventListener('click', rememberTarget, true);
        document.addEventListener('contextmenu', rememberTarget, true);
        document.addEventListener('viewshow', function () { load(); refresh(); });
        document.addEventListener('visibilitychange', refresh);
        setInterval(refresh, 20000);
        new MutationObserver(renderAll).observe(document.body, { childList: true, subtree: true });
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
