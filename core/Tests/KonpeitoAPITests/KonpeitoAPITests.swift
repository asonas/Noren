import XCTest
import Network
@testable import KonpeitoAPI

final class LocalHTTPServer: @unchecked Sendable {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "Sansaku.test.http")
    private let lock = NSLock()
    private var received = 0
    private var bearerReceived = false
    private var target: String?
    var count: Int { lock.withLock { received } }
    var hasBearer: Bool { lock.withLock { bearerReceived } }
    var requestTarget: String? { lock.withLock { target } }
    private init(_ listener: NWListener, status: Int, body: String, location: String?) {
        self.listener = listener
        listener.newConnectionHandler = { [weak self] connection in
            guard let server = self else { connection.cancel(); return }
            connection.start(queue: server.queue)
            connection.receive(minimumIncompleteLength: 1, maximumLength: 65536) { data, _, _, _ in
                server.lock.withLock {
                    server.received += 1
                    server.target = String(decoding: data ?? Data(), as: UTF8.self).split(separator: " ").dropFirst().first.map(String.init)
                    server.bearerReceived = String(decoding: data ?? Data(), as: UTF8.self).lowercased().contains("authorization: bearer ")
                }
                let redirect = location.map { "Location: \($0)\r\n" } ?? ""
                let response = "HTTP/1.1 \(status) Test\r\n\(redirect)Content-Length: \(body.utf8.count)\r\nConnection: close\r\n\r\n\(body)"
                connection.send(content: Data(response.utf8), completion: .contentProcessed { _ in connection.cancel() })
            }
        }
    }
    static func start(status: Int = 200, body: String = "{}", location: String? = nil) async throws -> LocalHTTPServer {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        let server = LocalHTTPServer(try NWListener(using: parameters), status: status, body: body, location: location)
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, any Error>) in
            server.listener.stateUpdateHandler = { state in
                switch state {
                case .ready: continuation.resume()
                case .failed(let error): continuation.resume(throwing: error)
                default: break
                }
            }
            server.listener.start(queue: server.queue)
        }
        return server
    }
    var origin: String { "http://127.0.0.1:\(listener.port!.rawValue)" }
    func stop() { listener.cancel() }
}

