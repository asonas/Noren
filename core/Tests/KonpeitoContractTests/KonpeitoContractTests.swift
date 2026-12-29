import XCTest
import KonpeitoAPI

@MainActor final class KonpeitoContractTests: XCTestCase {
    func testLocalSeedContract() async throws {
        let env = ProcessInfo.processInfo.environment
        guard let url = env["KONPEITO_URL"], let token = env["KONPEITO_TOKEN"] else { throw XCTSkip("Local konpeito environment is not set") }
        let server = try KonpeitoServer(url)
        guard ["localhost", "127.0.0.1"].contains(server.origin.host) else { XCTFail("Contract tests require a local server"); return }
        let client = KonpeitoClient(server: server, token: token)
        let initial = try await client.bootstrap()
        XCTAssertEqual(initial.settings.unreadOnlyFeeds, true)
        XCTAssertEqual(initial.unreadCount, 65)
        XCTAssertEqual(initial.tags.map(\.id), [2, 1])
        XCTAssertEqual(initial.tags.map(\.name), ["風景", "暮らし"])
        XCTAssertEqual(Dictionary(uniqueKeysWithValues: initial.feeds.map { ($0.id, $0.unreadCount) }), [1:55, 2:7, 3:3, 4:0])
        XCTAssertEqual(initial.feeds.first { $0.id == 1 }?.displayName, "雨の日の手帖")
        XCTAssertEqual(initial.feeds.first { $0.id == 3 }?.tags.count, 0)
        for order in [SortOrder.asc, .desc] {
            var cursor: String?
            var articles: [Article] = []
            var cursors = Set<String>()
            repeat {
                let page = try await client.items(scope: .unread, order: order, cursor: cursor, limit: 50)
                articles += page.items
                cursor = page.nextCursor
                if let cursor { XCTAssertTrue(cursors.insert(cursor).inserted); if cursors.count > 5 { XCTFail("Cursor cycle"); return } }
            } while cursor != nil
            XCTAssertEqual(articles.count, 65)
            XCTAssertEqual(Set(articles.map(\.id)), Set(1...65))
            XCTAssertNil(articles.first { $0.id == 65 }?.url)
            let expected = articles.sorted { a, b in
                let ascending = a.publishedAt == b.publishedAt ? a.id < b.id : a.publishedAt < b.publishedAt
                return order == .asc ? ascending : !ascending
            }
            XCTAssertEqual(articles.map(\.id), expected.map(\.id))
        }
        for (scope, ids) in [(ItemScope.all, Set(1...69)), (.bookmarked, Set([3, 60, 66])), (.feed(2), Set(56...62)), (.tag(1), Set(1...62)), (.tag(2), Set(1...55)), (.feed(4), Set<Int>())] {
            var cursor: String?
            var found: [Int] = []
            repeat {
                let page = try await client.items(scope: scope, order: .desc, cursor: cursor, limit: 50)
                found += page.items.map(\.id)
                cursor = page.nextCursor
                if found.count > 70 { XCTFail("Unexpected pagination"); return }
            } while cursor != nil
            XCTAssertEqual(Set(found), ids)
            XCTAssertEqual(found.count, ids.count)
        }
        let recommended = try await client.items(scope: .recommended, limit: 50)
        XCTAssertEqual(recommended.items.map(\.id), [10, 57, 64])
        XCTAssertNil(recommended.nextCursor)
        for feed in initial.feeds {
            if let mime = [1: "image/svg+xml", 2: "image/png"][feed.id] {
                let icon = try XCTUnwrap(feed.icon)
                guard icon.scheme == server.origin.scheme, icon.host == server.origin.host,
                      icon.port == server.origin.port else {
                    XCTFail("Icon must stay on the local server")
                    return
                }
                let request = URLRequest(url: icon)
                XCTAssertNil(request.value(forHTTPHeaderField: "Authorization"))
                let (data, response) = try await URLSession.shared.data(for: request)
                XCTAssertEqual((response as? HTTPURLResponse)?.statusCode, 200)
                XCTAssertEqual(response.mimeType, mime)
                XCTAssertFalse(data.isEmpty)
            } else {
                XCTAssertNil(feed.icon)
            }
        }
        do { _ = try await KonpeitoClient(server: server, token: "wrong-token").bootstrap(); XCTFail("Expected authentication failure") }
        catch { XCTAssertEqual(error as? KonpeitoError, .authentication) }
        for _ in 0..<2 {
            try await client.setRead(1, to: true)
            let read = try await client.bootstrap()
            XCTAssertEqual(read.unreadCount, initial.unreadCount - 1)
            XCTAssertEqual(read.feeds.first { $0.id == 1 }?.unreadCount, 54)
            let unread = try await client.items(scope: .feed(1), limit: 100)
            XCTAssertFalse(unread.items.contains { $0.id == 1 })
        }
        do {
            try await KonpeitoClient(server: server, token: "wrong-token").setRead(1, to: false)
            XCTFail("Expected authentication failure")
        } catch { XCTAssertEqual(error as? KonpeitoError, .authentication) }
        let unchanged = try await client.bootstrap()
        XCTAssertEqual(unchanged.unreadCount, initial.unreadCount - 1)
        XCTAssertEqual(unchanged.feeds.first { $0.id == 1 }?.unreadCount, 54)
        try await client.setRead(1, to: false)
        let final = try await client.bootstrap()
        XCTAssertEqual(final.unreadCount, initial.unreadCount)
        XCTAssertEqual(final.feeds.map(\.unreadCount), initial.feeds.map(\.unreadCount))
    }
}
