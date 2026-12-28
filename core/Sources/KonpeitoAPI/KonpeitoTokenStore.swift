import Foundation
import Security

public struct KonpeitoTokenStore: Sendable {
    public enum StoreError: Error { case status(OSStatus), invalidData }
    public init() {}
    private func query(_ server: KonpeitoServer) -> [String: Any] {
        let url = server.origin
        return [kSecClass as String: kSecClassInternetPassword,
                kSecAttrProtocol as String: url.scheme == "https" ? kSecAttrProtocolHTTPS : kSecAttrProtocolHTTP,
                kSecAttrServer as String: url.host!,
                kSecAttrPort as String: url.port ?? (url.scheme == "https" ? 443 : 80),
                kSecAttrAccount as String: "access-token",
                kSecAttrSynchronizable as String: false]
    }
    public func save(_ token: String, for server: KonpeitoServer) throws {
        let q = query(server)
        let data = Data(token.utf8)
        let status = SecItemUpdate(q as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        if status == errSecItemNotFound {
            var add = q
            add[kSecValueData as String] = data
            add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            try check(SecItemAdd(add as CFDictionary, nil))
        } else { try check(status) }
    }
    public func hasToken(for server: KonpeitoServer) throws -> Bool {
        var q = query(server)
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        let status = SecItemCopyMatching(q as CFDictionary, nil)
        if status == errSecItemNotFound { return false }
        try check(status)
        return true
    }
    public func load(for server: KonpeitoServer) throws -> String? {
        var q = query(server)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        try check(status)
        guard let data = result as? Data, let token = String(data: data, encoding: .utf8) else { throw StoreError.invalidData }
        return token
    }
    public func delete(for server: KonpeitoServer) throws {
        let status = SecItemDelete(query(server) as CFDictionary)
        if status != errSecItemNotFound { try check(status) }
    }
    private func check(_ status: OSStatus) throws {
        if status != errSecSuccess { throw StoreError.status(status) }
    }
}
