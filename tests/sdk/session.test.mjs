import assert from 'node:assert/strict';
import { test } from 'node:test';

// The page inside the iOS shell: the bridge answers like ios/MatGameShell, the master answers through fetch.
const page = new EventTarget();
const calls = [];
const secrets = new Map();
let info = {};
const emit = message => {
    const event = new Event('matgame-bridge');
    event.detail = JSON.stringify(message);
    page.dispatchEvent(event);
};
page.MatGameBridge = {
    postMessage(json) {
        const { id, target, method, args } = JSON.parse(json);
        calls.push([`${target}.${method}`, ...args]);
        let result = null;
        if (target === 'app' && method === 'info') result = info;
        if (target === 'secure' && method === 'get') result = secrets.get(args[0]) ?? null;
        if (target === 'secure' && method === 'set') secrets.set(...args);
        if (target === 'secure' && method === 'remove') secrets.delete(args[0]);
        queueMicrotask(() => emit({ id, ok: true, result }));
    },
};
globalThis.window = page;
const { host } = await import('../../sdk/js/host.js');
const { ApiError, Session } = await import('../../sdk/js/session.js');
const { servers } = await import('../../sdk/js/servers.js');
const { connect, isUpdateError } = await import('../../sdk/js/index.js');

const server = 'https://games.example.net';
const account = { id: 5, name: 'Ada' };
const json = (body, status = 200) => ({ ok: status < 400, status, json: async () => body });
const noNetwork = () => { throw new TypeError('Load failed'); };
const called = name => calls.filter(([method]) => method === name);

/** The master: `answers['/api/…']` is a function (called with the body) or a list of them, one per request. */
function master(t, answers, facts = {}) {
    calls.length = 0;
    secrets.clear();
    info = { platform: 'ios', game: 'kasse13', version: '1.0.0-1', defaultServer: server, ...facts };
    t.mock.method(host, 'info', async () => ({ kind: 'mobile', ...info }));
    const requests = [];
    t.mock.method(globalThis, 'fetch', async (url, { body } = {}) => {
        const path = new URL(url).pathname;
        requests.push({ path, body: body && JSON.parse(body) });
        const answer = answers[path];
        assert.ok(answer, `unexpected request ${url}`);
        return (Array.isArray(answer) ? answer.length > 1 ? answer.shift() : answer[0] : answer)(body && JSON.parse(body));
    });
    return requests;
}

const start = { code: 'ABCD-EFGH', deviceCode: 'secret', verifyUrl: `${server}/link?code=ABCD-EFGH`, interval: 1, expiresIn: 600 };
const pending = () => json({ pending: true }, 202);
const signIn = (t, polls, facts) => master(t, {
    '/api/matgame/device/start': () => json(start),
    '/api/matgame/device/poll': polls,
    '/api/matgame/session': () => json({ account }),
}, facts);

test('the sign-in shows the code, waits through a gap in the network and closes the page once it has the token', async t => {
    const requests = signIn(t, [pending, noNetwork, () => json(null, 503), () => json({ token: 'device-token', account })], { title: 'Kasse 13', device: 'iPad' });
    const session = new Session({ server });
    const codes = [];
    await session.deviceLogin({ onCode: details => codes.push(details) });
    assert.deepEqual(codes, [{ code: 'ABCD-EFGH', verifyUrl: start.verifyUrl }]);
    assert.deepEqual(called('app.openBrowser'), [['app.openBrowser', start.verifyUrl]]);
    assert.equal(called('app.closeBrowser').length, 1);
    assert.equal(session.account.id, 5);
    assert.equal(secrets.get(`token:${server}`), 'device-token');
    assert.deepEqual(requests[0].body, { device: { name: 'Kasse 13 · iPad', platform: 'ios', game: 'kasse13' } });
});

test('a shell that gives neither title nor device keeps the id of the game and the platform', async t => {
    const requests = signIn(t, () => json({ token: 'device-token', account }), { platform: 'windows', game: 'kingbee' });
    await new Session({ server }).deviceLogin();
    assert.equal(requests[0].body.device.name, 'kingbee · Windows');
});

test('a refused or expired code ends the sign-in and closes the page', async t => {
    signIn(t, () => json({ error: 'Die Anmeldung ist abgelaufen oder wurde abgelehnt.' }, 410));
    await assert.rejects(new Session({ server }).deviceLogin(), e => e.status === 410 && /abgelehnt/.test(e.message));
    assert.equal(called('app.closeBrowser').length, 1);
});

test('a player who closes the page without confirming ends the sign-in after two more questions', async t => {
    const requests = signIn(t, pending);
    const login = new Session({ server }).deviceLogin({ onCode: () => setTimeout(() => emit({ event: 'app', name: 'browserClosed', args: [] }), 50) });
    await assert.rejects(login, e => e instanceof ApiError && e.name === 'AbortError' && e.message === 'Abgebrochen.');
    assert.equal(requests.filter(r => r.path.endsWith('/poll')).length, 2);
});

