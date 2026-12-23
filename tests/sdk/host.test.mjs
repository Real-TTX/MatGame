import assert from 'node:assert/strict';
import { test } from 'node:test';

// One shell per test: host.js looks for its shell once when it loads, a query makes it load again.
async function load(name, window) {
    globalThis.window = window;
    return (await import(`../../sdk/js/host.js?${name}`)).host;
}

/** A page inside the iOS shell. `refuses`: the shell of an older app does not know the call. */
function iosShell(calls, refuses = false) {
    const page = new EventTarget();
    page.MatGameBridge = {
        postMessage(json) {
            const { id, target, method, args } = JSON.parse(json);
            calls.push([`${target}.${method}`, ...args]);
            const event = new Event('matgame-bridge');
            event.detail = JSON.stringify(refuses ? { id, ok: false, error: `Unbekannter Aufruf ${target}.${method}.`, status: 400 } : { id, ok: true, result: null });
            queueMicrotask(() => page.dispatchEvent(event));
        },
    };
    return page;
}

test('the screen of an iPhone stays on as long as the game says so', async () => {
    const calls = [];
    const host = await load('ios', iosShell(calls));
    assert.equal(host.kind, 'mobile');
    await host.keepAwake(true);
    await host.keepAwake(false);
    await host.keepAwake();
    assert.deepEqual(calls, [['app.keepAwake', true], ['app.keepAwake', false], ['app.keepAwake', false]]);
});

test('a shell that does not know the call does not disturb the game', async () => {
    const calls = [];
    const host = await load('older', iosShell(calls, true));
    await host.keepAwake(true);
    assert.equal(calls.length, 1);
});

test('Windows and the browser are not asked', async () => {
    const posted = [];
    const desktop = await load('windows', { chrome: { webview: { postMessage: message => posted.push(message), addEventListener() {} } } });
    assert.equal(desktop.kind, 'desktop');
    await desktop.keepAwake(true);
    const web = await load('web', {});
    assert.equal(web.kind, 'web');
    await web.keepAwake(true);
    assert.deepEqual(posted, []);
});
