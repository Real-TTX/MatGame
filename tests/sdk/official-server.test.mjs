import assert from 'node:assert/strict';
import { test } from 'node:test';

globalThis.window = {};
const { host, secure, storage } = await import('../../sdk/js/host.js');
const { servers, PUBLIC_SERVER, tokenKey } = await import('../../sdk/js/servers.js');
const oldest = 'https://games.matthix.de';
const previous = 'https://games.rltx.de';
const official = 'https://games.matcloud.info';
const personal = 'https://games.example.net';

function install(t, state, defaultServer = official, tokens = {}, facts = {}) {
    host.kind = 'desktop';
    t.mock.method(host, 'info', async () => ({ defaultServer, ...facts }));
    t.mock.method(storage, 'get', async () => structuredClone(state));
    t.mock.method(secure, 'get', async key => tokens[key] ?? null);
    t.mock.method(secure, 'set', async (key, value) => { tokens[key] = value; });
    t.mock.method(secure, 'remove', async key => { delete tokens[key]; });
    return t.mock.method(storage, 'set', async (_, next) => { state = structuredClone(next); });
}

/** The masters behind fetch: `documents[address]` is the discovery document of one, without an entry it does not answer. */
function masters(t, documents) {
    const asked = [];
    t.mock.method(globalThis, 'fetch', async url => {
        const address = url.replace('/.well-known/matgame', '');
        asked.push(address);
        if (!documents[address]) throw new TypeError('Load failed');
        return { ok: true, status: 200, json: async () => ({ kind: 'matgame', protocol: 1, name: 'MatGame', games: [], ...documents[address] }) };
    });
    return asked;
}

test('the public address is games.matcloud.info', () => {
    assert.equal(PUBLIC_SERVER, official);
});

for (const old of [oldest, previous]) {
    test('upgrading from ' + old + ' preserves other servers and merges a duplicate of the new official address', async t => {
        const write = install(t, { current: old, list: [
            { url: old, builtIn: true, name: 'Alter Name' },
            { url: official, builtIn: false, name: 'Mein Name' },
            { url: personal, builtIn: false }
        ] });
        assert.equal(await servers.current(), official);
        const list = await servers.list();
        assert.deepEqual(list.map(s => s.url), [official, personal]);
        assert.equal(list[0].name, 'Mein Name');
        assert.equal(list[0].builtIn, true);
        assert.equal(write.mock.callCount(), 1);
    });

    test('upgrading from ' + old + ' takes the sign-in along', async t => {
        const tokens = { [tokenKey(old)]: 'device-token', [tokenKey(personal)]: 'other' };
        install(t, { current: old, list: [{ url: old, builtIn: true, name: 'MatGame' }, { url: personal, builtIn: false }] }, official, tokens);
        assert.equal(await servers.current(), official);
        assert.deepEqual(tokens, { [tokenKey(official)]: 'device-token', [tokenKey(personal)]: 'other' });
    });
}

test('a sign-in the new address already has wins', async t => {
    const tokens = { [tokenKey(previous)]: 'old', [tokenKey(official)]: 'new' };
    install(t, { current: previous, list: [{ url: previous, builtIn: true }, { url: official, builtIn: false }] }, official, tokens);
    await servers.list();
    assert.deepEqual(tokens, { [tokenKey(official)]: 'new' });
});

for (const current of [null, personal]) {
    test('keeps the previous selection ' + current, async t => {
        install(t, { current, list: [{ url: previous, builtIn: true }, { url: personal, builtIn: false }] });
        assert.equal(await servers.current(), current);
        assert.equal((await servers.list())[0].url, official);
    });
}

for (const [defaultServer, builtIn] of [[personal, true], [official, false]]) {
    test('keeps explicit addresses for ' + defaultServer + ', builtIn=' + builtIn, async t => {
        const write = install(t, { current: previous, list: [{ url: previous, builtIn }] }, defaultServer);
        assert.equal(await servers.current(), previous);
        assert.equal(write.mock.callCount(), 0);
    });
}

test('following "moved" takes the entry, the choice and the sign-in along', async t => {
    const tokens = { [tokenKey(personal)]: 'device-token' };
    let state = { current: personal, list: [{ url: personal, builtIn: false, name: 'Daheim' }] };
    host.kind = 'desktop';
    t.mock.method(host, 'info', async () => ({ defaultServer: official }));
    t.mock.method(storage, 'get', async () => structuredClone(state));
    t.mock.method(storage, 'set', async (_, next) => { state = structuredClone(next); });
    t.mock.method(secure, 'get', async key => tokens[key] ?? null);
    t.mock.method(secure, 'set', async (key, value) => { tokens[key] = value; });
    t.mock.method(secure, 'remove', async key => { delete tokens[key]; });
    await servers.replace(personal, 'https://games.example.org');
    assert.equal(state.current, 'https://games.example.org');
    assert.deepEqual(state.list.map(s => s.url), ['https://games.example.org']);
    assert.deepEqual(tokens, { [tokenKey('https://games.example.org')]: 'device-token' });
});

