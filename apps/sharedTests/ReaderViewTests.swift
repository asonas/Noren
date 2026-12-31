import SwiftUI
import WebKit
import XCTest
import KonpeitoAPI
import ReaderCore

private func snakeDecoder() -> JSONDecoder {
    let decoder = JSONDecoder()
    decoder.keyDecodingStrategy = .convertFromSnakeCase
    return decoder
}

private actor HandoffReader: KonpeitoReading {
    let page: ItemPage
    let snapshot: Bootstrap
    private(set) var writes: [Int] = []
    private(set) var fetches = 0
    init(urls: [URL], autoRead: Bool) throws {
        let items = urls.enumerated().map { index, url in
            "{\"id\":\(index + 1),\"feed_id\":1,\"title\":\"article\",\"url\":\"\(url.absoluteString)\",\"published_at\":1}"
        } + ["{\"id\":\(urls.count + 1),\"feed_id\":1,\"title\":\"no URL\",\"published_at\":1}"]
        page = try snakeDecoder().decode(ItemPage.self, from: Data("{\"items\":[\(items.joined(separator: ","))]}".utf8))
        snapshot = try snakeDecoder().decode(Bootstrap.self, from: Data("{\"feeds\":[],\"tags\":[],\"unread_count\":\(items.count),\"settings\":{\"default_sort\":\"asc\",\"auto_mark_read\":\(autoRead)}}".utf8))
    }
    func bootstrap() async throws -> Bootstrap { snapshot }
    func items(scope: ItemScope, order: KonpeitoAPI.SortOrder, cursor: String?, limit: Int) async throws -> ItemPage {
        fetches += 1
        return page
    }
    func setRead(_ id: Int, to read: Bool) async throws { writes.append(id) }
}

@MainActor final class ReaderViewTests: XCTestCase {
    private func keyView(_ view: NSView) -> ReaderKeys.KeyView? {
        if let key = view as? ReaderKeys.KeyView { return key }
        return view.subviews.lazy.compactMap { self.keyView($0) }.first
    }

    func testHandoffPreservesSelectionRequestsAndReadingActions() async throws {
        try await exercise(autoRead: false, opens: true)
    }
    func testAutoReadWithHandoff() async throws { try await exercise(autoRead: true, opens: true) }
    func testAutoReadWithoutHandoff() async throws { try await exercise(autoRead: true, opens: false) }

    func testQuicklyDisplayedArticlesStayReadAndSkippedArticleStaysUnread() async throws {
        var responses: [String: LocalPages.Page] = [:]
        for id in 1...4 {
            responses["/\(id)"] = .init(body: "<html><body>article<script>addEventListener('load', () => fetch('/ahead-ready/\(id)'))</script></body></html>",
                                      delay: id == 4 ? 1 : 0)
            responses["/ahead-ready/\(id)"] = .init()
        }
        let server = try await LocalPages.start(responses)
        defer { server.stop() }
        let urls = (1...4).map { server.url("/\($0)") }
        let client = try HandoffReader(urls: urls, autoRead: true)
        let model = ReaderModel(client: client)
        await model.reload()
        await model.selectArticle(1)
        try await withReader(model: model) { window, host, _ in
            try await waitForReader { self.keyView(host)?.browser?.isPainted == true }
            let key = try XCTUnwrap(keyView(host))
            try await waitForReader {
                server.paths.contains("/ahead-ready/2") && server.paths.contains("/ahead-ready/3")
            }
            window.makeFirstResponder(nil)
            for id in 2...3 {
                XCTAssertTrue(key.handle(readerKey("j", window: window)))
                try await waitForReader { key.browser?.url == urls[id - 1] && key.browser?.isPainted == true }
            }
            XCTAssertTrue(key.handle(readerKey("j", window: window)))
            try await waitForReader { model.selectedID == 4 }
            XCTAssertTrue(key.handle(readerKey("k", window: window)))
            try await Task.sleep(for: .milliseconds(1500))
            let writes = await client.writes
            XCTAssertEqual(writes.sorted(), [1, 2, 3])
            XCTAssertFalse(try XCTUnwrap(model.items.first { $0.id == 4 }).isRead)
        }
    }

