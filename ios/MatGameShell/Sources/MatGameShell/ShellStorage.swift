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
    private let lock = NSLock()

    public init(directory: URL, secrets: SecretStore) {
        file = directory.appendingPathComponent("storage.json")
        self.secrets = secrets
        if let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode([String: String].self, from: data) {
            values = saved
        } else {
            values = [:]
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
