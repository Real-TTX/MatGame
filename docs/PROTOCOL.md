# MatGame protocol

The contract between the apps / browser parts of the games, the master (MatGame) and the app shell. JSON is camelCase, times ISO 8601 UTC.
Errors: `400 { error, field }` (a rule, field camelCase or null), `401` not signed in, `403` not allowed, `426 { error, update: true }` app too old / other protocol,
`429` too many requests. Platform protocol: **1** (`MatGameProtocol.Version`, `sdk/js/version.js PROTOCOL`).

## Addresses of a master

| Path | What |
|---|---|
| `/` | the portal (games, sign-in, guest, profile) |
| `/link?code=ABCD-EFGH` | confirm the sign-in of a device |
| `/Admin/...` | the administration (MatUi, admins only) and the plugins' admin pages (`/Admin/<Game>/...`) |
| `/<game>/` | the web client of a game (`/bunnywarfare/`, `/kingbee/`); its own paths below (`/bunnywarfare/Play/{token}`) |
| `/<game>/api/...` | the game API (the plugin's, see the game's docs/PROTOCOL.md) |
| `/<game>/hub` | the game's SignalR hub |
| `/api/matgame/...` | the host API (below) |
| `/.well-known/matgame` | discovery (anonymous) |
| `/api`, `/api/health` | the Mat platform contract (MatDesign docs/PLATFORM.md) |

## Requests of the apps

