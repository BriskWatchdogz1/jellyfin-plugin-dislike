import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const core = createRequire(import.meta.url)(path.join(here, '../../src/Jellyfin.Plugin.Dislike/Web/client.js'));

const ID_A = '11111111-1111-1111-1111-111111111111';
const ID_B = '22222222222222222222222222222222';

test('applyUserDataChanges: false adds', () => {
    const set = new Set();
    assert.equal(core.applyUserDataChanges(set, [{ ItemId: ID_A, Likes: false }]), true);
    assert.ok(set.has('11111111111111111111111111111111'));
});

test('applyUserDataChanges: true, null and a missing value remove', () => {
    for (const likes of [true, null, undefined]) {
        const set = new Set([core.normalizeId(ID_A), core.normalizeId(ID_B)]);
        const entry = { ItemId: ID_A };
        if (likes !== undefined) entry.Likes = likes;
        assert.equal(core.applyUserDataChanges(set, [entry]), true);
        assert.deepEqual([...set], [core.normalizeId(ID_B)]);
    }
});

test('applyUserDataChanges: unknown ids and entries without an id change nothing', () => {
    const set = new Set([core.normalizeId(ID_B)]);
    assert.equal(core.applyUserDataChanges(set, [{ ItemId: ID_A, Likes: true }, { Likes: false }, null]), false);
    assert.deepEqual([...set], [core.normalizeId(ID_B)]);
    assert.equal(core.applyUserDataChanges(set, [{ ItemId: ID_B, Likes: false }]), false); // already in
    assert.equal(core.applyUserDataChanges(set, undefined), false);
});

test('nextIndex: no repeat', () => {
    assert.equal(core.nextIndex(0, 3, 'RepeatNone'), 1);
    assert.equal(core.nextIndex(1, 3, 'RepeatNone'), 2);
    assert.equal(core.nextIndex(2, 3, 'RepeatNone'), null);
    assert.equal(core.nextIndex(0, 1, 'RepeatNone'), null);
    assert.equal(core.nextIndex(0, 3, undefined), 1);
});

test('nextIndex: repeat all wraps', () => {
    assert.equal(core.nextIndex(0, 3, 'RepeatAll'), 1);
    assert.equal(core.nextIndex(2, 3, 'RepeatAll'), 0);
    assert.equal(core.nextIndex(0, 1, 'RepeatAll'), null);
});

test('nextIndex: repeat one stays', () => {
    assert.equal(core.nextIndex(0, 3, 'RepeatOne'), null);
    assert.equal(core.nextIndex(2, 3, 'RepeatOne'), null);
});

test('nextIndex: invalid positions', () => {
    assert.equal(core.nextIndex(-1, 3, 'RepeatNone'), null);
    assert.equal(core.nextIndex(0, 0, 'RepeatNone'), null);
    assert.equal(core.nextIndex(5, 3, 'RepeatNone'), null);
});

const song = (id) => ({ Id: id, Type: 'Audio' });
const disliked = (...ids) => (item) => ids.includes(item.Id);

test('filterBulkItems: calls that are not bulk calls stay unchanged', () => {
    assert.equal(core.filterBulkItems(undefined, disliked()), undefined);
    const none = { startIndex: 0 };
    assert.equal(core.filterBulkItems(none, disliked('a')), undefined);
    const one = { items: [song('a')] };
    assert.equal(core.filterBulkItems(one, disliked('a')), one.items);
    const empty = { items: [] };
    assert.equal(core.filterBulkItems(empty, disliked('a')), empty.items);
});

test('filterBulkItems: a numeric start index, also 0, leaves the list alone', () => {
    for (const startIndex of [0, 2]) {
        const options = { items: [song('a'), song('b'), song('c')], startIndex };
        assert.equal(core.filterBulkItems(options, disliked('a')), options.items);
    }
});

test('filterBulkItems: disliked audio entries are dropped, order kept', () => {
    const options = { items: [song('a'), song('b'), song('c'), song('d')] };
    assert.deepEqual(core.filterBulkItems(options, disliked('b', 'd')).map((i) => i.Id), ['a', 'c']);
});

