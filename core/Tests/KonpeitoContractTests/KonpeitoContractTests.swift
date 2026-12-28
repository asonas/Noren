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
                let page = try await client.unreadItems(scope: .all, order: order, cursor: cursor, limit: 50)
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
        for (scope, ids) in [(ItemScope.feed(2), Set(56...62)), (.tag(1), Set(1...62)), (.tag(2), Set(1...55)), (.feed(4), Set<Int>())] {
            var cursor: String?
            var found: [Int] = []
            repeat {
                let page = try await client.unreadItems(scope: scope, order: .desc, cursor: cursor, limit: 50)
                found += page.items.map(\.id)
                cursor = page.nextCursor
                if found.count > 70 { XCTFail("Unexpected pagination"); return }
            } while cursor != nil
            XCTAssertEqual(Set(found), ids)
            XCTAssertEqual(found.count, ids.count)
        }
        do { _ = try await KonpeitoClient(server: server, token: "wrong-token").bootstrap(); XCTFail("Expected authentication failure") }
        catch { XCTAssertEqual(error as? KonpeitoError, .authentication) }
        let final = try await client.bootstrap()
        XCTAssertEqual(final.unreadCount, initial.unreadCount)
        XCTAssertEqual(final.feeds.map(\.unreadCount), initial.feeds.map(\.unreadCount))
    }
}