- Every request carries `X-MatGame-Protocol: 1` and `X-MatGame-Client: <game>/<version> (<platform>)` (platform `windows`, `android`, `ios`, `macos`).
  A hub connection carries them as query values `mgp` and `mgc`, and the token as `access_token` (SignalR's way for WebSockets).
- Signed in with `Authorization: Bearer <device token>`; no cookies (`credentials: 'omit'`), so no antiforgery token. Before it has a token (sign-in, guest,
  device link) an app is recognised by `X-MatGame-Client` without the browser's cookie: no antiforgery token either (`GameApi.ForGame`). CORS allows any origin for `/api/...`,
  `/<game>/api/...`, `/<game>/hub` and the discovery (policy `MatGame.Apps`, no credentials).
- The browser on the master uses the cookie `matgame.auth` and sends the antiforgery token (from `GET /api/matgame/session`) in `RequestVerificationToken` with every change.

## Discovery: `GET /.well-known/matgame`

```json
{
  "kind": "matgame", "protocol": 1, "name": "Matthix Games", "version": "0.1.7-20261118",
  "registration": true, "guests": true, "moved": null,
  "games": [
    { "id": "bunnywarfare", "name": "BunnyWarfare", "tagline": "…", "path": "/bunnywarfare", "protocol": 7, "minClient": "0.2.0",
      "accent": "#c2410c", "cover": "/bunnywarfare/img/cover.jpg", "icon": "/bunnywarfare/img/icon.png", "status": "ok" }
  ]
}
```

`status`: `ok`, `off` (switched off by an admin: apps offer only offline play). `moved`: the new address of this master (set in the admin when the domain changes).
Apps ask the new address first and follow once it answers as a master: they replace the stored address and move the device token stored for the old one
(`token:<old>` → `token:<new>`, unless the new one has its own). Until then they play on at the old address and ask again the next time they connect.
An app built with the current public address (`PUBLIC_SERVER` in `sdk/js/servers.js`, `https://games.matcloud.info`) takes over a built-in entry of an earlier one
(`games.matthix.de`, `games.rltx.de`) the same way at start. An app with a fixed master (`app.info` `fixedServer`) plays at its built-in address, or where that one
moved to, whatever else is stored on the device.

## Host API (`/api/matgame`)

Account in every answer: `{ id, name, loginName, isAdmin, isGuest }`.

| Call | Body | Answer |
|---|---|---|
| `GET /session` | – | `{ signedIn, account, canRegister, guests, firstRun, matcloud, antiforgery, server: { name, version } }` (browser: also renews the antiforgery token; app: the account of the token; `matcloud`: the sign-in with MatCloud is on) |
| `POST /session/login` | `{ loginName, password, cloudAttempt? }` | session (sets the cookie; `cloudAttempt`: a confirmed sign-in with MatCloud that answered `password`, connected now) |
| `POST /session/matcloud` | `{}` | `{ attempt, code: "ABCD-EFGH", url, interval }` (browser only, see "Sign-in with MatCloud") |
| `POST /session/matcloud/poll` | `{ attempt }` | `{ state: pending \| denied \| expired \| password \| created \| connected \| signedIn, … }` |
| `POST /session/register` | `{ displayName, loginName, password }` | session |
| `POST /session/guest` | `{ name }` | session (a guest account, cookie) |
| `POST /session/logout` | `{}` | session |
| `POST /account/upgrade` | `{ displayName, loginName, password }` | session (the guest becomes an account, same id) |
| `PUT /account` | `{ displayName }` | session |
| `POST /account/password` | `{ currentPassword, newPassword }` | `{ ok }` (without a password yet – an account of MatCloud – `currentPassword` is not asked) |
| `DELETE /account` | – | `204` (the player deletes the own account or guest, with the progress in every game and all devices; `400` for an administrator) |
| `DELETE /account/matcloud` | – | `204` (disconnects MatCloud; `400` while it is the only way to sign in) |
| `GET /account/devices` | – | `[{ id, name, platform, game, createDate, lastUsedDate, current }]` |
| `DELETE /account/devices/{id}` | – | `{ ok }` (signs the device out) |
| `POST /token` | `{ loginName, password, device: { name, platform, game } }` | `{ token, account }` (app) |
| `POST /token/register` | `{ displayName, loginName, password, device }` | `{ token, account }` |
| `POST /token/guest` | `{ name, device }` | `{ token, account }` |
| `POST /token/revoke` | `{}` | `{ ok }` (removes the device of the token) |
| `POST /device/start` | `{ device }` | `{ code: "ABCD-EFGH", deviceCode, verifyUrl, interval: 3, expiresIn: 600 }` |
| `POST /device/poll` | `{ deviceCode }` | `202 { pending: true }` until confirmed, then `{ token, account }`; `410` expired or denied |
| `GET /games` | – | the games with `stats` (`playersOnline`, `runningMatches`) and the caller's `profile` per game (`level`, `detail`) |

Device tokens: 32 random bytes (base64url), stored as SHA-256, one per device, valid until revoked (unused for 180 days = expired). Guests: name of their choice
(2–24 characters, "(Gast)" is shown after it), no password, no ranking; the admin can switch guests off.

## Sign-in with MatCloud

Players sign in with their MatCloud account (Admin › Einstellungen › MatCloud, default `https://matcloud.info`, empty = off). MatCloud has its own accounts and
no MatIdentity, so MatGame uses MatCloud's sign-in in the browser (MatCloud contract 1.36.0, app id `matgame`); the server talks to MatCloud, the browser only
holds the id of its attempt (`Web/CloudSignIn`, kept ten minutes in memory):

1. `POST /session/matcloud`: MatGame starts `POST <matcloud>/api/v1/devices/link` (device `<server name> · <host>`, platform `web`) and answers the code and
   MatCloud's page `/Connect?code=…`. The portal opens it in a new tab.
2. The person signs in to MatCloud there, sees MatGame and the code, and confirms.
3. `POST /session/matcloud/poll` every `interval` seconds: MatGame asks `…/devices/link/poll`; once confirmed it takes the account (`userId`, `userName`,
   `displayName`), signs the device out at once (`…/devices/logout`: no MatGame device stays in MatCloud) and answers:
   - `signedIn`: the account connected to that MatCloud account (`Account.CloudUserId`; the id, because a user name can be renamed) is signed in;
   - `created`: a new account (registration open; the first becomes the administrator), login name from the MatCloud user name; the portal asks
     "Wie willst du in den Spielen heißen?" next (`PUT /account`), prefilled with the name in MatCloud – the player name stays MatGame's own;
   - `connected`: somebody signed in started it (profile "Mit MatCloud verbinden", or a guest: it becomes a full account, same id);
   - `password` + `loginName`: an account with that login name exists and is never connected by the name alone; `POST /session/login` with its password and
     `cloudAttempt` connects it.
   `signedIn`, `created` and `connected` set the cookie and carry `account` and a new `antiforgery`.

The apps keep signing in through `/link` in the browser; the sign-in panel there offers MatCloud too.

## Version check and switched-off games

Before a game's routes the host checks every script request (`/<game>/api/...`, `/<game>/hub`): an app below the game's minimum (the plugin's
`GameInfo.MinClient`, or the administration's override) or with another platform protocol gets `426 { error, update: true }`; a game switched off by the
administration answers `404 { error, off: true }` (pages: a friendly "abgeschaltet" page). A nightly or local app is never held back by the minimum.
In a game `isUpdateError(error)` of the SDK tells the 426 of the API and of the hub, and a master with a newer platform protocol, from every other error.

## The plugins (`MatGame.Sdk.IGameModule`)

See `src/MatGame.Sdk/GameModule.cs`. A plugin maps under `/<game>`: its web client, `/api` (with `GameApi.ForGame(Info)`: version check, antiforgery for cookie requests,
CORS) and `/hub`. It reads the account with `HttpContext.User.ToAccount()` (`GameAccount`: id, name, isAdmin, isGuest) and keeps its own data per account id in
its schema. Its admin pages are Razor pages under `Pages/Admin/<Game>/`: the host's `_ViewStart` and admin `_Layout` apply at run time, but the views are compiled
in the plugin, so it needs its own `Pages/_ViewImports.cshtml` (`@addTagHelper *, MatGame.Sdk` for md-field, md-buttons, md-table, md-tabs; the partials
`_Toolbar`, `_Pager`, `_FormSummary`, `_Empty` come from the SDK). Extra icons: `wwwroot/img/admin-icons.svg` (symbols `mat-i-…`) is added to the admin sprite;
extra admin CSS through the section `Head`. Static files: `StaticWebAssetBasePath` = the game id (served at `/<game>/...`).

## Bridge (app shell ↔ browser part)

Page → shell: `{ id, target, method, args }`; shell → page: `{ id, ok: true, result }` or `{ id, ok: false, error, status, body }`; events `{ event, name, args }`.
Windows: `window.chrome.webview.postMessage(object)` / the `message` event (WebView2). iOS (`ios/MatGameShell`, WKWebView): `window.MatGameBridge.postMessage(json)` / the `matgame-bridge` event (detail = the JSON text).

| target.method | args | result |
|---|---|---|
| `app.info` | – | `{ platform, game, version, defaultServer, channel, local?, fixedServer?, title?, device? }` – `local: 'page'` = no offline side in the shell (iOS); `fixedServer: true` = the app plays only against `defaultServer`: the game shows no server choice and signs in as a guest by itself (VectorWings iOS); `title`, `device` (iOS) = "Kasse 13", "iPad": the SDK names the device "Kasse 13 · iPad" at the master, without them "vectorwings · Windows" |
| `app.openBrowser` | url | – (iOS: Safari inside the app, the game keeps running behind it; above the sign-in page `/link?code=…` stands its code) |
| `app.closeBrowser` | – | – (iOS: closes the page of `openBrowser`, does nothing when none is open; an unknown call on Windows, where it is a window of the system browser) |
| `app.keepAwake` | on (bool) | – (iOS: the screen stays on without a touch, for a film or a flight with a controller. The shell takes it back when the player leaves the app, the game asks again after the return; an unknown call on Windows) |
| `app.fullscreen` | on (bool) | – |
| `app.quit` | – | – |
| `storage.get` / `.set` / `.remove` | key[, json text] | json text or null |
| `secure.get` / `.set` / `.remove` | key[, value] | value or null (DPAPI on Windows, the Keychain on iOS) |
| `local.start` | game | – (starts the game's `ILocalGame`) |
| `local.request` | method, path, body | `{ status, body }` (the game API offline) |
| `local.invoke` | method, args[] | the result of the hub method |
| event `local` | name, args | a hub message of the offline game (`{ event: 'local', name: 'Turn', args: [ … ] }`) |
| event `app` | `browserClosed` | the player closed the page of `openBrowser` (iOS) |
| `store.…` | strings | only in an app with a shop, see "Purchases in an iOS app" |
| event `store` | `updated` | a purchase arrived without `store.buy` (the parents approved it later): ask `store.unfinished` |

The sign-in of an app (`Session.deviceLogin`): `device/start`, the page with `app.openBrowser`, then `device/poll` until the token comes; at the end `app.closeBrowser`, once and
only for its own page. A request without an answer, a `429` or a `5xx` does not end it before the code expires. After `browserClosed` it asks twice more and then ends with an
`AbortError` ("Abgebrochen."); when the game aborts it, the page closes at once and it ends with the same error, whatever becomes of its last request.
Every request of the SDK ends after 15 seconds (the discovery after 6, a large body gets more), as if there were no connection. Its errors carry the `status` (0 = no answer) and a
German sentence for the player: the one of the master, or one of the SDK when a proxy or an empty answer brings none – never a number.

### Purchases in an iOS app

An app with a shop gives `ShellOptions.store` a `GameStore` (Kasse 13: `ios/App/ChipStore.swift`, StoreKit 2). Without one `store` is an unknown target. All arguments are strings,
and only the page of the game itself may ask (the main frame at `matgame://<game>/<game>/`). Product ids, prices and what a purchase is worth belong to the game:

| target.method | args | result |
|---|---|---|
| `store.products` | – | `[{ id, chips, displayPrice }]`, empty only when purchases are not allowed on the device; fails when the App Store does not answer or lists none |
| `store.buy` | product id, account token (UUID) | `{ status: 'purchased', transaction }`, `{ status: 'pending' }`, `{ status: 'cancelled' }` or `{ status: 'notAllowed' }` |
| `store.unfinished` | – | the paid transactions that are not finished yet: `[{ id, productId, chips, accountToken, environment, jws }]` |
| `store.finish` | transaction id | `true`; only after the master credited `jws`: until then Apple delivers the purchase again |

The text of an error goes to the player as it is: the `GameStore` throws a German sentence of its own, never the text of StoreKit or GameKit.
The account token is the master's name for the account, so a purchase is credited only to the account that paid. Such an app never loses what it stored: `storage.set` answers after
the file is written and fails when it cannot be, and nothing replaces a `storage.json` that cannot be read. A game may add calls of its own (Kasse 13: `gameCenter`, `dashboard`, `checkoutFeedback`).

### Offline in the page (iOS)

The iOS shell is Swift: it cannot run a game's `ILocalGame` (C#). It answers `local.*` with 501 and says `local: 'page'` in `app.info`. A game that plays offline
brings the same thing in JavaScript and hands it to the transport: `new LocalTransport({ game, page: () => new MyPageLocal() })`. The SDK (`sdk/js/local.js`) runs it
when the shell says `local: 'page'`, and the C# side everywhere else. A page local game has the shapes of `ILocalGame`:

| member | does |
|---|---|
| `start(host)` | once; `host = { game, playerName, data: { load(fallback), save(value) }, emit(name, ...args), log(text) }` – `data` is the shell's storage key `local.<game>` |
| `request(method, path, body)` | the game API offline → `{ status, body }` (400+ with `{ error }`) |
| `invoke(method, args)` | a hub method offline → its result; a thrown Error refuses with its message |
| `dispose()` | optional |

Answers and events travel as JSON, as through a bridge. The shapes stay those of the online hub (VectorWings: `src/client/net/local.js`, the twin of `VectorWingsLocal`).

### The iOS shell

`ios/MatGameShell` (Swift package, iOS 17): `MatGameView(options:)` fills the screen with a WKWebView that serves the app's `Web/<game>/` folder at
`matgame://<game>/<game>/` (a secure context; a path without extension is the game's page), speaks this bridge, keeps `storage` in
Application Support/MatGame/<game>/storage.json and `secure` in the Keychain (service `MatGame.<game>`), opens `app.openBrowser` in Safari inside the app and other
addresses in Safari. Info.plist `MatGameDefaultServer` / `MatGameFixedServer` set the master; debug builds take `MATGAME_SERVER` (UI tests: `https://offline.invalid` = offline). The master sees `<game>/<version>-<build> (ios)`, debug builds `local-<build>`. A game app references the package by path
(`../../MatGame/ios/MatGameShell`, VectorWings and Kasse 13 `ios/project.yml`).
