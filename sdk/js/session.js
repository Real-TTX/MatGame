// MatGame SDK · session.js – who plays: an account or a guest on a master, or the offline guest on the device.
// Browser: the master's cookie (+ antiforgery token for changes). App: a device token per master (kept in the shell's secure storage).
// The host API is docs/PROTOCOL.md "Host API" (/api/matgame/...).

import { host, secure, storage } from './host.js';
import { request, unavailable } from './request.js';
import { tokenKey } from './servers.js';
import { versionHeaders } from './version.js';

/** How long a request waits for the master (milliseconds). */
const PATIENCE = 15000;

/** "Kasse 13 · iPad": the name on the page that confirms the sign-in and in the list of devices (a shell without title and device: "vectorwings · Windows"). */
function deviceName(info) {
    const platform = { windows: 'Windows', android: 'Android', ios: 'iOS', macos: 'macOS' }[info.platform] ?? info.platform ?? 'Gerät';
    return `${info.title ?? info.game ?? 'MatGame'} · ${info.device ?? platform}`;
}

/** What the player reads about a refusal without a text of its own (a proxy, a plain 401): the status stays on the error, it is nothing to read. */
function silent(status) {
    if (unavailable(status)) return 'Der Server antwortet nicht.';
    return status === 401 ? 'Du bist nicht angemeldet.' : 'Das hat nicht geklappt.';
}

/** An error of the API with status, field and the update flag (426). */
export class ApiError extends Error {
    constructor(message, status, body) {
        super(message);
        this.status = status;
        this.field = body?.field ?? null;
        this.update = body?.update === true || status === 426;
        this.body = body;
    }
}

/** How a sign-in ends that the player broke off: no error to show. */
const cancelled = () => Object.assign(new ApiError('Abgebrochen.', 0, null), { name: 'AbortError' });

export class Session {
    /** @param {{ server: string|null }} options – the master ('' or its origin in the browser), null = offline */
    constructor({ server }) {
        this.server = server ?? null;
        this.account = null;
        this.antiforgery = null;
        this.canRegister = false;
        this.guests = false;
        this.token = null;
        this.listeners = [];
    }

    get offline() {
        return this.server == null;
    }

    get signedIn() {
        return this.account != null;
    }

    onChange(fn) {
        this.listeners.push(fn);
        return () => (this.listeners = this.listeners.filter(f => f !== fn));
    }

    changed() {
        for (const fn of this.listeners) fn(this);
    }

    url(path) {
        return `${host.isApp ? this.server : ''}${path}`;
    }

    tokenKey() {
        return tokenKey(this.server);
    }

    /** Headers of a request to the master (bearer + version in an app, antiforgery in the browser). */
    async headers(extra = {}) {
        const info = await host.info();
        const headers = { ...versionHeaders(info), ...extra };
        if (host.isApp && this.token) headers.Authorization = `Bearer ${this.token}`;
        if (!host.isApp && this.antiforgery) headers.RequestVerificationToken = this.antiforgery;
        return headers;
    }

    /** A JSON request to the master: fetch('/api/...', { method, body }) → the answer, or throws an ApiError. */
    async fetch(path, { method = 'GET', body } = {}) {
        if (this.offline) throw new ApiError('Offline.', 0, null);
        const headers = await this.headers(body === undefined ? {} : { 'Content-Type': 'application/json' });
        let response;
        let data;
        try {
            ({ response, data } = await request(this.url(path), {
                method,
                headers,
                body: body === undefined ? undefined : JSON.stringify(body),
                credentials: host.isApp ? 'omit' : 'same-origin',
                cache: 'no-store',
            }, PATIENCE));
        } catch {
            throw new ApiError('Der Server antwortet nicht.', 0, null);
        }
        if (!response.ok && response.status !== 202) {
            if (response.status === 401 && host.isApp && this.token) await this.forget();
            throw new ApiError(data?.error ?? silent(response.status), response.status, data);
        }
        return data;
    }

    /** Reads who is signed in (and in the browser the antiforgery token). */
    async refresh() {
        if (this.offline) {
            this.account = null;
            this.changed();
            return this;
        }
        if (host.isApp) {
            this.token = await secure.get(this.tokenKey());
        }
        const state = await this.fetch('/api/matgame/session');
        this.apply(state);
        return this;
    }

    apply(state) {
        this.account = state?.account ?? null;
        this.antiforgery = state?.antiforgery ?? this.antiforgery;
        this.canRegister = state?.canRegister ?? false;
        this.guests = state?.guests ?? false;
        this.serverName = state?.server?.name ?? null;
        this.changed();
    }

    async device() {
        const info = await host.info();
        return { name: deviceName(info), platform: info.platform ?? info.kind, game: info.game };
    }

    async signedInWith(answer) {
        if (host.isApp && answer?.token) {
            this.token = answer.token;
            await secure.set(this.tokenKey(), answer.token);
        }
        return this.refresh();
    }

    async login(loginName, password) {
        if (host.isApp) return this.signedInWith(await this.fetch('/api/matgame/token', { method: 'POST', body: { loginName, password, device: await this.device() } }));
        this.apply(await this.fetch('/api/matgame/session/login', { method: 'POST', body: { loginName, password } }));
        return this;
    }

