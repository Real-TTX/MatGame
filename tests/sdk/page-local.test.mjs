import assert from 'node:assert/strict';
import { test } from 'node:test';

globalThis.window = {};
const { host, storage } = await import('../../sdk/js/host.js');
const { LocalTransport } = await import('../../sdk/js/transport.js');
const { ApiError } = await import('../../sdk/js/session.js');

// a page local game as a game brings it (the shapes of MatGame.Local.ILocalGame)
class Counter {
    async start(local) {
        this.host = local;
        this.saved = await local.data.load({ count: 0 });
    }
    request(method, path) {
        if (method === 'GET' && path === '/count') return { status: 200, body: { count: this.saved.count, player: this.host.playerName } };
        return { status: 404, body: { error: 'Unbekannte Route.' } };
    }
    async invoke(method, args) {
        if (method !== 'Add') throw new Error('Unbekannter Befehl.');
        this.saved.count += args[0];
        await this.host.data.save(this.saved);
        this.host.emit('Changed', this.saved);
        return this.saved;
    }
}

function install(t, info) {
    const data = new Map();
    t.mock.method(host, 'info', async () => info);
    t.mock.method(storage, 'get', async (key, fallback) => data.has(key) ? structuredClone(data.get(key)) : fallback);
    t.mock.method(storage, 'set', async (key, value) => { data.set(key, structuredClone(value)); });
    return data;
}

test('a shell without its own offline side runs the page local game, with the API, hub methods, events and saved data', async t => {
    const data = install(t, { kind: 'mobile', platform: 'ios', local: 'page' });
    data.set('offline.counter', { name: 'Ada' });
    let starts = 0;
    const transport = new LocalTransport({ game: 'counter', page: () => { starts++; return new Counter(); } });
    const events = [];
    transport.on('Changed', value => events.push(value));

    assert.deepEqual(await transport.request('GET', '/count'), { count: 0, player: 'Ada' });
    const result = await transport.invoke('Add', 3);
    assert.deepEqual(result, { count: 3 });
    result.count = 99; // answers are copies, as through a bridge
    assert.deepEqual(await transport.invoke('Add', 1), { count: 4 });
    assert.deepEqual(events.map(e => e.count), [3, 4]);
    assert.deepEqual(data.get('local.counter'), { count: 4 });
    assert.equal(starts, 1);

    await assert.rejects(transport.request('GET', '/nothing'), e => e instanceof ApiError && e.status === 404 && e.message === 'Unbekannte Route.');
    await assert.rejects(transport.invoke('Jump'), /Unbekannter Befehl/);
});

test('the guest name falls back to Gast and starts that run at once share one start', async t => {
    install(t, { kind: 'mobile', local: 'page' });
    let starts = 0;
    const transport = new LocalTransport({ game: 'counter', page: () => { starts++; return new Counter(); } });
    const [a, b] = await Promise.all([transport.request('GET', '/count'), transport.request('GET', '/count')]);
    assert.equal(a.player, 'Gast');
    assert.equal(b.count, 0);
    assert.equal(starts, 1);
});