test('filterBulkItems: other item types are kept', () => {
    const options = { items: [song('a'), { Id: 'b', Type: 'Episode' }, { Id: 'c', MediaType: 'Audio' }] };
    assert.deepEqual(core.filterBulkItems(options, disliked('a', 'b', 'c')).map((i) => i.Id), ['b']);
});

test('filterBulkItems: nothing disliked or everything disliked leaves the original', () => {
    const options = { items: [song('a'), song('b')] };
    assert.equal(core.filterBulkItems(options, disliked()), options.items);
    assert.equal(core.filterBulkItems(options, disliked('a', 'b')), options.items);
});

test('filterBulkItems: ids are never touched', () => {
    const options = { ids: ['a', 'b'], items: [song('a'), song('b'), song('c')] };
    assert.equal(core.filterBulkItems(options, disliked('a')), options.items);
    const idsOnly = { ids: ['a', 'b'] };
    assert.equal(core.filterBulkItems(idsOnly, disliked('a')), undefined);
});

test('isItemMenu', () => {
    assert.equal(core.isItemMenu(['addtoplaylist', 'delete']), true);
    assert.equal(core.isItemMenu(['stopPlayback']), true);
    assert.equal(core.isItemMenu(['sortbyname', 'sortbydate']), false);
    assert.equal(core.isItemMenu([]), false);
    assert.equal(core.isItemMenu(undefined), false);
});

test('texts: English and German, English for anything else', () => {
    assert.equal(core.texts('en-US').dislike, 'Dislike');
    assert.equal(core.texts('en-US').removeDislike, 'Remove dislike');
    assert.equal(core.texts('de-DE').dislike, 'Gef\u00e4llt mir nicht');
    assert.equal(core.texts('de').removeDislike, 'Abneigung entfernen');
    assert.equal(core.texts('en').dislikeAlbum, 'Dislike album');
    assert.equal(core.texts('en').removeDislikeAlbum, 'Remove album dislike');
    assert.equal(core.texts('en').dislikeArtist, 'Dislike artist');
    assert.equal(core.texts('en').removeDislikeArtist, 'Remove artist dislike');
    assert.equal(core.texts('de-AT').dislikeAlbum, 'Album gef\u00e4llt mir nicht');
    assert.equal(core.texts('de').removeDislikeAlbum, 'Album-Abneigung entfernen');
    assert.equal(core.texts('de').dislikeArtist, 'K\u00fcnstler gef\u00e4llt mir nicht');
    assert.equal(core.texts('de').removeDislikeArtist, 'K\u00fcnstler-Abneigung entfernen');
    assert.equal(core.texts('fr-FR').dislike, 'Dislike');
    assert.equal(core.texts(undefined).dislike, 'Dislike');
});

test('unfavouriteIds lists disliked entries that are not favourites', () => {
    const list = [
        { ItemId: 'AA-BB', Likes: false, IsFavorite: false },
        { ItemId: 'cc', Likes: false },
        { ItemId: 'dd', Likes: false, IsFavorite: true },
        { ItemId: 'ee', IsFavorite: true },
        { Likes: false },
        null
    ];
    assert.deepEqual(core.unfavouriteIds(list), ['aabb', 'cc']);
    assert.deepEqual(core.unfavouriteIds(undefined), []);
});

// ---------------------------------------------------------------- albums and artists

const A1 = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const A2 = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const R1 = 'cccccccc-cccc-cccc-cccc-cccccccccccc';
const R2 = 'dddddddd-dddd-dddd-dddd-dddddddddddd';
const R3 = 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee';
const n = core.normalizeId;

function state(extra = {}) {
    return {
        songs: new Set(), albums: new Set(), artists: new Set(), twins: new Map(), protectedIds: new Set(),
        favOverride: new Map(), scope: 'AlbumOrMainArtist', containers: true, exempt: new Set(), ...extra
    };
}

const track = (id, extra = {}) => ({ Id: id, Type: 'Audio', ...extra });
// Album artist R1, main artist R1, guest R2.
const withGuest = { AlbumId: A1, AlbumArtists: [{ Name: 'Lead', Id: R1 }], Artists: ['Lead', 'Guest'], ArtistItems: [{ Name: 'Lead', Id: R1 }, { Name: 'Guest', Id: R2 }] };
// Album artist R3, main artist R2 (a guest of the other album).
const mainIsR2 = { AlbumId: A2, AlbumArtists: [{ Name: 'Various', Id: R3 }], Artists: ['Guest', 'Lead'], ArtistItems: [{ Name: 'Lead', Id: R1 }, { Name: 'Guest', Id: R2 }] };