    private func withReader(model: ReaderModel, open: @escaping (URL) -> Void = { _ in },
                            perform: (ReaderKeyWindow, NSView, URL) async throws -> Void) async throws {
        let suite = "Noren.HandoffTests.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defaults.set(false, forKey: "blocksAds")
        defaults.set(true, forKey: "loadsNextArticleAhead")
        defer { defaults.removePersistentDomain(forName: suite) }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(suite)
        let dataStore = WKWebsiteDataStore.nonPersistent()
        let blocker = AdBlocker(defaults: defaults, folder: folder, dataStore: dataStore)
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let handoff = PageHandoff(open: { url, _ in open(url) }, pasteboard: board)
        let window = ReaderKeyWindow(contentRect: NSRect(x: 0, y: 0, width: 1000, height: 700),
                                     styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let host = NSHostingView(rootView: ReaderView(model: model, blocker: blocker, dataStore: dataStore, handoff: handoff)
            .defaultAppStorage(defaults))
        window.contentView = host
        window.orderFrontRegardless()
        defer { window.contentView = nil; window.close() }
        try await perform(window, host, folder)
    }

    private func exercise(autoRead: Bool, opens: Bool) async throws {
        let server = try await LocalPages.start([
            "/1": .init(),
            "/2": .init(body: "<html><body>article<script>addEventListener('load', () => fetch('/ahead-ready'))</script></body></html>"),
            "/ahead-ready": .init()
        ])
        defer { server.stop() }
        let urls = [server.url("/1"), server.url("/2")]
        let client = try HandoffReader(urls: urls, autoRead: autoRead)
        let model = ReaderModel(client: client)
        await model.reload()
        await model.selectArticle(1)
        var opened: [URL] = []
        try await withReader(model: model, open: { opened.append($0) }) { window, host, folder in
            try await waitForReader { self.keyView(host)?.browser?.isPainted == true }
            let earlyWrites = await client.writes
            if !autoRead { XCTAssertTrue(earlyWrites.isEmpty) }
            let key = try XCTUnwrap(keyView(host))
            try await waitForReader { server.paths.contains("/ahead-ready") }
            try await waitForReader { key.browser?.isLoading == false }
            let requests = server.paths
            window.makeFirstResponder(nil)
            if opens {
                XCTAssertTrue(key.handle(readerKey(window: window)))
                try await waitForReader { opened.count == 1 }
                XCTAssertEqual(opened, [urls[0]])
            }
            XCTAssertEqual(model.selectedID, 1)
            if autoRead {
                let deadline = Date().addingTimeInterval(10)
                while await client.writes.isEmpty, Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
                let writes = await client.writes
                XCTAssertEqual(writes, [1])
            }
            try await Task.sleep(for: .milliseconds(150))
            let writes = await client.writes
            XCTAssertEqual(writes, autoRead ? [1] : [])
            XCTAssertEqual(server.paths, requests)
            XCTAssertFalse(FileManager.default.fileExists(atPath: folder.path))
            guard !autoRead else { return }
            XCTAssertTrue(key.handle(readerKey("j", window: window)))
            try await waitForReader { model.selectedID == 2 && key.browser?.url == urls[1] && key.browser?.isPainted == true }
            window.makeFirstResponder(nil)
            XCTAssertTrue(key.handle(readerKey(window: window)))
            try await waitForReader { opened.count == 2 }
            XCTAssertEqual(opened, urls)
            XCTAssertTrue(key.handle(readerKey("k", window: window)))
            try await waitForReader { model.selectedID == 1 }
            window.makeFirstResponder(nil)
            XCTAssertTrue(key.handle(readerKey("m", window: window)))
            try await waitForReader { model.selectedArticle?.isRead == true }
            let fetches = await client.fetches
            XCTAssertTrue(key.handle(readerKey("r", window: window)))
            let deadline = Date().addingTimeInterval(10)
            while await client.fetches == fetches, Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
            let reloaded = await client.fetches
            XCTAssertGreaterThan(reloaded, fetches)
            await model.selectArticle(3)
            try await waitForReader { key.browser?.pages.isEmpty == true }
            window.makeFirstResponder(nil)
            XCTAssertTrue(key.handle(readerKey(window: window)))
            try await Task.sleep(for: .milliseconds(100))
            XCTAssertEqual(opened, urls)
            XCTAssertEqual(model.selectedID, 3)
        }
    }
}
