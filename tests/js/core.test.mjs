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
const disliked = (...ids) => (id) => ids.includes(id);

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
    assert.equal(core.texts('de-DE').dislike, 'Gefällt mir nicht');
    assert.equal(core.texts('de').removeDislike, 'Abneigung entfernen');
    assert.equal(core.texts('fr-FR').dislike, 'Dislike');
    assert.equal(core.texts(undefined).dislike, 'Dislike');
});
