import SwiftUI
import WebKit
import XCTest
import KonpeitoAPI
import ReaderCore

private actor PaneReader: KonpeitoReading {
    let page: ItemPage
    let snapshot: Bootstrap
    private var isOffline = false
    private(set) var writes: [String] = []
    init(_ urls: [URL]) throws {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        let items = urls.enumerated().map { index, url in
            "{\"id\":\(index + 1),\"feed_id\":1,\"title\":\"article\",\"url\":\"\(url.absoluteString)\",\"published_at\":1}"
        }
        page = try decoder.decode(ItemPage.self, from: Data("{\"items\":[\(items.joined(separator: ","))]}".utf8))
        snapshot = try decoder.decode(Bootstrap.self, from: Data("{\"feeds\":[],\"tags\":[],\"unread_count\":2,\"settings\":{\"default_sort\":\"asc\",\"auto_mark_read\":true}}".utf8))
    }
    func bootstrap() async throws -> Bootstrap { snapshot }
    func items(scope: ItemScope, order: KonpeitoAPI.SortOrder, cursor: String?, limit: Int) async throws -> ItemPage { page }
    func setOffline(_ offline: Bool) { isOffline = offline }
    func setRead(_ id: Int, to read: Bool) async throws {
        if isOffline { throw KonpeitoError.connection }
        writes.append("\(id):\(read)")
    }
}

@MainActor final class ReaderPaneTests: XCTestCase {
    private func descendant<T: NSView>(_ view: NSView, type: T.Type) -> T? {
        if let found = view as? T { return found }
        return view.subviews.lazy.compactMap { self.descendant($0, type: type) }.first
    }

    private func withPane(_ model: ReaderModel, loadsAhead: Bool = false, takesClicks: Bool = false,
                          perform: @MainActor (QuietWindow, NSView, ReaderKeys.KeyView, NSPasteboard) async throws -> Void) async throws {
        let suite = "Noren.PaneTests.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defaults.set(false, forKey: "blocksAds")
        defaults.set(loadsAhead, forKey: "loadsNextArticleAhead")
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = WKWebsiteDataStore.nonPersistent()
        let blocker = AdBlocker(defaults: defaults, folder: FileManager.default.temporaryDirectory.appendingPathComponent(suite), dataStore: store)
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let host = NSHostingView(rootView: ReaderView(model: model, blocker: blocker, dataStore: store,
                                                    handoff: PageHandoff(pasteboard: board)).defaultAppStorage(defaults))
        let window = pageTestWindow(host, width: 1200, height: 700, takesClicks: takesClicks)
        defer { window.contentView = nil; window.close() }
        try await waitForReader { self.descendant(host, type: ReaderKeys.KeyView.self)?.browser?.isPainted == true }
        try await perform(window, host, try XCTUnwrap(descendant(host, type: ReaderKeys.KeyView.self)), board)
    }

    private func waitForWrites(_ expected: [String], of client: PaneReader) async throws {
        let deadline = Date().addingTimeInterval(10)
        while await client.writes != expected, Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
        let writes = await client.writes
        XCTAssertEqual(writes, expected)
    }

    private func openAndSwipeBack(_ page: WKWebView, browser: Browser) async throws {
        let top = try await openTestOverlay(page, browser: browser)
        try await sendPageSwipe(top, x: 80)
        try await waitForReader { browser.pages.count == 1 }
        XCTAssertTrue(browser.pages.first === page)
    }

    func testScrollAndCopyKeepReadingKeys() async throws {
        let body = "<!doctype html><style>body{height:5000px;margin:0}</style><a target='_blank' id='link' href='/follow?long=\(String(repeating: "xyz", count: 200))'>follow</a>"
        let first = "/1?long=" + String(repeating: "abc", count: 200)
        let followed = "/follow?long=" + String(repeating: "xyz", count: 200)
        let server = try await LocalPages.start([first: .init(body: body), "/2": .init(body: body), followed: .init(body: body)])
        defer { server.stop() }
        let client = try PaneReader([server.url(first), server.url("/2")])
        let model = ReaderModel(client: client)
        await model.reload()
        await model.selectArticle(1)
        try await withPane(model, takesClicks: true) { window, host, key, board in
            let page = try XCTUnwrap(key.browser?.pages.first)
            try await waitForWrites(["1:true"], of: client)
            let list = try XCTUnwrap(descendant(host, type: NSTableView.self))
            for responder in [list as NSResponder, page as NSResponder] {
                XCTAssertTrue(window.makeFirstResponder(responder))
                XCTAssertTrue(key.handle(readerKey("\u{0E}", modifiers: .control, window: window)))
                try await waitForPage(page, "scrollY > 100")
                XCTAssertEqual(model.selectedID, 1)
                let writes = await client.writes
                XCTAssertEqual(writes, ["1:true"])
                XCTAssertTrue(key.handle(readerKey("\u{10}", modifiers: .control, window: window)))
                try await waitForPage(page, "scrollY === 0")
            }
            clickPageCopy(window, inset: 29)
            try await waitForReader { board.string(forType: .string) == server.url(first).absoluteString }
            XCTAssertFalse(window.firstResponder is NSText)
            let browser = try XCTUnwrap(key.browser)
            _ = try await openTestOverlay(page, browser: browser)
            // The button moves while the bar shows the progress of loading, so click until it is hit.
            try await waitForReader {
                clickPageCopy(window, inset: 29)
                return board.string(forType: .string) == server.url(followed).absoluteString
            }
            browser.goBack()
            try await waitForReader { browser.pages.count == 1 }
            if NSEvent.isSwipeTrackingFromScrollEventsEnabled {
                try await openAndSwipeBack(page, browser: browser)
                XCTAssertEqual(model.selectedID, 1)
                try await sendPageSwipe(page, x: 80)
                XCTAssertTrue(key.handle(readerKey("m", window: window)))
                try await waitForReader { model.selectedArticle?.isRead == false }
                try await openAndSwipeBack(page, browser: browser)
                XCTAssertEqual(model.selectedID, 1)
                XCTAssertFalse(model.selectedArticle?.isRead ?? true)
                let writes = await client.writes
                XCTAssertEqual(writes, ["1:true", "1:false"])
            }
            XCTAssertTrue(key.handle(readerKey("j", window: window)))
            try await waitForReader { model.selectedID == 2 }
        }
    }

