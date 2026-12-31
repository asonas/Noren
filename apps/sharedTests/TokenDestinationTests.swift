import XCTest

@MainActor final class TokenDestinationTests: XCTestCase {
    override func setUp() {
        super.setUp()
        UserDefaults.standard.removeObject(forKey: "konpeitoURL")
    }
    override func tearDown() {
        UserDefaults.standard.removeObject(forKey: "konpeitoURL")
        super.tearDown()
    }
    private func pages(reject: Bool = false) async throws -> LocalPages {
        try await LocalPages.start([
            "/api/v1/bootstrap": .init(status: reject ? 401 : 200,
                body: #"{"feeds":[],"tags":[],"unread_count":0,"settings":{"default_sort":"desc"}}"#,
                contentType: "application/json"),
            "/api/v1/items?stream=unread&order=desc&limit=50": .init(body: #"{"items":[]}"#, contentType: "application/json")
        ])
    }
    private func fail(_ connection: Connection, at server: LocalPages) async {
        connection.urlText = server.url("").absoluteString
        connection.tokenText = "disposable-a"
        await connection.connect()
        XCTAssertEqual(connection.message, "アクセストークンが正しくありません")
        XCTAssertEqual(server.authorizations.last, "Bearer disposable-a")
    }
    func testConnectDiscardsTokenForChangedPortHostAndScheme() async throws {
        let first = try await pages(reject: true)
        let second = try await pages()
        defer { first.stop(); second.stop() }
        for destination in [second.url("").absoluteString,
                            first.url("").absoluteString.replacingOccurrences(of: "127.0.0.1", with: "localhost"),
                            first.url("").absoluteString.replacingOccurrences(of: "http:", with: "https:")] {
            let connection = Connection()
            await fail(connection, at: first)
            let count = first.authorizations.count
            connection.urlText = destination
            await connection.connect()
            XCTAssertEqual(connection.tokenText, "")
            XCTAssertEqual(connection.message, "アクセストークンを入力してください")
            XCTAssertEqual(first.authorizations.count, count)
            XCTAssertTrue(second.paths.isEmpty)
        }
    }
    func testEquivalentDestinationRetainsToken() async throws {
        let server = try await pages(reject: true)
        defer { server.stop() }
        let connection = Connection()
        await fail(connection, at: server)
        let origin = server.url("").absoluteString
        for tail in ["/", "/path", "?query=yes", "/path?query=yes#part"] {
            connection.urlText = origin + tail
            connection.checkDestination()
            XCTAssertEqual(connection.tokenText, "disposable-a")
            await connection.connect()
            XCTAssertEqual(connection.tokenText, "disposable-a")
        }
        let count = server.authorizations.count
        connection.urlText = origin
        await connection.connect()
        XCTAssertEqual(server.authorizations.count, count + 1)
        XCTAssertTrue(server.authorizations.allSatisfy { $0 == "Bearer disposable-a" })
    }
    func testReenteredTokenReachesNewDestination() async throws {
        let first = try await pages(reject: true)
        let second = try await pages()
        defer { first.stop(); second.stop() }
        let connection = Connection()
        await fail(connection, at: first)
        connection.urlText = second.url("").absoluteString
        connection.checkDestination()
        XCTAssertEqual(connection.tokenText, "")
        connection.tokenText = "disposable-b"
        await connection.connect()
        XCTAssertNotNil(connection.model)
        XCTAssertNil(connection.message)
        XCTAssertFalse(second.authorizations.isEmpty)
        XCTAssertTrue(second.authorizations.allSatisfy { $0 == "Bearer disposable-b" })
    }
    func testChangedDestinationUsesSavedToken() async throws {
        let first = try await pages(reject: true)
        let second = try await pages()
        defer { first.stop(); second.stop() }
        let connection = Connection()
        connection.urlText = second.url("").absoluteString
        connection.tokenText = "disposable-saved"
        await connection.connect()
        XCTAssertNotNil(connection.model)
        let count = second.authorizations.count
        await fail(connection, at: first)
        connection.urlText = second.url("").absoluteString
        await connection.connect()
        XCTAssertEqual(connection.tokenText, "")
        XCTAssertNil(connection.message)
        XCTAssertGreaterThan(second.authorizations.count, count)
        XCTAssertTrue(second.authorizations.allSatisfy { $0 == "Bearer disposable-saved" })
    }
    func testIncompleteDestinationRetainsAttempt() async throws {
        let first = try await pages(reject: true)
        let second = try await pages()
        defer { first.stop(); second.stop() }
        let connection = Connection()
        await fail(connection, at: first)
        for input in ["", "http://", "http://[", "http://127.0.0.1:99999"] {
            connection.urlText = input
            connection.checkDestination()
            XCTAssertEqual(connection.tokenText, "disposable-a")
        }
        connection.urlText = second.url("").absoluteString
        connection.checkDestination()
        XCTAssertEqual(connection.tokenText, "")
    }
    func testSuccessAndFailedSavedAttemptDoNotDiscardNewInput() async throws {
        let server = try await pages()
        defer { server.stop() }
        let connection = Connection()
        connection.urlText = server.url("").absoluteString
        connection.tokenText = "disposable-saved"
        await connection.connect()
        XCTAssertNil(connection.message)
        connection.tokenText = "disposable-new"
        connection.urlText = server.url("").absoluteString.replacingOccurrences(of: "http:", with: "https:")
        connection.checkDestination()
        XCTAssertEqual(connection.tokenText, "disposable-new")
        connection.urlText = server.url("").absoluteString
        connection.tokenText = ""
        // The saved token remains after the listener has stopped accepting connections.
        server.stop()
        await connection.connect()
        XCTAssertNotNil(connection.message)
        connection.tokenText = "disposable-new"
        connection.urlText = "http://localhost:9998"
        connection.checkDestination()
        XCTAssertEqual(connection.tokenText, "disposable-new")
    }
}