test('kindOfType', () => {
    assert.equal(core.kindOfType('Audio'), 'song');
    assert.equal(core.kindOfType('MusicAlbum'), 'album');
    assert.equal(core.kindOfType('MusicArtist'), 'artist');
    assert.equal(core.kindOfType('Playlist'), null);
    assert.equal(core.kindOfType(undefined), null);
    assert.equal(core.kindOfType('toString'), null);
});

test('artistKey: a twin maps to the rated id, anything else to itself, dashes removed', () => {
    const twins = new Map([[n(R2), n(R1)]]);
    assert.equal(core.artistKey(R2, twins), n(R1));
    assert.equal(core.artistKey(R3, twins), n(R3));
    assert.equal(core.artistKey(R3, undefined), n(R3));
    assert.equal(core.artistKey(R1, twins), n(R1));
});

test('countingArtistIds: the three scopes', () => {
    assert.deepEqual(core.countingArtistIds(withGuest, 'AlbumArtist'), [n(R1)]);
    assert.deepEqual(core.countingArtistIds(withGuest, 'AlbumOrMainArtist'), [n(R1), n(R1)]);
    assert.deepEqual(core.countingArtistIds(mainIsR2, 'AlbumOrMainArtist'), [n(R3), n(R2)]);
    assert.deepEqual(core.countingArtistIds(withGuest, 'AnyArtist'), [n(R1), n(R1), n(R2)]);
});

test('countingArtistIds: main artist by name with a fallback to the first artist item; missing fields give nothing', () => {
    const entry = { AlbumArtists: [], Artists: ['Unknown Name'], ArtistItems: [{ Name: 'X', Id: R2 }, { Name: 'Y', Id: R3 }] };
    assert.deepEqual(core.countingArtistIds(entry, 'AlbumOrMainArtist'), [n(R2)]);
    assert.deepEqual(core.countingArtistIds({}, 'AnyArtist'), []);
    assert.deepEqual(core.countingArtistIds(null, 'AnyArtist'), []);
    assert.deepEqual(core.countingArtistIds({ Artists: ['a'] }, 'AlbumOrMainArtist'), []);
});

test('isExcluded: a song disliked one by one', () => {
    assert.equal(core.isExcluded(track('s1'), state({ songs: new Set(['s1']) })), true);
    assert.equal(core.isExcluded(track('s2'), state({ songs: new Set(['s1']) })), false);
});

test('isExcluded: an entry that is not audio and a missing entry', () => {
    const st = state({ albums: new Set([n(A1)]) });
    assert.equal(core.isExcluded({ Id: 'e1', Type: 'Episode', AlbumId: A1 }, st), false);
    assert.equal(core.isExcluded(null, st), false);
    assert.equal(core.isExcluded({}, st), false);
});

test('isExcluded: a disliked album', () => {
    const st = state({ albums: new Set([n(A1)]) });
    assert.equal(core.isExcluded(track('s1', withGuest), st), true);
    assert.equal(core.isExcluded(track('s2', mainIsR2), st), false);
});

test('isExcluded: protected by the list, by a click, and the click that removes a heart', () => {
    const st = state({ albums: new Set([n(A1)]), protectedIds: new Set(['s1']) });
    assert.equal(core.isExcluded(track('s1', withGuest), st), false);
    st.favOverride.set('s1', false);
    assert.equal(core.isExcluded(track('s1', withGuest), st), true);
    const st2 = state({ albums: new Set([n(A1)]) });
    st2.favOverride.set('s1', true);
    assert.equal(core.isExcluded(track('s1', withGuest), st2), false);
});

test('isExcluded: a song disliked one by one beats the protection', () => {
    assert.equal(core.isExcluded(track('s1', withGuest), state({ songs: new Set(['s1']), protectedIds: new Set(['s1']) })), true);
});