@MainActor final class KonpeitoAPITests: XCTestCase {
    func testUnreadOnlyFeedsSetting() throws {
        for (field, expected) in [("", nil as Bool?), (#", "unread_only_feeds":true"#, true), (#", "unread_only_feeds":false"#, false)] {
            let json = #"{"feeds":[],"tags":[],"unread_count":0,"settings":{"default_sort":"desc""# + field + "}}"
            let bootstrap = try snakeDecoder().decode(Bootstrap.self, from: Data(json.utf8))
            XCTAssertEqual(bootstrap.settings.unreadOnlyFeeds, expected)
        }
    }

    func testScopeRequests() async throws {
        for (scope, stream, filter) in [
            (ItemScope.all, "all", [String: String]()),
            (.unread, "unread", [:]),
            (.bookmarked, "bookmarked", [:]),
            (.feed(7), "unread", ["feed_id": "7"]),
            (.tag(9), "unread", ["tag_id": "9"]),
            (.recommended, "", [:])
        ] {
            let server = try await LocalHTTPServer.start(body: #"{"items":[],"version":1}"#)
            defer { server.stop() }
            let client = KonpeitoClient(server: try KonpeitoServer(server.origin), token: "local")
            let page = try await client.items(scope: scope, order: .asc, cursor: "a+b/=", limit: 17)
            XCTAssertNil(page.nextCursor)
            let target = try XCTUnwrap(server.requestTarget)
            let parts = try XCTUnwrap(URLComponents(string: target))
            let query = Dictionary(uniqueKeysWithValues: (parts.queryItems ?? []).map { ($0.name, $0.value ?? "") })
            if scope == .recommended {
                XCTAssertEqual(parts.path, "/api/v1/recommendations")
                XCTAssertEqual(query, ["limit": "17"])
            } else {
                XCTAssertEqual(parts.path, "/api/v1/items")
                var expected = ["stream": stream, "order": "asc", "cursor": "a+b/=", "limit": "17"]
                expected.merge(filter) { _, new in new }
                XCTAssertEqual(query, expected)
            }
            XCTAssertTrue(server.hasBearer)
        }
    }

    func testFeedIconsAreOptionalAndTolerant() throws {
        for (field, expected) in [
            (#","icon_url":"https://example.invalid/icon.svg""#, URL(string: "https://example.invalid/icon.svg")),
            (#","icon_url":null"#, nil),
            ("", nil),
            (#","icon_url":"http://[""#, nil),
            (#","icon_url":"file:///tmp/icon""#, nil),
            (#","icon_url":"relative""#, nil)
        ] {
            let json = #"{"feeds":[{"id":1,"title":"feed","unread_count":0,"tags":[]"# + field + #"}],"tags":[],"unread_count":0,"settings":{"default_sort":"desc"}}"#
            let bootstrap = try snakeDecoder().decode(Bootstrap.self, from: Data(json.utf8))
            XCTAssertEqual(bootstrap.feeds.first?.icon, expected)
        }
    }

    func testServerValidation() throws {
        for input in ["example.invalid", "https://example.invalid/", "http://localhost:5199", "http://127.0.0.1:5199"] {
            XCTAssertNoThrow(try KonpeitoServer(input))
        }
        for input in ["", "http://example.invalid", "https://user:pass@example.invalid", "https://example.invalid/a", "https://example.invalid?x", "https://example.invalid#x", "ftp://localhost", "http://localhost.evil.invalid", "http://[::1]", "https://example.invalid:0"] {
            XCTAssertThrowsError(try KonpeitoServer(input), input)
        }
        XCTAssertEqual(try KonpeitoServer("EXAMPLE.invalid:443/").origin.absoluteString, "https://example.invalid")
    }
    func testRedirectNeverReachesSecondOrigin() async throws {
        let destination = try await LocalHTTPServer.start()
        defer { destination.stop() }
        let source = try await LocalHTTPServer.start(status: 302, location: destination.origin + "/stolen")
        defer { source.stop() }
        let client = KonpeitoClient(server: try KonpeitoServer(source.origin), token: "private-redirect-token")
        do { _ = try await client.bootstrap(); XCTFail("Expected redirect error") }
        catch { XCTAssertEqual(error as? KonpeitoError, .httpStatus(302)) }
        XCTAssertEqual(source.count, 1)
        XCTAssertTrue(source.hasBearer)
        XCTAssertEqual(destination.count, 0)
    }
    func testErrorsNeverExposeTokenOrResponse() async throws {
        let token = "private-error-token"
        for (status, expected) in [(401, KonpeitoError.authentication), (429, .rateLimited), (503, .httpStatus(503)), (200, .unreadableResponse)] {
            let server = try await LocalHTTPServer.start(status: status, body: token)
            defer { server.stop() }
            do { _ = try await KonpeitoClient(server: KonpeitoServer(server.origin), token: token).bootstrap(); XCTFail("Expected error") }
            catch {
                XCTAssertEqual(error as? KonpeitoError, expected)
                XCTAssertFalse(String(describing: error).contains(token))
                XCTAssertFalse(error.localizedDescription.contains(token))
            }
        }
    }
    func testMinimalDecodingAndUnsafeURLs() throws {
        let data = Data(#"{"feeds":[{"id":1,"title":"original","custom_title":"custom","site_url":null,"unread_count":2,"tags":[{"id":2,"unused":true}]}],"tags":[{"id":2,"name":"tag"}],"unread_count":2,"settings":{"default_sort":"asc"},"future":true}"#.utf8)
        XCTAssertEqual(try snakeDecoder().decode(Bootstrap.self, from: data).feeds.first?.displayName, "custom")
        for raw in ["null", #""javascript:alert(1)""#, #""relative""#, #""http://[""#] {
            let json = "{\"items\":[{\"id\":1,\"feed_id\":1,\"title\":\"t\",\"url\":\(raw),\"published_at\":1}]}"
            XCTAssertNil(try snakeDecoder().decode(ItemPage.self, from: Data(json.utf8)).items.first?.url)
        }
    }
}

private func snakeDecoder() -> JSONDecoder {
    let decoder = JSONDecoder()
    decoder.keyDecodingStrategy = .convertFromSnakeCase
    return decoder
}
