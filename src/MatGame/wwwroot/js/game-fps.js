// Shared by the portal, hosted games and the Windows WebView. No polling while disabled.
(() => {
    'use strict';
    const setting = 'matgame.fps';
    const position = 'matgame.fps.corner';

    function read(key) {
        try { return localStorage.getItem(key); } catch { return null; }
    }

    function save(key, value) {
        try { localStorage.setItem(key, value); } catch { /* Still usable for this page. */ }
    }

    // One clear per canvas and display frame, even with shadows, reflections or post-processing.
    // Count at the renderer's cadence: some games deliberately skip every other animation tick.
    function observeDraws(samples) {
        const restore = [];
        function watch(type, method) {
            const proto = type?.prototype;
            const original = proto?.[method];
            if (!original || !Object.getOwnPropertyDescriptor(proto, method)?.writable) return;
            function counted() {
                const result = original.apply(this, arguments);
                const canvas = this.canvas;
                if (canvas.isConnected) {
                    const time = document.timeline.currentTime;
                    let sample = samples.get(canvas);
                    if (!sample) {
                        sample = { last: -1, count: 0 };
                        samples.set(canvas, sample);
                    }
                    if (sample.last !== time) {
                        sample.last = time;
                        sample.count++;
                    }
                }
                return result;
            }
            proto[method] = counted;
            restore.push(() => {
                if (proto[method] === counted) proto[method] = original;
            });
        }
        watch(window.WebGLRenderingContext, 'clear');
        watch(window.WebGL2RenderingContext, 'clear');
        watch(window.CanvasRenderingContext2D, 'clearRect');
        return () => restore.forEach(undo => undo());
    }

    function start(counter) {
        const samples = new Map();
        const restore = observeDraws(samples);
        let startTime;
        let ticks = 0;
        let frame;
        function tick(time) {
            if (startTime === undefined) {
                startTime = time;
                samples.clear();
                frame = requestAnimationFrame(tick);
                return;
            }
            ticks++;
            const elapsed = time - startTime;
            if (elapsed >= 1000) {
                // Pick the largest visible surface, ignoring minimaps and detached loading screens.
                let area = 0;
                let draws = null;
                for (const [canvas, sample] of samples) {
                    const rect = canvas.getBoundingClientRect();
                    const size = rect.width * rect.height;
                    if (size > area && rect.right > 0 && rect.bottom > 0 && rect.left < innerWidth && rect.top < innerHeight
                        && getComputedStyle(canvas).visibility === 'visible') {
                        area = size;
                        draws = sample.count;
                    }
                }
                // Menus and DOM-only games have no canvas draw signal. Mark the browser rate explicitly.
                const value = Math.round((draws ?? ticks) * 1000 / elapsed);
                const label = value + (draws === null ? ' FPS · Browser' : ' FPS');
                if (counter.textContent !== label) counter.textContent = label;
                startTime = time;
                samples.clear();
                ticks = 0;
            }
            frame = requestAnimationFrame(tick);
        }
        frame = requestAnimationFrame(tick);
        return () => {
            cancelAnimationFrame(frame);
            restore();
            samples.clear();
        };
    }

    function setup() {
        const toggle = document.querySelector('[data-mg-fps-toggle]');
        let enabled = read(setting) === '1';
        let corner = Number(read(position)) & 3;
        let counter;
        let stop;

        function place() {
            if (!counter) return;
            const x = corner === 0 || corner === 3 ? 'right' : 'left';
            const y = corner < 2 ? 'top' : 'bottom';
            counter.style.inset = 'auto';
            for (const side of [x, y]) {
                counter.style[side] = 'calc(3px + env(safe-area-inset-' + side + ', 0px))';
            }
            const parent = document.fullscreenElement || document.body;
            if (counter.parentNode !== parent) parent.append(counter);
        }

        function update() {
            if (toggle) {
                toggle.setAttribute('aria-pressed', String(enabled));
                toggle.title = 'FPS in allen Spielen ' + (enabled ? 'ausblenden' : 'einblenden')
                    + ' (F8) · Ecke wechseln (Umschalt + F8)';
                return;
            }
            if (enabled && !document.hidden) {
                if (counter) return;
                counter = document.createElement('div');
                counter.id = 'mg-fps-counter';
                counter.setAttribute('aria-hidden', 'true');
                counter.style.cssText = 'all:initial;position:fixed;z-index:2147483647;pointer-events:none;user-select:none;'
                    + 'font:700 12px/1.2 ui-monospace,Consolas,monospace;font-variant-numeric:tabular-nums;'
                    + 'white-space:nowrap;color:#afffd1;background:rgba(7,18,31,.9);padding:2px 7px;'
                    + 'border-radius:5px;box-shadow:0 1px 5px #0004';
                counter.textContent = '– FPS';
                place();
                stop = start(counter);
            } else if (counter) {
                stop();
                counter.remove();
                counter = stop = undefined;
            }
        }

        function flip() {
            enabled = !enabled;
            save(setting, enabled ? '1' : '0');
            update();
        }

        toggle?.addEventListener('click', flip);
        window.addEventListener('keydown', event => {
            if (event.key !== 'F8' || event.repeat || event.isComposing || event.altKey || event.ctrlKey || event.metaKey
                || event.target.isContentEditable || event.target.closest?.('input, textarea, select')) return;
            event.preventDefault();
            if (event.shiftKey) {
                corner = (corner + 1) % 4;
                save(position, String(corner));
                place();
            } else {
                flip();
            }
        }, true);
        window.addEventListener('storage', event => {
            if (event.key === setting || event.key === null) {
                enabled = read(setting) === '1';
                update();
            }
            if (event.key === position || event.key === null) {
                corner = Number(read(position)) & 3;
                place();
            }
        });
        document.addEventListener('fullscreenchange', place);
        document.addEventListener('visibilitychange', update);
        update();
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', setup, { once: true });
    else setup();
})();
