<div align="center">

<img src="src/MatGame/wwwroot/img/logo-mark.svg" alt="MatGame" width="96">

# MatGame

**Der Server der Mat-Spiele: ein Portal, ein Konto, alle Spiele – im Browser und in den Apps.**

</div>

---

MatGame ist der **Master** für BunnyWarfare, King Bee, TurboToys und alle späteren Mat-Spiele: eine Docker-App, in der die Spiele als **Plugins**
stecken. Das öffentliche Portal ist unter [games.matcloud.info](https://games.matcloud.info/) erreichbar. Es bietet:

- 🎮 **das Portal** – alle Spiele als Karten, ein Klick startet das Spiel im Browser,
- 📊 **FPS-Anzeige** – im Portal auf **FPS** tippen oder im Spiel **F8** drücken. **Umschalt + F8** wechselt die Ecke. Der Browser speichert beides für alle Spiele. Die Anzeige schätzt die Bildrate anhand der Zeichenzyklen der größten aktiven Spielfläche. In Menüs ohne laufende Canvas-Animation steht „FPS · Browser“ für die Bildrate des Browsers.
- 👤 **ein Konto für alle Spiele** – oder einfach **als Gast** losspielen (abschaltbar), später ein Konto daraus machen,
- 📱 **die Geräte-Anmeldung der Apps** – die App zeigt einen Code, man bestätigt ihn im Browser (`/link`),
- 🌐 **die Online-Partien jedes Spiels** – Lobbys, Partien, Ranglisten des Plugins unter `/<spiel>/`,
- 🛠️ **die Administration** (`/Admin`, MatUi) – Konten, Geräte, Spiele an/aus, Mindestversion der Apps, Einstellungen, und je Spiel seine eigene Abteilung (BunnyWarfare: Welten, Waffen …),
- 🔎 **Discovery für die Apps** – `/.well-known/matgame` sagt, welche Spiele es gibt, welche Version die App mindestens braucht und ob der Server umgezogen ist.

Die Apps spielen **offline** immer als Gast gegen Bots und **online** gegen einen Master: ab Werk der offizielle, im Spiel kann man jede andere
MatGame-Instanz eintragen. Das Konzept steht in [docs/KONZEPT.md](docs/KONZEPT.md), das Protokoll in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Schnellstart

```bash
docker compose up -d          # Release (:latest)  → http://localhost:2770
```

Das **erste Konto**, das sich registriert, ist der Administrator. Die Datenbank (PostgreSQL 17) läuft im selben Stack.

| Datei | Kanal | Image |
|---|---|---|
| `docker-compose.yml` | Release (Branch `main`) | `ghcr.io/real-ttx/matgame:latest` |
| `docker-compose.dev.yml` | Nightly (Branch `dev`) | `ghcr.io/real-ttx/matgame:nightly` |
| `docker-compose.local.yml` | lokal gebaut (mit pgAdmin) | `matgame:local` |

## Einstellungen

Keine Variable ist nötig. Optional (Umgebung des Dienstes `web`):

| Variable | Bedeutung |
|---|---|
| `MATGAME_GAMES` | nur diese Spiele laden, z. B. `bunnywarfare,kingbee` (Standard: alle eingebauten) |
| `MATGAME_PORT` | ein anderer Port des Hosts (Standard 2770; das eigene Image von TurboToys setzt 2773) |
| `MATGAME_DB` | eine andere PostgreSQL-Verbindung (Standard: der `db`-Dienst des Stacks) |
| `MAT_PUBLIC_URL` | die öffentliche Adresse für die Geräte-Anmeldung. Für das öffentliche Portal in der Compose-`.env` auf `https://games.matcloud.info` setzen. Ohne Vorgabe gilt die Adresse des Aufrufs. |
| `MAT_API_KEY` | der Schlüssel der Mat-Plattform-API (`/api/state`, `/api/configure`, `/api/actions`) für Mattiverse |
| `MATIDENTITY_AUTHORITY` | Anmeldung über MatIdentity (Single Sign-on); ohne: nur die eigene Anmeldung |
| `MATIDENTITY_CLIENT_ID` / `MATIDENTITY_CLIENT_SECRET` | der Client von MatGame in MatIdentity (Standard-Id: `matgame`) |
| `MATIDENTITY_INTERNAL_URL` | wo MatGame MatIdentity im Docker-Netz erreicht (optional) |

Name des Servers, Registrierung, Gäste und eine neue Adresse (Domainwechsel) stellt man in **Administration → Einstellungen** ein.

## Spiele

| Spiel | Repo | Adresse | Plugin |
|---|---|---|---|
| Beyond the Map | Nachbarordner `../BeyondTheMap` | `/beyondthemap/` | `BeyondTheMap.Module` (Einzelspieler-Abenteuer mit zwei Welten und Spielstand im MatGame-Konto) |
| PocketGolf | [Real-TTX/PocketGolf](https://github.com/Real-TTX/PocketGolf) | `/pocketgolf/` | `PocketGolf.Web` (3D-Minigolf, Mehrspieler und Bots) |
| StuntEx | [Real-TTX/StuntEx](https://github.com/Real-TTX/StuntEx) | `/stuntex/` | `StuntEx.Module` |
| BunnyWarfare | [Real-TTX/BunnyWarfare](https://github.com/Real-TTX/BunnyWarfare) | `/bunnywarfare/` | `BunnyWarfare.Module` |
| King Bee | [Real-TTX/KingBee](https://github.com/Real-TTX/KingBee) | `/kingbee/` | `KingBee.Module` |
| TurboToys | [Real-TTX/TurboToys](https://github.com/Real-TTX/TurboToys) | `/turbotoys/` | `TurboToys.Module` |
| DriftKing | [Real-TTX/DriftKing](https://github.com/Real-TTX/DriftKing) | `/driftking/` | `DriftKing.Module` (eingebaut, wenn `../DriftKing` da ist) |
| VectorWings | [Real-TTX/VectorWings](https://github.com/Real-TTX/VectorWings) | `/vectorwings/` | `VectorWings.Module` |

Die Spiele werden **aus den Nachbar-Repos** eingebaut: Alle Repos liegen nebeneinander (`Development/MatGame`, `Development/StuntEx`, `Development/BunnyWarfare`,
`Development/KingBee`, `Development/TurboToys`, `Development/VectorWings`), lokal genauso wie in der CI und im Docker-Build.

Unter `/stuntex/` öffnet StuntEx seine Garage. Fahrzeug und Getriebe stehen für die HD-Cockpitfahrt unter `/stuntex/fahren` bereit. Über `/stuntex/editor` entwerfen Besucher eigene Rundkurse mit Rampen und speichern sie im Browser. MatGame liefert Spiel, Grafik und Fahrzeuge selbst aus.

## Entwickeln

Für Beyond the Map binden die Redeploy-Skripte `../BeyondTheMap/src` automatisch ein. Bei direktem Compose-Aufruf `-f docker-compose.local.yml -f docker-compose.beyondthemap.yml` verwenden. Der Einzelspieler startet ohne Anmeldung. Mit MatGame-Konto speichert er seinen Fortschritt im Schema `beyondthemap`. Unter `/Admin/BeyondTheMap` steht die Anzahl der Spielstände pro Fortschrittsstufe.

PocketGolf wird beim lokalen Build aus `../PocketGolf` eingebunden. Die Redeploy-Skripte erkennen den Ordner. Bei einem direkten Docker-Build die Compose-Dateien mit `-f docker-compose.local.yml -f docker-compose.pocketgolf.yml` kombinieren. Die Verwaltung für Räume und Spielwelten liegt unter `/Admin/PocketGolf`. Der Reverse-Proxy muss WebSockets für `/pocketgolf/hub` weiterleiten.

```powershell
./scripts/redeploy.ps1                 # baut MatGame mit beiden Spielen und startet den lokalen Stack
./scripts/redeploy.ps1 -Games none     # ohne Spiele (nur der Host)
./scripts/redeploy.ps1 -Clean          # mit leerer Datenbank
```

- App http://localhost:2770 · pgAdmin http://localhost:2790 · Postgres `localhost:2775` (Benutzer/Passwort `matgame`)
- `dotnet build MatGame.slnx`, `dotnet test MatGame.slnx` (die Tests des ganzen Hosts laufen mit `MATGAME_TEST_DB`, siehe [CLAUDE.md](CLAUDE.md))
- `-p:MatGameGames=none` baut den Host ohne Spiele.

## Apps

`src/MatGame.Shell` ist die App-Hülle für Windows: ein Fenster mit WebView2, in dem der Browser-Teil eines Spiels aus der exe selbst läuft, mit der Brücke zum
Offline-Spielkern, sicherem Speicher für die Anmeldung, Selbstinstallation (pro Benutzer, ohne Administrator) und Updates aus den GitHub-Releases des Spiels.
Jedes Spiel hat ein eigenes App-Projekt (`BunnyWarfare.App`, `KingBee.App`); dessen CI legt `<Spiel>.exe` und das Update-Manifest in die Releases
`release-channel` (main) und `nightly-channel` (dev). In der App wählt man unter **Server** einen Master (Standard: `MatGameDefaultServer` des Spiels) oder spielt offline.
`ios/MatGameShell` ist die Hülle für iPhone und iPad (Swift-Paket, WKWebView) mit derselben Brücke. Offline läuft das Spiel dort in der Seite selbst
(`LocalTransport({ game, page })`, docs/PROTOCOL.md „Offline in the page“). Apps darauf sind VectorWings und Kasse 13 (`VectorWings/ios`, `Kasse13/ios`, diese mit Käufen über StoreKit). Android folgt später.

## Lizenz

© Matthias Schmoldt. Alle Rechte vorbehalten.
