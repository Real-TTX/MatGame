import Foundation
import Security

/// Secrets of the page (the device tokens per master): the Keychain on the device, a dictionary in the tests.
public protocol SecretStore {
    func get(_ key: String) -> String?
    func set(_ key: String, _ value: String?)
}

/// The bridge's storage and secure targets: storage.json in Application Support/MatGame/<game> (keys → JSON text), secrets in the Keychain.
public final class ShellStorage {
    private let file: URL
    private let secrets: SecretStore
    private var values: [String: String]
    private var unreadable = false
    private let lock = NSLock()

    public init(directory: URL, secrets: SecretStore) {
        file = directory.appendingPathComponent("storage.json")
        self.secrets = secrets
        do {
            values = try JSONDecoder().decode([String: String].self, from: Data(contentsOf: file))
        } catch {
            let failure = error as NSError
            unreadable = !(failure.domain == NSCocoaErrorDomain && failure.code == NSFileReadNoSuchFileError)
            values = [:]
        }
    }

    func checkReadable() throws {
        if unreadable { throw BridgeError("Spielstand nicht lesbar. Bitte starte die App neu.", status: 500) }
    }

    /// For shops, neither acknowledge a failed write nor let an unreadable wallet be replaced.
    func commit(_ key: String, _ value: String?) throws {
        try checkReadable()
        lock.lock(); defer { lock.unlock() }
        var saved = values
        saved[key] = value
        do {
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONEncoder().encode(saved).write(to: file, options: [.atomic])
            values = saved
        } catch {
            throw BridgeError("Speichern fehlgeschlagen. Prüfe den freien Speicherplatz.", status: 500)
        }
    }

    public func get(_ key: String) -> String? {
        lock.lock(); defer { lock.unlock() }
        return values[key]
    }

    /// nil removes the key.
    public func set(_ key: String, _ value: String?) {
        lock.lock(); defer { lock.unlock() }
        values[key] = value
        do {
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONEncoder().encode(values).write(to: file, options: [.atomic])
        } catch {
            ShellLog.write("storage: \(error.localizedDescription)")
        }
    }

    public func getSecret(_ key: String) -> String? {
        secrets.get(key)
    }

    public func setSecret(_ key: String, _ value: String?) {
        secrets.set(key, value)
    }
}

/// The Keychain of the device: one generic password per key under the service `MatGame.<game>`, readable after the first unlock (no iCloud sync).
public struct KeychainSecrets: SecretStore {
    private let service: String

    public init(gameId: String) {
        service = "MatGame.\(gameId)"
    }

    private func query(_ key: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: key]
    }

    public func get(_ key: String) -> String? {
        var q = query(key)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var item: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &item) == errSecSuccess, let data = item as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    /// Forgets every secret of the game.
    public func removeAll() {
        SecItemDelete([kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service] as CFDictionary)
    }

    public func set(_ key: String, _ value: String?) {
        SecItemDelete(query(key) as CFDictionary)
        guard let value else { return }
        var q = query(key)
        q[kSecValueData as String] = Data(value.utf8)
        q[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        let status = SecItemAdd(q as CFDictionary, nil)
        if status != errSecSuccess { ShellLog.write("keychain: \(status)") }
    }
}