    func testLeavingForPictureNeitherRepeatsNorStopsReadMark() async throws {
        guard NSEvent.isSwipeTrackingFromScrollEventsEnabled else { throw XCTSkip("Page swipes disabled in macOS settings") }
        let body = "<!doctype html><style>body{height:5000px;margin:0}</style><a target='_blank' id='link' href='/picture'>over</a> <a id='place' href='/picture'>in place</a>"
        // Long enough to push the copy button to the end of the bar.
        let first = "/1?long=" + String(repeating: "abc", count: 200)
        let server = try await LocalPages.start([first: .init(body: body), "/2": .init(body: body), "/picture": .init()])
        defer { server.stop() }
        let client = try PaneReader([server.url(first), server.url("/2")])
        let model = ReaderModel(client: client, retryDelay: .milliseconds(100))
        await model.reload()
        await model.selectArticle(1)
        await client.setOffline(true)
        try await withPane(model, loadsAhead: true, takesClicks: true) { window, _, key, board in
            let browser = try XCTUnwrap(key.browser)
            let page = try XCTUnwrap(browser.pages.first)
            @MainActor func openInPlaceAndGoBack() async throws {
                _ = try await page.evaluateJavaScript("document.querySelector('#place').click()")
                try await waitForReader { page.url == server.url("/picture") && !page.isLoading }
                try await waitForPage(page, "performance.getEntriesByName('first-contentful-paint').length > 0")
                browser.goBack()
                try await waitForReader { page.url == server.url(first) && !page.isLoading }
                try await waitForPage(page, "document.querySelector('#place') !== null")
            }
            try await waitForReader { model.writeError != nil }
            try await openAndSwipeBack(page, browser: browser)
            await client.setOffline(false)
            try await waitForWrites(["1:true"], of: client)
            XCTAssertEqual(model.selectedArticle?.isRead, true)
            try await openInPlaceAndGoBack()
            XCTAssertTrue(key.handle(readerKey("m", window: window)))
            try await waitForWrites(["1:true", "1:false"], of: client)

            XCTAssertTrue(key.handle(readerKey("\u{0E}", modifiers: .control, window: window)))
            try await waitForPage(page, "scrollY > 100")
            try await waitForReader {
                clickPageCopy(window, inset: 29)
                return board.string(forType: .string) == server.url(first).absoluteString
            }
            try await openAndSwipeBack(page, browser: browser)
            try await openInPlaceAndGoBack()
            try await Task.sleep(for: .milliseconds(300))
            XCTAssertEqual(model.selectedID, 1)
            XCTAssertEqual(model.selectedArticle?.isRead, false)
            try await waitForWrites(["1:true", "1:false"], of: client)

            XCTAssertTrue(key.handle(readerKey("j", window: window)))
            try await waitForWrites(["1:true", "1:false", "2:true"], of: client)
            XCTAssertEqual(model.selectedID, 2)
        }
    }

    func testArticleBehindAnotherPageIsReadOnceItShows() async throws {
        guard NSEvent.isSwipeTrackingFromScrollEventsEnabled else { throw XCTSkip("Page swipes disabled in macOS settings") }
        let server = try await LocalPages.start([
            // The stylesheet keeps the article from painting before the other page covers it.
            "/1": .init(body: "<!doctype html><script>open('/picture')</script><link rel='stylesheet' href='/style'><body>article</body>"),
            "/style": .init(body: "body { color: red; }", contentType: "text/css", delay: 1.5),
            "/2": .init(), "/picture": .init()
        ])
        defer { server.stop() }
        let client = try PaneReader([server.url("/1"), server.url("/2")])
        let model = ReaderModel(client: client)
        await model.reload()
        await model.selectArticle(1)
        try await withPane(model) { _, _, key, _ in
            let browser = try XCTUnwrap(key.browser)
            let page = try XCTUnwrap(browser.pages.first)
            try await waitForReader { browser.pages.count == 2 && browser.pages[1].url != nil && !browser.pages[1].isLoading }
            let top = try XCTUnwrap(browser.pages.last)
            try await waitForReader { server.paths.contains("/style") && !page.isLoading }
            try await Task.sleep(for: .milliseconds(300))
            try await waitForWrites([], of: client)
            XCTAssertEqual(model.selectedArticle?.isRead, false)
            try await sendPageSwipe(top, x: 80)
            try await waitForReader { browser.pages.count == 1 }
            try await waitForWrites(["1:true"], of: client)
            try await Task.sleep(for: .milliseconds(300))
            try await waitForWrites(["1:true"], of: client)
            XCTAssertEqual(model.selectedID, 1)
        }
    }
}
