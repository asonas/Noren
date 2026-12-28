import XCTest
import KonpeitoAPI

final class KonpeitoTokenStoreTests: XCTestCase {
    func testSaveOverwriteIsolationAndDelete() throws {
        let host = "sansaku-test-\(UUID().uuidString).invalid"
        let server = try KonpeitoServer(host)
        let others = try [KonpeitoServer("other-" + host), KonpeitoServer("https://" + host + ":8443")]
        let store = KonpeitoTokenStore()
        defer {
            do { try store.delete(for: server) } catch { XCTFail("Keychain cleanup failed: \(error)") }
        }
        XCTAssertFalse(try store.hasToken(for: server))
        XCTAssertNil(try store.load(for: server))
        try store.save("first", for: server)
        XCTAssertTrue(try store.hasToken(for: server))
        XCTAssertEqual(try store.load(for: server), "first")
        try store.save("second", for: server)
        XCTAssertTrue(try store.hasToken(for: server))
        XCTAssertEqual(try store.load(for: server), "second")
        for other in others { XCTAssertNil(try store.load(for: other)) }
        try store.delete(for: server)
        XCTAssertFalse(try store.hasToken(for: server))
        XCTAssertNil(try store.load(for: server))
    }
}
