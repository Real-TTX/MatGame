// MatGame SDK · servers.js – which master the game plays against.
// In the browser it is always the page's own origin (the master that serves the game). In an app: the built-in default address
// (host.info().defaultServer), servers the player added, the last used one, or none (= offline).

import { host, secure, storage } from './host.js';
import { request, unavailable } from './request.js';
import { PROTOCOL, versionHeaders } from './version.js';

const KEY = 'servers';

/** How long discover() waits for a master (milliseconds): it comes first at every start of an app, which plays offline without one. */
const PATIENCE = 6000;

/** The public master of the Mat games, and its earlier addresses (oldest first). */
export const PUBLIC_SERVER = 'https://games.matcloud.info';
const PREVIOUS_PUBLIC = ['https://games.matthix.de', 'https://games.rltx.de'];

/** The key of a master's device token in the secure storage (session.js keeps it there). */
export const tokenKey = server => `token:${server}`;

/** "games.matcloud.info/" → "https://games.matcloud.info"; null for an empty input. localhost and IPs may use http. */
export function normalizeServer(input) {
    let text = String(input ?? '').trim();
    if (!text) return null;
    if (!/^https?:\/\//i.test(text)) {
        const local = /^(localhost|127\.|10\.|192\.168\.|\[::1\])/i.test(text);
        text = `${local ? 'http' : 'https'}://${text}`;
    }
    const url = new URL(text);
    return `${url.protocol}//${url.host}${url.pathname.replace(/\/+$/, '')}`;
}

/** Where a discovery document says the master went; null when it stays, and also when the address is none: a typing error there must not lock the players out. */
function movedTo(doc, base) {
    try {
        const target = normalizeServer(doc.moved);
        return target === base ? null : target;
    } catch {
        return null;
    }
}

async function load() {
    const info = await host.info();
    const saved = await storage.get(KEY, null);
    const first = normalizeServer(info.defaultServer);
    if (saved && Array.isArray(saved.list)) {
        const adopted = first === PUBLIC_SERVER && await adoptPrevious(saved, first);
        const settled = info.fixedServer === true && first !== null && settle(saved, first);
        if (adopted || settled) await save(saved);
        return saved;
    }
    return { list: first ? [{ url: first, name: null, lastUsed: null, builtIn: true }] : [], current: first };
}

/** An app built with the current public address takes over the built-in entry of an earlier one: its name, last use, the choice and the sign-in. */
async function adoptPrevious(saved, first) {
    const previous = saved.list.filter(s => s.builtIn && PREVIOUS_PUBLIC.includes(s.url));
    for (const old of previous) {
        const from = old.url;
        const existing = saved.list.find(s => s.url === first);
        if (existing) {
            existing.builtIn = true;
            existing.name ??= old.name;
            existing.lastUsed ??= old.lastUsed;
            saved.list = saved.list.filter(s => s !== old);
        } else {
            old.url = first;
        }
        if (saved.current === from) saved.current = first;
        await moveSignIn(from, first);
    }
    return previous.length > 0;
}

/** An app with a fixed master starts at its built-in address, or where that one moved to: a stored choice can come from a build for another master. */
function settle(saved, first) {
    const home = saved.moved?.[first] ?? first;
    if (saved.current === home) return false;
    if (!saved.list.some(s => s.url === home)) saved.list.push({ url: home, name: null, lastUsed: null, builtIn: true });
    saved.current = home;
    return true;
}

/** The device token of a master that moved goes along (the new address has the old one's accounts and keys); a token the new address already has wins. */
async function moveSignIn(from, to) {
    const token = await secure.get(tokenKey(from));
    if (!token) return;
    if (!(await secure.get(tokenKey(to)))) await secure.set(tokenKey(to), token);
    await secure.remove(tokenKey(from));
}

async function save(state) {
    await storage.set(KEY, state);
}

