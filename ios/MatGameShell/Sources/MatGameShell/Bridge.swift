import Foundation

/// The bridge between the page and the shell (docs/PROTOCOL.md "Bridge"): page → shell `{ id, target, method, args }`,
/// shell → page `{ id, ok, result | error, status }` and events `{ event, name, args }`. Independent of WebKit (the tests call it directly): `post` sends a
/// JSON text to the page.
/// The offline game runs in the page on iOS (`local: 'page'` in app.info, sdk/js/local.js), so `local.*` is refused.
public final class Bridge {
    private let options: ShellOptions
    private let storage: ShellStorage
    private let post: (String) -> Void
    private let openBrowser: (URL) -> Void
    private let closeBrowser: () -> Void
    private let keepAwake: (Bool) -> Void

    public init(options: ShellOptions, storage: ShellStorage, post: @escaping (String) -> Void, openBrowser: @escaping (URL) -> Void,
                closeBrowser: @escaping () -> Void = {}, keepAwake: @escaping (Bool) -> Void = { _ in }) {
        self.options = options
        self.storage = storage
        self.post = post
        self.openBrowser = openBrowser
        self.closeBrowser = closeBrowser
        self.keepAwake = keepAwake
        options.store?.onChange = { [weak self] in
            self?.emit("store", "updated")
        }
    }

    /// An event of the shell to the page: `host.on(event, (name, ...args) => …)` of sdk/js/host.js.
    public func emit(_ event: String, _ name: String, _ args: [Any] = []) {
        reply(["event": event, "name": name, "args": args])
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
            if target == "store", let store = options.store {
                guard let strings = args as? [String] else { throw BridgeError("Ungültige Kaufanfrage.") }
                let request = id
                Task { @MainActor [weak self] in
                    do {
                        let result = try await store.call(method, arguments: strings)
                        self?.reply(["id": request, "ok": true, "result": result])
                    } catch {
                        self?.reply(["id": request, "ok": false, "error": error.localizedDescription, "status": 400])
                    }
                }
                return
            }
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
                "device": options.device,
                "game": options.gameId,
                "title": options.title,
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
        case ("app", "closeBrowser"):
            closeBrowser()
            return nil
        case ("app", "keepAwake"):
            guard let on = args.first as? Bool else { throw BridgeError("Nur true oder false.") }
            keepAwake(on)
            return nil
        case ("app", "fullscreen"), ("app", "quit"):
            // the game always fills the screen; an iOS app is not closed by itself
            return nil
        case ("storage", "get"):
            if options.store != nil { try storage.checkReadable() }
            return storage.get(try key(arg(0)))
        case ("storage", "set"):
            try save(key(arg(0)), value: arg(1))
            return nil
        case ("storage", "remove"):
            try save(key(arg(0)), value: nil)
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

    private func save(_ key: String, value: String?) throws {
        if options.store != nil {
            // A purchase may only be acknowledged after the wallet is durably stored.
            try storage.commit(key, value)
        } else {
            storage.set(key, value)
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