test('a confirmation just before the page is closed still counts', async t => {
    signIn(t, [pending, () => json({ token: 'device-token', account })]);
    const session = new Session({ server });
    await session.deviceLogin({ onCode: () => setTimeout(() => emit({ event: 'app', name: 'browserClosed', args: [] }), 50) });
    assert.equal(session.account.id, 5);
});

test('aborting ends the wait at once, before the next question', async t => {
    const requests = signIn(t, pending);
    const controller = new AbortController();
    const login = new Session({ server }).deviceLogin({ signal: controller.signal, onCode: () => setTimeout(() => controller.abort(), 50) });
    const began = Date.now();
    await assert.rejects(login, /Abgebrochen/);
    assert.ok(Date.now() - began < 700, 'waited for the next question');
    assert.equal(requests.length, 1);
    await assert.rejects(new Session({ server }).deviceLogin({ signal: controller.signal }), /Abgebrochen/);
    assert.equal(called('app.openBrowser').length, 1);
});

/** Until `done()` holds: the page of the sign-in opens a few messages after its start. */
const until = async done => {
    for (let i = 0; i < 200 && !done(); i++) await new Promise(resolve => setTimeout(resolve, 5));
    assert.ok(done(), 'it never happened');
};
const closed = () => emit({ event: 'app', name: 'browserClosed', args: [] });

test('aborting takes the page away at once and only once, also while a question has no answer yet', async t => {
    let answer;
    const requests = signIn(t, () => new Promise(resolve => { answer = resolve; }));
    const controller = new AbortController();
    const login = new Session({ server }).deviceLogin({ signal: controller.signal });
    const ended = assert.rejects(login, e => e.name === 'AbortError');
    await until(() => answer);
    assert.equal(called('app.closeBrowser').length, 0);
    controller.abort();
    assert.equal(called('app.closeBrowser').length, 1);
    answer(pending());
    await ended;
    assert.equal(called('app.closeBrowser').length, 1);
    assert.equal(requests.filter(r => r.path.endsWith('/poll')).length, 1);
});

test('a cancelled sign-in whose last answer comes late leaves the page of the next one open', async t => {
    const waiting = [];
    signIn(t, () => new Promise(resolve => waiting.push(resolve)));
    const [first, next] = [new AbortController(), new AbortController()];
    t.after(() => next.abort());
    const cancelled = assert.rejects(new Session({ server }).deviceLogin({ signal: first.signal }), e => e.name === 'AbortError');
    await until(() => waiting.length === 1);
    closed();
    first.abort();
    const session = new Session({ server });
    const second = session.deviceLogin({ signal: next.signal });
    await until(() => called('app.openBrowser').length === 2);
    waiting[0](pending());
    await cancelled;
    assert.equal(called('app.closeBrowser').length, 0);
    await until(() => waiting.length === 2);
    waiting[1](json({ token: 'device-token', account }));
    await second;
    assert.equal(called('app.closeBrowser').length, 1);
    assert.equal(session.account.id, 5);
});

test('a sign-in that was broken off reports nothing else, however its last request ends', async t => {
    const aborted = e => e instanceof ApiError && e.name === 'AbortError' && e.message === 'Abgebrochen.';
    // before the code is there
    let fail;
    master(t, { '/api/matgame/device/start': () => new Promise((_, reject) => { fail = reject; }) });
    const early = new AbortController();
    const first = assert.rejects(new Session({ server }).deviceLogin({ signal: early.signal }), aborted);
    await until(() => fail);
    early.abort();
    fail(new TypeError('Load failed'));
    await first;
    // while the master thinks about a question
    let answer;
    signIn(t, () => new Promise(resolve => { answer = resolve; }));
    const late = new AbortController();
    const second = assert.rejects(new Session({ server }).deviceLogin({ signal: late.signal }), aborted);
    await until(() => answer);
    late.abort();
    answer(json({ error: 'Die Anmeldung ist abgelaufen oder wurde abgelehnt.' }, 410));
    await second;
});

test('a master that does not answer ends the request as no connection, a large save gets more time', async t => {
    master(t, { '/api/matgame/session': () => new Promise(() => {}), '/.well-known/matgame': () => new Promise(() => {}) });
    const patience = [];
    t.mock.method(AbortSignal, 'timeout', limit => { patience.push(limit); return AbortSignal.abort(new DOMException('late', 'TimeoutError')); });
    t.mock.method(globalThis, 'fetch', async (url, { signal }) => { signal.throwIfAborted(); });
    const session = new Session({ server });
    await assert.rejects(session.fetch('/api/matgame/session'), e => e.status === 0 && e.message === 'Der Server antwortet nicht.');
    await assert.rejects(session.fetch('/kasse13/api/save', { method: 'PUT', body: 'x'.repeat(160000 - 2) }), e => e.status === 0);
    await assert.rejects(servers.discover(server), /Der Server antwortet nicht/);
    assert.deepEqual(patience, [15000, 25000, 6000]);
});

