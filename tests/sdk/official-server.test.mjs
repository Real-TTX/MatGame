import assert from 'node:assert/strict';
import { test } from 'node:test';

globalThis.window = {};
const { host, storage } = await import('../../sdk/js/host.js');
const { servers } = await import('../../sdk/js/servers.js');
const previous = 'https://games.matthix.de';
const official = 'https://games.rltx.de';
const personal = 'https://games.example.net';

function install(t, state, defaultServer = official) {
    host.kind = 'desktop';
    t.mock.method(host, 'info', async () => ({ defaultServer }));
    t.mock.method(storage, 'get', async () => structuredClone(state));
    return t.mock.method(storage, 'set', async (_, next) => { state = structuredClone(next); });
}

test('upgrading preserves other servers and merges a duplicate of the new official address', async t => {
    const write = install(t, { current: previous, list: [
        { url: previous, builtIn: true, name: 'Alter Name' },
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
