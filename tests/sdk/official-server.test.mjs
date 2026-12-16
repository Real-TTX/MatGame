import assert from 'node:assert/strict';
import { test } from 'node:test';

globalThis.window = {};
const { host, secure, storage } = await import('../../sdk/js/host.js');
const { servers, PUBLIC_SERVER, tokenKey } = await import('../../sdk/js/servers.js');
const oldest = 'https://games.matthix.de';
const previous = 'https://games.rltx.de';
const official = 'https://games.matcloud.info';
const personal = 'https://games.example.net';

function install(t, state, defaultServer = official, tokens = {}) {
    host.kind = 'desktop';
    t.mock.method(host, 'info', async () => ({ defaultServer }));
    t.mock.method(storage, 'get', async () => structuredClone(state));
    t.mock.method(secure, 'get', async key => tokens[key] ?? null);
    t.mock.method(secure, 'set', async (key, value) => { tokens[key] = value; });
    t.mock.method(secure, 'remove', async key => { delete tokens[key]; });
    return t.mock.method(storage, 'set', async (_, next) => { state = structuredClone(next); });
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
