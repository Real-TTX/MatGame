import XCTest
@testable import MatGameShell

private final class FakeStore: GameStore {
    var onChange: (() -> Void)?

    @MainActor func call(_ method: String, arguments: [String]) async throws -> Any {
        ["method": method, "arguments": arguments] as [String: Any]
    }
}

final class StoreBridgeTests: XCTestCase {
    func testStoreRequestsAreOptInAndRepliesKeepTheRequestID() async throws {
        let location = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let storage = ShellStorage(directory: location, secrets: MemorySecrets())
        var options = ShellOptions(gameId: "demo", title: "Test", bundle: Bundle(for: Self.self))
        let request = #"{"id":42,"target":"store","method":"buy","args":["abc"]}"#
        let refused = Bridge(options: options, storage: storage, post: { text in
            XCTAssertTrue(text.contains(#""ok":false"#))
        }, openBrowser: { _ in })
        refused.handle(request)
        let store = FakeStore()
        options.store = store
        let done = expectation(description: "store reply and update")
        done.expectedFulfillmentCount = 2
        let enabled = Bridge(options: options, storage: storage, post: { text in
            let reply = try! JSONSerialization.jsonObject(with: Data(text.utf8)) as! [String: Any]
            if let event = reply["event"] as? String {
                XCTAssertEqual(event, "store")
                XCTAssertEqual(reply["name"] as? String, "updated")
            } else {
                XCTAssertEqual(reply["id"] as? Int, 42)
                let result = reply["result"] as? [String: Any]
                XCTAssertEqual(result?["method"] as? String, "buy")
                XCTAssertEqual(result?["arguments"] as? [String], ["abc"])
            }
            done.fulfill()
        }, openBrowser: { _ in })
        store.onChange?()
        enabled.handle(request)
        await fulfillment(of: [done], timeout: 5)
        withExtendedLifetime(enabled) {}
    }

    func testUncommittedWalletIsNeverVisible() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: dir) }
        let storage = ShellStorage(directory: dir, secrets: MemorySecrets())
        try storage.commit("wallet", "100")
        XCTAssertEqual(ShellStorage(directory: dir, secrets: MemorySecrets()).get("wallet"), "100")
        let file = dir.appendingPathComponent("storage.json")
        try Data("invalid".utf8).write(to: file)
        let corrupt = ShellStorage(directory: dir, secrets: MemorySecrets())
        XCTAssertThrowsError(try corrupt.checkReadable())
        XCTAssertThrowsError(try corrupt.commit("wallet", "200"))
        try FileManager.default.removeItem(at: file)
        try FileManager.default.createDirectory(at: file, withIntermediateDirectories: false)
        XCTAssertThrowsError(try storage.commit("wallet", "200"))
        XCTAssertEqual(storage.get("wallet"), "100")
    }
}