test('isExcluded: an artist as album artist, as main artist, as guest', () => {
    const lead = state({ artists: new Set([n(R1)]) });
    assert.equal(core.isExcluded(track('s1', withGuest), lead), true);
    const guest = state({ artists: new Set([n(R2)]) });
    assert.equal(core.isExcluded(track('s1', withGuest), guest), false);
    assert.equal(core.isExcluded(track('s1', withGuest), { ...guest, scope: 'AnyArtist' }), true);
    assert.equal(core.isExcluded(track('s2', mainIsR2), guest), true);
    assert.equal(core.isExcluded(track('s2', mainIsR2), { ...guest, scope: 'AlbumArtist' }), false);
});

test('isExcluded: the id of a twin in the entry counts for the rated artist', () => {
    const st = state({ artists: new Set([n(R1)]), twins: new Map([[n(R2), n(R1)]]) });
    assert.equal(core.isExcluded(track('s1', mainIsR2), st), true); // main artist R2 is a twin of R1
});

test('isExcluded: the container switch off disables albums and artists, not songs', () => {
    const st = state({ albums: new Set([n(A1)]), artists: new Set([n(R1)]), songs: new Set(['s2']), containers: false });
    assert.equal(core.isExcluded(track('s1', withGuest), st), false);
    assert.equal(core.isExcluded(track('s2', withGuest), st), true);
});

test('isExcluded: an exempt album, also against an artist dislike of its songs', () => {
    const st = state({ albums: new Set([n(A1)]), artists: new Set([n(R1)]), exempt: new Set([n(A1)]) });
    assert.equal(core.isExcluded(track('s1', withGuest), st), false);
    assert.equal(core.isExcluded(track('s2', { ...mainIsR2, ArtistItems: [{ Name: 'Guest', Id: R1 }], Artists: ['Guest'] }), st), true);
});

test('isExcluded: an exempt artist by rated id and by twin id, a disliked album still excludes', () => {
    const base = { artists: new Set([n(R1)]), twins: new Map([[n(R2), n(R1)]]) };
    assert.equal(core.isExcluded(track('s1', withGuest), state({ ...base, exempt: new Set([n(R1)]) })), false);
    assert.equal(core.isExcluded(track('s1', withGuest), state({ ...base, exempt: new Set([n(R2)]) })), false);
    assert.equal(core.isExcluded(track('s1', withGuest), state({ ...base, exempt: new Set([n(R3)]) })), true);
    assert.equal(core.isExcluded(track('s1', withGuest), state({ ...base, albums: new Set([n(A1)]), exempt: new Set([n(R1)]) })), true);
});

test('isExcluded: an entry without album and artist fields is not excluded by containers', () => {
    assert.equal(core.isExcluded(track('s1'), state({ albums: new Set([n(A1)]), artists: new Set([n(R1)]) })), false);
});

test('excludedByChange: a new dislike of the song, its album or its artist excludes it', () => {
    const before = state();
    assert.equal(core.excludedByChange(track('s1', withGuest), before, state({ songs: new Set(['s1']) })), true);
    assert.equal(core.excludedByChange(track('s1', withGuest), before, state({ albums: new Set([n(A1)]) })), true);
    assert.equal(core.excludedByChange(track('s1', withGuest), before, state({ artists: new Set([n(R1)]) })), true);
});

test('excludedByChange: no skip when it was excluded before, is not excluded now, or another song was disliked', () => {
    const disliked = state({ songs: new Set(['s1']) });
    assert.equal(core.excludedByChange(track('s1'), disliked, state({ songs: new Set(['s1', 's2']) })), false);
    assert.equal(core.excludedByChange(track('s1'), state(), state({ songs: new Set(['s2']) })), false);
    assert.equal(core.excludedByChange(track('s1'), disliked, state()), false);
    assert.equal(core.excludedByChange(null, state(), disliked), false);
});

test('excludedByChange: a heart protects, and a heart taken back alone does not skip', () => {
    const album = { albums: new Set([n(A1)]) };
    assert.equal(core.excludedByChange(track('s1', withGuest), state(), state({ ...album, protectedIds: new Set(['s1']) })), false);
    const hearted = state({ ...album, protectedIds: new Set(['s1']) });
    assert.equal(core.excludedByChange(track('s1', withGuest), hearted, state(album)), false);
});