export const servers = {
    /** All known masters: [{ url, name, lastUsed, builtIn }]. */
    async list() {
        if (!host.isApp) return [{ url: location.origin, name: null, lastUsed: null, builtIn: true }];
        return (await load()).list;
    },

    /** The chosen master, or null = offline. */
    async current() {
        if (!host.isApp) return location.origin;
        return (await load()).current ?? null;
    },

    /** Chooses a master (null = play offline). Adds it to the list. */
    async select(url) {
        if (!host.isApp) return;
        const state = await load();
        const normalized = url ? normalizeServer(url) : null;
        if (normalized && !state.list.some(s => s.url === normalized)) state.list.push({ url: normalized, name: null, lastUsed: null, builtIn: false });
        state.current = normalized;
        const entry = state.list.find(s => s.url === normalized);
        if (entry) entry.lastUsed = new Date().toISOString();
        await save(state);
    },

    async remove(url) {
        if (!host.isApp) return;
        const state = await load();
        state.list = state.list.filter(s => s.url !== url || s.builtIn);
        if (state.current === url) state.current = null;
        await save(state);
    },

    /**
     * Reads the discovery document of a master (throws a readable error when it is none or does not answer).
     * Follows "moved" once the new address has answered: the stored address is replaced and the new document returned. Until then the master plays on at its
     * old address, and the document says in `moved` where it wants to go (else it is null): ask again later.
     */
    async discover(url, { follow = true } = {}) {
        const base = normalizeServer(url);
        if (!base) throw new Error('Bitte eine Adresse eingeben.');
        let response;
        let doc;
        try {
            ({ response, data: doc } = await request(`${base}/.well-known/matgame`, { headers: versionHeaders(await host.info()), cache: 'no-store' }, PATIENCE));
        } catch {
            throw new Error('Der Server antwortet nicht.');
        }
        if (!response.ok) throw new Error(unavailable(response.status) ? 'Der Server antwortet nicht.' : 'Das ist kein MatGame-Server.');
        if (doc?.kind !== 'matgame') throw new Error('Das ist kein MatGame-Server.');
        if (doc.protocol > PROTOCOL) throw Object.assign(new Error('Der Server ist neuer als diese App. Bitte die App aktualisieren.'), { update: true });
        if (doc.protocol !== PROTOCOL) throw new Error('Der Server ist zu alt für diese App.');
        const moved = follow ? movedTo(doc, base) : null;
        if (moved) {
            const next = await this.discover(moved, { follow: false }).catch(() => null);
            if (next) {
                await this.replace(base, moved, next.name);
                return next;
            }
        }
        if (host.isApp) {
            const state = await load();
            const entry = state.list.find(s => s.url === base);
            if (entry && entry.name !== doc.name) {
                entry.name = doc.name;
                await save(state);
            }
        }
        return { ...doc, url: base, moved };
    },

    /** The master moved (discovery "moved"): the entry, the choice and the sign-in follow it. */
    async replace(from, to, name = null) {
        if (!host.isApp) return;
        const state = await load();
        for (const s of state.list) if (s.url === from) Object.assign(s, { url: to, name: name ?? s.name });
        state.list = state.list.filter((s, i, all) => all.findIndex(o => o.url === s.url) === i);
        if (state.current === from) state.current = to;
        // where an address went, over several moves too; one that moved back is at home again
        const moves = Object.entries({ ...state.moved, [from]: to }).map(([old, target]) => [old, target === from ? to : target]);
        state.moved = Object.fromEntries(moves.filter(([old, target]) => old !== target));
        // the sign-in first: when the app ends in between, the old address is asked again and finds nothing left to do
        await moveSignIn(from, to);
        await save(state);
    },

    /** The entry of the game in a discovery document, or null when the master does not have it (or it is switched off). */
    gameOf(doc, gameId) {
        return doc?.games?.find(g => g.id === gameId && g.status !== 'off') ?? null;
    },
};
