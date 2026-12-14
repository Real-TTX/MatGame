import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../../src/MatGame/wwwroot/js/game-fps.js', import.meta.url), 'utf8');

function page() {
    const events = {};
    let frame;
    let counter;
    const listen = (type, callback) => { events[type] = callback; };
    const document = {
        addEventListener: listen,
        body: { append: element => { counter = element; } },
        createElement: () => ({ style: {}, setAttribute() {}, remove() { counter = null; } }),
        querySelector: () => null,
        timeline: { currentTime: 0 },
    };
    class WebGL2RenderingContext {
        canvas = { isConnected: true, getBoundingClientRect: () => ({ width: 800, height: 600, left: 0, top: 0, right: 800, bottom: 600 }) };
        clear() {}
    }
    const original = WebGL2RenderingContext.prototype.clear;
    runInNewContext(script, {
        document,
        window: { addEventListener: listen, WebGL2RenderingContext },
        requestAnimationFrame: callback => { frame = callback; return 1; },
        cancelAnimationFrame: () => { frame = null; },
        getComputedStyle: () => ({ visibility: 'visible' }),
        innerWidth: 800, innerHeight: 600,
        // Missing localStorage simulates a browser refusing persistent storage.
    });
    return {
        events, document, original, gl: new WebGL2RenderingContext(),
        key: options => events.keydown({ key: 'F8', target: {}, preventDefault() {}, ...options }),
        tick: time => { document.timeline.currentTime = time; frame(time); },
        text: () => counter?.textContent,
        running: () => Boolean(frame),
    };
}

test('F8 counts rendered frames once per refresh, even with multiple passes and a 30 Hz game on a 60 Hz screen', () => {
    const p = page();
    assert.equal(p.gl.clear, p.original);
    assert.equal(p.running(), false);
    p.key();
    p.tick(0);
    for (let i = 1; i <= 60; i++) {
        if (i % 2 === 0) {
            p.gl.clear();
            p.gl.clear();
        }
        p.tick(i * 1000 / 60);
    }
    assert.equal(p.text(), '30 FPS');
    p.key();
    assert.equal(p.text(), undefined);
    assert.equal(p.gl.clear, p.original);
    assert.equal(p.running(), false);
});

test('ignores repeated or editing keys, labels the browser fallback and pauses for hidden tabs', () => {
    const p = page();
    p.key({ repeat: true });
    p.key({ target: { isContentEditable: true } });
    p.key({ ctrlKey: true });
    assert.equal(p.running(), false);
    p.key();
    for (let i = 0; i <= 60; i++) p.tick(i * 1000 / 60);
    assert.equal(p.text(), '60 FPS · Browser');
    p.document.hidden = true;
    p.events.visibilitychange();
    assert.equal(p.running(), false);
    assert.equal(p.gl.clear, p.original);
    p.document.hidden = false;
    p.events.visibilitychange();
    assert.equal(p.running(), true);
    assert.equal(p.text(), '– FPS');
});
