import XCTest
@testable import MatGameShell

final class MemorySecrets: SecretStore {
    var values: [String: String] = [:]
    func get(_ key: String) -> String? { values[key] }
    func set(_ key: String, _ value: String?) { values[key] = value }
}

final class WebFilesTests: XCTestCase {
    private var root: URL!

    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let game = root.appendingPathComponent("demo/vendor")
        try FileManager.default.createDirectory(at: game, withIntermediateDirectories: true)
        try Data("<html>".utf8).write(to: root.appendingPathComponent("demo/index.html"))
        try Data("export {}".utf8).write(to: game.appendingPathComponent("bundle.js"))
        try Data("secret".utf8).write(to: FileManager.default.temporaryDirectory.appendingPathComponent("outside.txt"))
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: root)
    }

    func testServesFilesAndTheGamePageForAddressesWithoutExtension() {
        let files = WebFiles(root: root, gameId: "demo")
        XCTAssertEqual(files.resolve("/demo/vendor/bundle.js")?.lastPathComponent, "bundle.js")
        XCTAssertEqual(files.resolve("/demo/")?.lastPathComponent, "index.html")
        XCTAssertEqual(files.resolve("/demo/map")?.lastPathComponent, "index.html")
        XCTAssertEqual(files.resolve("/")?.lastPathComponent, "index.html")
        XCTAssertNil(files.resolve("/demo/vendor/missing.js"))
        XCTAssertEqual(files.resolve("/demo/vendor")?.lastPathComponent, "index.html")
    }

    func testNeverLeavesTheWebRoot() {
        let files = WebFiles(root: root, gameId: "demo")
        XCTAssertNil(files.resolve("/../outside.txt"))
        XCTAssertNil(files.resolve("/demo/%2E%2E/%2E%2E/outside.txt"))
        XCTAssertNil(files.resolve("/demo/./index.html"))
    }

    func testContentTypes() {
        XCTAssertEqual(MimeTypes.of("/demo/vendor/bundle.js"), "text/javascript; charset=utf-8")
        XCTAssertEqual(MimeTypes.of("/demo/img/cover.JPG"), "image/jpeg")
        XCTAssertEqual(MimeTypes.of("/demo/file.unknown"), "application/octet-stream")
    }
}

final class BridgeTests: XCTestCase {
    private var directory: URL!
    private var secrets: MemorySecrets!
    private var replies: [[String: Any]] = []
    private var opened: [URL] = []

    override func setUp() {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        secrets = MemorySecrets()
        replies = []
        opened = []
    }

    override func tearDown() {
        try? FileManager.default.removeItem(at: directory)
    }

    private func bridge() -> Bridge {
        var options = ShellOptions(gameId: "demo", title: "Demo", defaultServer: "https://games.example.net", bundle: Bundle(for: Self.self))
        options.dataDirectory = directory
        return Bridge(options: options, storage: ShellStorage(directory: directory, secrets: secrets),
                      post: { [unowned self] text in
                          self.replies.append(try! JSONSerialization.jsonObject(with: Data(text.utf8)) as! [String: Any])
                      },
                      openBrowser: { [unowned self] url in self.opened.append(url) })
    }

    private func call(_ bridge: Bridge, _ target: String, _ method: String, _ args: [Any] = [], id: Int = 1) -> [String: Any] {
        let data = try! JSONSerialization.data(withJSONObject: ["id": id, "target": target, "method": method, "args": args])
        bridge.handle(String(data: data, encoding: .utf8)!)
        return replies.last!
    }

    func testInfoTellsThePageToRunTheOfflineGameItself() {
        let reply = call(bridge(), "app", "info", id: 7)
        XCTAssertEqual(reply["id"] as? Int, 7)
        XCTAssertEqual(reply["ok"] as? Bool, true)
        let info = reply["result"] as! [String: Any]
        XCTAssertEqual(info["platform"] as? String, "ios")
        XCTAssertEqual(info["game"] as? String, "demo")
        XCTAssertEqual(info["defaultServer"] as? String, "https://games.example.net")
        XCTAssertEqual(info["local"] as? String, "page")
        XCTAssertEqual(info["fixedServer"] as? Bool, false)
        XCTAssertNotNil(info["version"] as? String)
    }