test('a connection that breaks while the answer is read is no empty answer: nobody is signed out', async t => {
    const broken = () => ({ ok: true, status: 200, json: async () => { throw new TypeError('network connection was lost'); } });
    master(t, {
        '/api/matgame/session': [() => json({ account }), broken],
        '/.well-known/matgame': broken,
    });
    const session = new Session({ server });
    await session.refresh();
    await assert.rejects(session.refresh(), e => e.status === 0);
    assert.equal(session.account.id, 5);
    await assert.rejects(servers.discover(server), /Der Server antwortet nicht/);
});

test('a master that moved: the game goes on at its new address with the same sign-in', async t => {
    const next = 'https://games.example.org';
    const doc = { kind: 'matgame', protocol: 1, name: 'MatGame', games: [{ id: 'kasse13', path: '/kasse13', status: 'ok' }] };
    master(t, {}, { defaultServer: server });
    secrets.set(`token:${server}`, 'device-token');
    const asked = [];
    t.mock.method(globalThis, 'fetch', async (url, { headers }) => {
        asked.push(url);
        if (url === `${server}/.well-known/matgame`) return json({ ...doc, moved: next });
        if (url === `${next}/.well-known/matgame`) return json(doc);
        return json({ account: url === `${next}/api/matgame/session` && headers.Authorization === 'Bearer device-token' ? account : null });
    });
    const context = await connect({ game: 'kasse13' });
    assert.equal(context.problem, null);
    assert.equal(context.server, next);
    assert.equal(context.session.server, next);
    assert.equal(context.session.account?.id, 5);
    assert.deepEqual(asked, [`${server}/.well-known/matgame`, `${next}/.well-known/matgame`, `${next}/api/matgame/session`]);
});

// The language throws a SyntaxError, WebKit a DOMException of that name.
const noJson = {
    'the language': () => JSON.parse('<html>'),
    'WebKit': () => { throw new DOMException('The string did not match the expected pattern.', 'SyntaxError'); },
};
for (const [engine, read] of Object.entries(noJson)) {
    const plain = status => ({ ok: false, status, json: async () => read() });

    test(`an answer without JSON keeps its status, and the player reads a sentence (${engine})`, async t => {
        const path = '/kasse13/api/wallet';
        const answers = {};
        master(t, answers);
        const says = async status => {
            answers[path] = () => plain(status);
            return new Session({ server }).fetch(path).then(() => assert.fail('no error'), e => [e.status, e.message]);
        };
        assert.deepEqual(await says(502), [502, 'Der Server antwortet nicht.']);
        assert.deepEqual(await says(429), [429, 'Der Server antwortet nicht.']);
        assert.deepEqual(await says(403), [403, 'Das hat nicht geklappt.']);
        answers['/.well-known/matgame'] = () => plain(503);
        await assert.rejects(servers.discover(server), { message: 'Der Server antwortet nicht.' });
        answers['/.well-known/matgame'] = () => plain(404);
        await assert.rejects(servers.discover(server), { message: 'Das ist kein MatGame-Server.' });
    });

    test(`an empty refusal of the sign-in signs the device out (${engine})`, async t => {
        master(t, { '/api/matgame/session': [() => json({ account }), () => plain(401)] });
        secrets.set(`token:${server}`, 'device-token');
        const session = new Session({ server });
        await session.refresh();
        await assert.rejects(session.refresh(), e => e.status === 401 && e.message === 'Du bist nicht angemeldet.');
        assert.equal(session.signedIn, false);
        assert.equal(secrets.size, 0);
    });
}

test('an app that is too old can tell this answer from every other error, whether the master, its discovery or a hub gave it', () => {
    // SignalR throws an error of its own around the answer, with nothing but text in it
    const hub = status => new Error(`Failed to complete negotiation with the server: Error: {"error":"Deine App ist zu alt."}: Status code '${status}'`);
    const newer = Object.assign(new Error('Der Server ist neuer als diese App.'), { update: true });
    for (const error of [new ApiError('Deine App ist zu alt.', 426, { update: true }), newer, hub(426)]) assert.equal(isUpdateError(error), true, error.message);
    const others = [new ApiError('Der Server antwortet nicht.', 0, null), hub(401), hub(503), new Error('426'), undefined];
    for (const error of others) assert.equal(isUpdateError(error), false, error?.message);
});
