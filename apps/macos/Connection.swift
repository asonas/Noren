import Foundation
import Observation
import KonpeitoAPI
import ReaderCore

func writeMessage(_ error: KonpeitoError) -> String {
    switch error {
    case .authentication, .rateLimited, .connection: return connectionMessage(error)
    case .httpStatus(let code): return "既読を保存できませんでした (\(code))"
    default: return "既読を保存できませんでした"
    }
}

#if NOREN_LOCAL
private final class LocalTokens {
    private var values: [KonpeitoServer: String] = [:]
    func save(_ token: String, for server: KonpeitoServer) throws { values[server] = token }
    func load(for server: KonpeitoServer) throws -> String? { values[server] }
    func hasToken(for server: KonpeitoServer) throws -> Bool { values[server] != nil }
    func delete(for server: KonpeitoServer) throws { values[server] = nil }
}
#endif

func connectionMessage(_ error: Error) -> String {
    switch error as? KonpeitoError {
    case .authentication: return "アクセストークンが正しくありません"
    case .rateLimited: return "アクセスが多すぎます。しばらく待ってください"
    case .connection: return "konpeito につながりません"
    default: return "konpeito の応答を読み取れません"
    }
}

@MainActor @Observable final class Connection {
    var model: ReaderModel?
    var urlText = UserDefaults.standard.string(forKey: "konpeitoURL") ?? ""
    var tokenText = ""
    var message: String?
    var isConnecting = false
    var hasSavedToken = false
    var hasSavedConnection = UserDefaults.standard.string(forKey: "konpeitoURL") != nil
    #if NOREN_LOCAL
    private let tokens = LocalTokens()
    #else
    private let tokens = KonpeitoTokenStore()
    #endif
    private var revision = 0
    // Where the token still in the field was sent, so it never goes to another server.
    private var attemptedDestination: KonpeitoServer?

    private func discardToken(unlessSentTo server: KonpeitoServer) {
        guard let attemptedDestination, attemptedDestination != server else { return }
        tokenText = ""
        self.attemptedDestination = nil
    }

    func checkDestination() {
        guard let server = try? KonpeitoServer(destinationOf: urlText) else { return }
        discardToken(unlessSentTo: server)
    }

    private func server(_ input: String) throws -> KonpeitoServer {
        let server = try KonpeitoServer(input)
        #if NOREN_LOCAL
        guard ["localhost", "127.0.0.1"].contains(server.origin.host) else { throw KonpeitoError.unreadableResponse }
        #endif
        return server
    }

    func refreshSavedToken() {
        guard let server = try? server(urlText) else { hasSavedToken = false; return }
        hasSavedToken = (try? tokens.hasToken(for: server)) ?? false
    }

    func restore() async {
        #if NOREN_LOCAL
        let env = ProcessInfo.processInfo.environment
        guard let url = env["KONPEITO_URL"], let token = env["KONPEITO_TOKEN"] else { return }
        urlText = url
        tokenText = token
        await connect()
        #else
        refreshSavedToken()
        if hasSavedToken { await connect() }
        #endif
    }

    func connect() async {
        guard !isConnecting else { return }
        let server: KonpeitoServer
        do { server = try self.server(urlText) }
        catch { message = "konpeito の URL を確認してください"; return }
        discardToken(unlessSentTo: server)
        let entered = tokenText.trimmingCharacters(in: .whitespacesAndNewlines)
        let token: String
        do {
            token = entered.isEmpty ? (try tokens.load(for: server) ?? "") : entered
        } catch { message = "保存済みのトークンを読み取れません"; return }
        guard !token.isEmpty else {
            message = "アクセストークンを入力してください"
            return
        }
        guard token.unicodeScalars.allSatisfy({ $0.value >= 0x21 && $0.value <= 0x7e }) else {
            message = "アクセストークンに使えない文字があります"
            return
        }
        isConnecting = true
        message = nil
        revision += 1
        let ticket = revision
        defer { isConnecting = false }
        attemptedDestination = entered.isEmpty ? nil : server
        let client = KonpeitoClient(server: server, token: token)
        do {
            let bootstrap = try await client.bootstrap()
            guard ticket == revision else { return }
            try tokens.save(token, for: server)
            UserDefaults.standard.set(server.origin.absoluteString, forKey: "konpeitoURL")
            hasSavedConnection = true
            urlText = server.origin.absoluteString
            tokenText = ""
            attemptedDestination = nil
            hasSavedToken = true
            let reader = ReaderModel(client: client, bootstrap: bootstrap)
            model = reader
            await reader.select(.unread)
        } catch { if ticket == revision { message = connectionMessage(error) } }
    }

    func forget() {
        revision += 1
        do {
            if let saved = UserDefaults.standard.string(forKey: "konpeitoURL") {
                try tokens.delete(for: server(saved))
            }
            UserDefaults.standard.removeObject(forKey: "konpeitoURL")
            hasSavedConnection = false
            model = nil
            urlText = ""
            tokenText = ""
            attemptedDestination = nil
            hasSavedToken = false
            message = nil
        } catch { message = "接続を消せませんでした" }
    }
}