    func testAFixedServerNeedsADefaultServer() {
        var options = ShellOptions(gameId: "demo", title: "Demo", defaultServer: "https://games.example.net", fixedServer: true, bundle: Bundle(for: Self.self))
        options.dataDirectory = directory
        let fixed = Bridge(options: options, storage: ShellStorage(directory: directory, secrets: secrets),
                           post: { [unowned self] text in self.replies.append(try! JSONSerialization.jsonObject(with: Data(text.utf8)) as! [String: Any]) },
                           openBrowser: { _ in })
        XCTAssertEqual((call(fixed, "app", "info")["result"] as! [String: Any])["fixedServer"] as? Bool, true)
        options.defaultServer = nil
        let none = Bridge(options: options, storage: ShellStorage(directory: directory, secrets: secrets),
                          post: { [unowned self] text in self.replies.append(try! JSONSerialization.jsonObject(with: Data(text.utf8)) as! [String: Any]) },
                          openBrowser: { _ in })
        XCTAssertEqual((call(none, "app", "info")["result"] as! [String: Any])["fixedServer"] as? Bool, false)
    }

    func testStorageSurvivesANewBridgeAndSecretsGoToTheSecretStore() {
        let first = bridge()
        _ = call(first, "storage", "set", ["servers", "{\"current\":null}"])
        _ = call(first, "secure", "set", ["token:https://games.example.net", "abc"])
        XCTAssertEqual(secrets.values["token:https://games.example.net"], "abc")

        let second = bridge()
        XCTAssertEqual(call(second, "storage", "get", ["servers"])["result"] as? String, "{\"current\":null}")
        XCTAssertEqual(call(second, "secure", "get", ["token:https://games.example.net"])["result"] as? String, "abc")
        _ = call(second, "storage", "remove", ["servers"])
        _ = call(second, "secure", "remove", ["token:https://games.example.net"])
        XCTAssertTrue(call(second, "storage", "get", ["servers"])["result"] is NSNull)
        XCTAssertNil(secrets.values["token:https://games.example.net"])
    }

    func testRefusesWhatTheShellDoesNotDo() {
        let bridge = bridge()
        let local = call(bridge, "local", "start", ["demo"])
        XCTAssertEqual(local["ok"] as? Bool, false)
        XCTAssertEqual(local["status"] as? Int, 501)
        XCTAssertEqual(call(bridge, "app", "dance")["error"] as? String, "Unbekannter Aufruf app.dance.")
        XCTAssertEqual(call(bridge, "storage", "get", [""])["error"] as? String, "Ungültiger Schlüssel.")
        XCTAssertEqual(call(bridge, "app", "openBrowser", ["file:///etc/passwd"])["ok"] as? Bool, false)
        XCTAssertTrue(opened.isEmpty)
        XCTAssertEqual(call(bridge, "app", "openBrowser", ["https://games.example.net/link?code=ABC"])["ok"] as? Bool, true)
        XCTAssertEqual(opened.map(\.absoluteString), ["https://games.example.net/link?code=ABC"])
        bridge.handle("not json")
        XCTAssertEqual(replies.last?["ok"] as? Bool, false)
    }

    func testTheReplyScriptCarriesTheJsonAsOneString() {
        let script = Bridge.script(for: #"{"id":1,"ok":true,"result":"a'b\"c</script>"}"#)
        XCTAssertTrue(script.hasPrefix("window.dispatchEvent(new CustomEvent('matgame-bridge', { detail: \""))
        XCTAssertTrue(script.hasSuffix("\" }));"))
        XCTAssertFalse(script.contains("detail: {"))
    }
}