    async register(displayName, loginName, password) {
        const body = { displayName, loginName, password };
        if (host.isApp) return this.signedInWith(await this.fetch('/api/matgame/token/register', { method: 'POST', body: { ...body, device: await this.device() } }));
        this.apply(await this.fetch('/api/matgame/session/register', { method: 'POST', body }));
        return this;
    }

    /** Plays as a guest on the master (when it allows guests). */
    async guest(name) {
        if (host.isApp) return this.signedInWith(await this.fetch('/api/matgame/token/guest', { method: 'POST', body: { name, device: await this.device() } }));
        this.apply(await this.fetch('/api/matgame/session/guest', { method: 'POST', body: { name } }));
        return this;
    }

    /** Turns the guest into an account (keeps its progress). */
    async upgrade(displayName, loginName, password) {
        this.apply(await this.fetch('/api/matgame/account/upgrade', { method: 'POST', body: { displayName, loginName, password } }));
        return this;
    }

    /** Deletes the account (or the guest) with its progress in every game. Cannot be undone: ask the player before. */
    async deleteAccount() {
        await this.fetch('/api/matgame/account', { method: 'DELETE' });
        if (host.isApp) await this.forget();
        else await this.refresh();
    }

    async logout() {
        try {
            if (host.isApp) await this.fetch('/api/matgame/token/revoke', { method: 'POST', body: {} });
            else this.apply(await this.fetch('/api/matgame/session/logout', { method: 'POST', body: {} }));
        } finally {
            if (host.isApp) await this.forget();
        }
    }

    async forget() {
        this.token = null;
        this.account = null;
        await secure.remove(this.tokenKey());
        this.changed();
    }

    /**
     * Sign-in in the browser (apps): the master shows a code page, the player confirms there.
     * onCode({ code, verifyUrl }) is called once; resolves when the master answers with a token. Rejects when the code expired or was denied; with an 'AbortError'
     * when `signal` aborts or the player closed the page that covers the game (iOS) without confirming. That page closes by itself once the sign-in has ended.
     */
    async deviceLogin({ onCode, signal } = {}) {
        try {
            const start = await this.fetch('/api/matgame/device/start', { method: 'POST', body: { device: await this.device() } });
            return await this.signedInWith(await this.confirmation(start, onCode, signal));
        } catch (error) {
            // whoever has broken it off reads nothing any more about the request that was still on its way
            throw signal?.aborted ? cancelled() : error;
        }
    }

    /** Shows the code of `start` and asks the master until the player confirmed it: the answer with the token. */
    async confirmation(start, onCode, signal) {
        const until = Date.now() + start.expiresIn * 1000;
        let wake = () => {};
        let page = false;
        let closed = false;
        const pause = seconds => new Promise(resolve => {
            const timer = setTimeout(resolve, seconds * 1000);
            wake = () => {
                clearTimeout(timer);
                resolve();
            };
        });
        // Only the page of this sign-in and only once: a cancelled one may still wait for an answer while the next already shows its own.
        const leave = () => {
            if (page) void host.closeBrowser();
            page = false;
        };
        const abort = () => {
            leave();
            wake();
        };
        const unsubscribe = host.on('app', name => {
            if (name !== 'browserClosed') return;
            page = false;
            closed = true;
            wake();
        });
        signal?.addEventListener('abort', abort);
        try {
            if (signal?.aborted) throw cancelled();
            onCode?.({ code: start.code, verifyUrl: start.verifyUrl });
            await host.openBrowser(start.verifyUrl);
            page = !closed;
            if (signal?.aborted) throw cancelled();
            // Once the page is closed a confirmation can only still be on its way: one question at once, one a second later, then the player changed their mind.
            let left = 2;
            while (Date.now() < until && left > 0) {
                if (!closed || left < 2) await pause(closed ? 1 : Math.max(1, start.interval));
                if (signal?.aborted) throw cancelled();
                if (closed) left--;
                const answer = await this.fetch('/api/matgame/device/poll', { method: 'POST', body: { deviceCode: start.deviceCode } }).catch(error => {
                    // a gap in the network or a busy master does not end the sign-in: iOS stops the app while the player looks up a password
                    if (error.status === 0 || unavailable(error.status)) return null;
                    throw error;
                });
                if (answer?.token) return answer;
                if (signal?.aborted) throw cancelled();
            }
            throw left ? new ApiError('Der Code ist abgelaufen.', 410, null) : cancelled();
        } finally {
            unsubscribe();
            signal?.removeEventListener('abort', abort);
            leave();
        }
    }

    /** The token for a hub connection (null in the browser: the cookie goes along). */
    accessToken() {
        return host.isApp ? this.token : null;
    }
}

/** The offline guest of a game on this device: { name }. */
export const offlineProfile = {
    async get(game) {
        return (await storage.get(`offline.${game}`, null)) ?? { name: 'Gast' };
    },
    async set(game, profile) {
        await storage.set(`offline.${game}`, profile);
    },
};