const [a, b, c] = ['https://a.example.net', 'https://b.example.net', 'https://c.example.net'];
const fixed = { fixedServer: true };

test('an app with a fixed master plays at its built-in address, whatever an earlier build has stored', async t => {
    const tokens = { [tokenKey(a)]: 'of-a' };
    const write = install(t, { current: a, list: [{ url: a, builtIn: true, name: 'Test' }] }, b, tokens, fixed);
    assert.equal(await servers.current(), b);
    assert.equal(await servers.current(), b);
    assert.equal(write.mock.callCount(), 1);
    assert.deepEqual((await servers.list()).map(s => s.url), [a, b]);
    // another master, other accounts: its sign-in stays its own
    assert.deepEqual(tokens, { [tokenKey(a)]: 'of-a' });
});

test('an app with a fixed master has no "offline" that a player chose', async t => {
    install(t, { current: null, list: [] }, b, {}, fixed);
    assert.equal(await servers.current(), b);
});

test('a fixed master that moved stays there at the next start, over several moves and back again', async t => {
    const tokens = { [tokenKey(a)]: 'device-token' };
    install(t, { current: a, list: [{ url: a, builtIn: true, name: 'MatGame' }] }, a, tokens, fixed);
    const documents = { [a]: { moved: b }, [b]: {} };
    masters(t, documents);
    assert.equal((await servers.discover(a)).url, b);
    assert.equal(await servers.current(), b);
    Object.assign(documents, { [b]: { moved: c }, [c]: {} });
    assert.equal((await servers.discover(b)).url, c);
    assert.equal(await servers.current(), c);
    assert.deepEqual(tokens, { [tokenKey(c)]: 'device-token' });
    Object.assign(documents, { [c]: { moved: a }, [a]: {} });
    assert.equal((await servers.discover(c)).url, a);
    assert.equal(await servers.current(), a);
    assert.deepEqual((await servers.list()).map(s => s.url), [a]);
    assert.deepEqual(tokens, { [tokenKey(a)]: 'device-token' });
});

test('an app whose player chooses the master keeps the choice', async t => {
    const write = install(t, { current: a, list: [{ url: a, builtIn: false }] }, b);
    assert.equal(await servers.current(), a);
    assert.equal(write.mock.callCount(), 0);
});

test('a new address counts only once it has answered: until then nothing moves', async t => {
    const tokens = { [tokenKey(a)]: 'device-token' };
    const write = install(t, { current: a, list: [{ url: a, builtIn: true, name: 'Alt' }] }, a, tokens, fixed);
    const documents = { [a]: { name: 'Alt', moved: b } };
    const asked = masters(t, documents);
    const doc = await servers.discover(a);
    // the old address still plays, and the answer says that there is something left to do
    assert.deepEqual([doc.url, doc.name, doc.moved], [a, 'Alt', b]);
    assert.deepEqual(asked, [a, b]);
    assert.equal(write.mock.callCount(), 0);
    assert.equal(await servers.current(), a);
    assert.deepEqual(tokens, { [tokenKey(a)]: 'device-token' });
    documents[b] = { name: 'Neu' };
    const next = await servers.discover(a);
    assert.deepEqual([next.url, next.name, next.moved], [b, 'Neu', null]);
    assert.equal(await servers.current(), b);
    assert.deepEqual((await servers.list()).map(s => [s.url, s.name]), [[b, 'Neu']]);
    assert.deepEqual(tokens, { [tokenKey(b)]: 'device-token' });
});

for (const [what, moved] of [['its own address', `${a}/`], ['no address at all', 'https://'], ['nothing', null], ['an empty text', ' ']]) {
    test('a master that says it moved to ' + what + ' stays where it is', async t => {
        install(t, { current: a, list: [{ url: a, builtIn: true }] }, a, {}, fixed);
        const asked = masters(t, { [a]: { moved } });
        const doc = await servers.discover(a);
        assert.deepEqual([doc.url, doc.moved], [a, null]);
        assert.deepEqual(asked, [a]);
        assert.equal(await servers.current(), a);
    });
}

test('a master that is newer than the app says so in a way the game can tell apart', async t => {
    install(t, { current: a, list: [{ url: a, builtIn: true }] }, a, {}, fixed);
    masters(t, { [a]: { protocol: 2 }, [b]: { protocol: 0 } });
    await assert.rejects(servers.discover(a), e => e.update === true && /Bitte die App aktualisieren/.test(e.message));
    await assert.rejects(servers.discover(b), e => !e.update && /zu alt/.test(e.message));
});
