// MatGame SDK · local.js – the offline game inside the page, for app shells without a native offline side.
// The Windows shell runs a game's MatGame.Local.ILocalGame (C#) next to the page. The iOS shell (ios/MatGameShell, Swift) cannot, so it says
// `local: 'page'` in app.info and the game brings the same thing in JavaScript: LocalTransport({ game, page: () => new MyPageLocal() }).
// A page local game has the shapes of ILocalGame (docs/PROTOCOL.md "Offline in the page"):
//   start(host)                    once; host = { game, playerName, data: { load(fallback), save(value) }, emit(name, ...args), log(text) }
//   request(method, path, body)    the game API offline → { status, body } (status like HTTP; 400+ with { error })
//   invoke(method, args)           a hub method offline → its result (throw an Error to refuse, its message reaches the game)
//   dispose()                      optional
// Answers and events travel as JSON, as through a bridge: the game never shares objects with its local side.

import { storage } from './host.js';
import { offlineProfile } from './session.js';

/** Starts a page local game: its saved data lives in the shell's storage (`local.<game>`), so it survives an update of the web files. */
export async function startPageLocal(game, factory, emit) {
    const local = await factory();
    const profile = await offlineProfile.get(game);
    await local.start({
        game,
        playerName: profile?.name || 'Gast',
        data: {
            load: fallback => storage.get(`local.${game}`, fallback),
            save: value => storage.set(`local.${game}`, value),
        },
        emit: (name, ...args) => emit(name, ...args.map(json)),
        log: text => console.info(`[${game} offline] ${text}`),
    });
    return {
        async request(method, path, body) {
            const answer = await local.request(String(method).toUpperCase(), path, json(body));
            return { status: answer?.status ?? 200, body: json(answer?.body) };
        },
        async invoke(method, args) {
            return json(await local.invoke(method, json(args) ?? []));
        },
        dispose() {
            local.dispose?.();
        },
    };
}

function json(value) {
    return value === undefined || value === null ? null : JSON.parse(JSON.stringify(value));
}
