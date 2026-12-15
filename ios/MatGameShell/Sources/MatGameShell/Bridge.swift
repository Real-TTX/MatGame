import Foundation

/// The bridge between the page and the shell (docs/PROTOCOL.md "Bridge"): page → shell `{ id, target, method, args }`,
/// shell → page `{ id, ok, result | error, status }`. Independent of WebKit (the tests call it directly): `post` sends a JSON text to the page.
/// The offline game runs in the page on iOS (`local: 'page'` in app.info, sdk/js/local.js), so `local.*` is refused.
public final class Bridge {
    private let options: ShellOptions
    private let storage: ShellStorage
    private let post: (String) -> Void
    private let openBrowser: (URL) -> Void

    public init(options: ShellOptions, storage: ShellStorage, post: @escaping (String) -> Void, openBrowser: @escaping (URL) -> Void) {
        self.options = options
        self.storage = storage
        self.post = post
        self.openBrowser = openBrowser
    }

    /// Handles one message of the page and answers it (never throws: an error becomes `ok: false`).
    public func handle(_ text: String) {
        var id: Any = 0
        do {
            guard let data = text.data(using: .utf8), let message = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
                throw BridgeError("Ungültige Nachricht.")
            }
            id = message["id"] ?? 0
            let target = message["target"] as? String ?? ""
            let method = message["method"] as? String ?? ""
            let args = message["args"] as? [Any] ?? []
            let result = try dispatch(target, method, args)
            reply(["id": id, "ok": true, "result": result ?? NSNull()])
        } catch let error as BridgeError {
            reply(["id": id, "ok": false, "error": error.message, "status": error.status])
        } catch {
            ShellLog.write("bridge error: \(error)")
            reply(["id": id, "ok": false, "error": "Fehler in der App.", "status": 500])
        }
    }

    private func reply(_ message: [String: Any]) {
        guard let data = try? JSONSerialization.data(withJSONObject: message), let text = String(data: data, encoding: .utf8) else { return }
        post(text)
    }

    private func dispatch(_ target: String, _ method: String, _ args: [Any]) throws -> Any? {
        func arg(_ index: Int) -> String? { index < args.count ? args[index] as? String : nil }
        switch (target, method) {
        case ("app", "info"):
            return [
                "platform": "ios",
                "game": options.gameId,
                "version": options.version,
                "defaultServer": options.defaultServer ?? NSNull(),
                "fixedServer": options.fixedServer && options.defaultServer != nil,
                "channel": options.channel,
                "local": "page",
            ] as [String: Any]
        case ("app", "openBrowser"):
            guard let text = arg(0), let url = URL(string: text), ["http", "https"].contains(url.scheme?.lowercased() ?? "") else {
                throw BridgeError("Nur http- und https-Adressen.")
            }
            openBrowser(url)
            return nil
        case ("app", "fullscreen"), ("app", "quit"):
            // the game always fills the screen; an iOS app is not closed by itself
            return nil
        case ("storage", "get"):
            return storage.get(try key(arg(0)))
        case ("storage", "set"):
            storage.set(try key(arg(0)), arg(1))
            return nil
        case ("storage", "remove"):
            storage.set(try key(arg(0)), nil)
            return nil
        case ("secure", "get"):
            return storage.getSecret(try key(arg(0)))
        case ("secure", "set"):
            storage.setSecret(try key(arg(0)), arg(1))
            return nil
        case ("secure", "remove"):
            storage.setSecret(try key(arg(0)), nil)
            return nil
        case ("local", _):
            throw BridgeError("Offline läuft das Spiel in der Seite (local: 'page').", status: 501)
        default:
            throw BridgeError("Unbekannter Aufruf \(target).\(method).")
        }
    }

    private func key(_ key: String?) throws -> String {
        guard let key, !key.trimmingCharacters(in: .whitespaces).isEmpty, key.count <= 200 else { throw BridgeError("Ungültiger Schlüssel.") }
        return key
    }

    /// The script that sends a reply to the page: the `matgame-bridge` event with the JSON text as detail (sdk/js/host.js).
    public static func script(for json: String) -> String {
        let literal = (try? JSONSerialization.data(withJSONObject: [json], options: [.fragmentsAllowed]))
            .flatMap { String(data: $0, encoding: .utf8) }
            .map { String($0.dropFirst().dropLast()) } ?? "\"\""
        return "window.dispatchEvent(new CustomEvent('matgame-bridge', { detail: \(literal) }));"
    }
}

struct BridgeError: Error {
    let message: String
    let status: Int

    init(_ message: String, status: Int = 400) {
        self.message = message
        self.status = status
    }
}