test('excludedByChange: an album played on purpose is not skipped', () => {
    const exempt = new Set([n(A1)]);
    assert.equal(core.excludedByChange(track('s1', withGuest), state({ exempt }), state({ albums: new Set([n(A1)]), exempt })), false);
});

test('commonAlbumId', () => {
    assert.equal(core.commonAlbumId([track('a', { AlbumId: A1 }), track('b', { AlbumId: A1 })]), n(A1));
    assert.equal(core.commonAlbumId([track('a', { AlbumId: A1 }), track('b', { AlbumId: A2 })]), null);
    assert.equal(core.commonAlbumId([track('a', { AlbumId: A1 }), track('b')]), null);
    assert.equal(core.commonAlbumId([track('a', { AlbumId: A1 }), { Id: 'e', Type: 'Episode' }]), n(A1));
    assert.equal(core.commonAlbumId([]), null);
    assert.equal(core.commonAlbumId(undefined), null);
    assert.equal(core.commonAlbumId([{ Id: 'e', Type: 'Episode' }]), null);
});

test('singleContainerId', () => {
    assert.equal(core.singleContainerId({ items: [{ Id: A1, Type: 'MusicAlbum' }] }), n(A1));
    assert.equal(core.singleContainerId({ items: [{ Id: R1, Type: 'MusicArtist' }] }), n(R1));
    assert.equal(core.singleContainerId({ items: [{ Id: 's', Type: 'Audio' }] }), null);
    assert.equal(core.singleContainerId({ ids: [A1] }), n(A1));
    assert.equal(core.singleContainerId({ ids: [A1, A2] }), null);
    assert.equal(core.singleContainerId({ items: [{ Id: 's', Type: 'Audio' }], ids: [A1] }), n(A1));
    assert.equal(core.singleContainerId({}), null);
    assert.equal(core.singleContainerId(undefined), null);
});

test('stateFromResponse: both casings, missing fields, twins', () => {
    const pascal = core.stateFromResponse({ ItemIds: [ID_A], AlbumIds: [A1], ArtistIds: [R1], ArtistTwins: [{ Id: R2, RatedId: R1 }], ProtectedIds: ['s1'] });
    assert.deepEqual([...pascal.songs], [n(ID_A)]);
    assert.deepEqual([...pascal.albums], [n(A1)]);
    assert.deepEqual([...pascal.artists], [n(R1)]);
    assert.equal(pascal.twins.get(n(R2)), n(R1));
    assert.deepEqual([...pascal.protectedIds], ['s1']);
    const camel = core.stateFromResponse({ itemIds: [ID_A], albumIds: [A1], artistIds: [R1], artistTwins: [{ id: R2, ratedId: R1 }], protectedIds: ['s1'] });
    assert.ok(core.sameState(pascal, camel));
    const empty = core.stateFromResponse({});
    assert.equal(empty.songs.size + empty.albums.size + empty.artists.size + empty.twins.size + empty.protectedIds.size, 0);
    assert.equal(core.stateFromResponse(undefined).songs.size, 0);
});

test('sameState', () => {
    const a = core.stateFromResponse({ ItemIds: [ID_A], AlbumIds: [A1] });
    assert.ok(core.sameState(a, core.stateFromResponse({ ItemIds: [ID_A], AlbumIds: [A1] })));
    assert.ok(!core.sameState(a, core.stateFromResponse({ ItemIds: [ID_A] })));
    assert.ok(!core.sameState(a, core.stateFromResponse({ ItemIds: [ID_A], AlbumIds: [A1], ProtectedIds: ['x'] })));
    assert.ok(!core.sameState(a, core.stateFromResponse({ ItemIds: [ID_A], AlbumIds: [A1], ArtistTwins: [{ Id: R2, RatedId: R1 }] })));
    assert.ok(!core.sameState(core.stateFromResponse({ ArtistIds: [R1] }), core.stateFromResponse({ ArtistIds: [R2] })));
});

test('filterBulkItems works with an item predicate on the entry fields', () => {
    const st = state({ albums: new Set([n(A1)]) });
    const options = { items: [track('a', withGuest), track('b', mainIsR2), track('c', withGuest)] };
    const result = core.filterBulkItems(options, (item) => core.isExcluded(item, st));
    assert.deepEqual(result.map((i) => i.Id), ['b']);
});
