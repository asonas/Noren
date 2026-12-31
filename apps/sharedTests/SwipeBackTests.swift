import WebKit
import XCTest

@MainActor func sendPageSwipe(_ page: WKWebView, x: Int32, y: Int32 = 0) async throws {
    let point = page.convert(NSPoint(x: page.bounds.midX, y: page.bounds.midY), to: nil)
    for phase: Int64 in [1, 2, 2, 2, 2, 4] {
        let event = try XCTUnwrap(CGEvent(scrollWheelEvent2Source: nil, units: .pixel,
                                         wheelCount: 2, wheel1: phase == 2 ? y / 4 : 0,
                                         wheel2: phase == 2 ? x / 4 : 0, wheel3: 0))
        event.location = CGPoint(x: point.x, y: NSScreen.screens[0].frame.height - point.y)
        event.setIntegerValueField(.scrollWheelEventIsContinuous, value: 1)
        event.setIntegerValueField(.scrollWheelEventScrollPhase, value: phase)
        page.scrollWheel(with: try XCTUnwrap(NSEvent(cgEvent: event)))
        try await Task.sleep(for: .milliseconds(10))
    }
}

@MainActor final class SwipeBackTests: XCTestCase {
    func testGesturesOnArticleAheadAndOverlay() async throws {
        let server = try await LocalPages.start([
            "/": .init(body: "<a id='link' href='/top' target='_blank'>open</a>"), "/top": .init()
        ])
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        browser.openArticle(server.url("/"))
        let article = try XCTUnwrap(browser.pages.first)
        XCTAssertTrue(article.allowsBackForwardNavigationGestures)
        // Not through ArticlePages, which opens nothing ahead while this Mac is short of memory.
        let ahead = Browser(dataStore: .nonPersistent(), createsPage: false)
        ahead.openAhead(server.url("/top"), size: CGSize(width: 800, height: 600))
        defer { ahead.discardPages() }
        XCTAssertTrue(try XCTUnwrap(ahead.pages.first).allowsBackForwardNavigationGestures)
        let window = pageTestWindow(article, width: 800, height: 600)
        defer { window.contentView = nil; window.close() }
        try await waitForReader { browser.isPainted && !browser.isLoading }
        let top = try await openTestOverlay(article, browser: browser)
        XCTAssertTrue(top.allowsBackForwardNavigationGestures)
        guard NSEvent.isSwipeTrackingFromScrollEventsEnabled else { throw XCTSkip("Page swipes disabled in macOS settings") }
        window.contentView = top
        try await sendPageSwipe(top, x: 80)
        try await waitForReader { browser.pages.count == 1 }
        XCTAssertTrue(browser.pages.first === article)
        XCTAssertEqual(server.paths.filter { $0 == "/" }.count, 1)
        window.contentView = article
        try await sendPageSwipe(article, x: 80)
        let unchanged = try await article.evaluateJavaScript("document.readyState === 'complete'") as? Bool
        XCTAssertEqual(unchanged, true)
        XCTAssertEqual(browser.pages.count, 1)
        XCTAssertEqual(browser.url, server.url("/"))
    }

    func testOverlayWithHistoryStaysForWebKitToGoBack() async throws {
        guard NSEvent.isSwipeTrackingFromScrollEventsEnabled else { throw XCTSkip("Page swipes disabled in macOS settings") }
        let server = try await LocalPages.start([
            "/": .init(body: "<a id='link' href='/top' target='_blank'>open</a>"),
            "/top": .init(body: "<a id='link' href='/next'>next</a>"), "/next": .init()
        ])
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        browser.openArticle(server.url("/"))
        let article = try XCTUnwrap(browser.pages.first)
        let window = pageTestWindow(article, width: 800, height: 600)
        defer { window.contentView = nil; window.close() }
        try await waitForReader { browser.isPainted && !browser.isLoading }
        let top = try await openTestOverlay(article, browser: browser)
        window.contentView = top
        _ = try await top.evaluateJavaScript("document.querySelector('#link').click()")
        try await waitForReader { top.url == server.url("/next") && !top.isLoading && top.canGoBack }
        try await sendAndSettleSwipe(top, x: 80)
        XCTAssertEqual(browser.pages.count, 2)
        XCTAssertTrue(browser.pages.last === top)
    }

    private func sendAndSettleSwipe(_ page: WKWebView, x: Int32, y: Int32 = 0) async throws {
        _ = try await page.evaluateJavaScript("window.wheelCount = 0; for (const view of [window, ...Array.from(window)]) view.addEventListener('wheel', () => wheelCount++, {passive:true}); true")
        try await sendPageSwipe(page, x: x, y: y)
        try await waitForPage(page, "wheelCount > 0")
        // Flush wheel callbacks through the page before checking the retained overlay.
        _ = try await page.callAsyncJavaScript("await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))); return true",
                                               arguments: [:], in: nil, contentWorld: .page)
    }

    func testPageConsumptionAndOtherDirectionsKeepOverlay() async throws {
        guard NSEvent.isSwipeTrackingFromScrollEventsEnabled else { throw XCTSkip("Page swipes disabled in macOS settings") }
        let cases = [
            ("<body>plain</body>", "true", Int32(-80), Int32(0)),
            ("<body>plain</body>", "true", 80, 100),
            ("<body>plain</body>", "true", 40, 0),
            ("<!doctype html><style>body{width:4000px;height:100vh;margin:0}</style>", "scrollTo(500,0); true", 80, 0),
            ("<!doctype html><style>body{margin:0}#frame{width:100vw;height:100vh;overflow:auto}</style><div id='frame'><div style='width:4000px;height:600px'>wide</div></div>", "document.querySelector('#frame').scrollLeft=500; true", 80, 0),
            ("<script>addEventListener('wheel', e => e.preventDefault(), {passive:false})</script>", "true", 80, 0),
            // A frame hands every swipe to the page around it, also one that scrolled the frame.
            ("<!doctype html><style>body{margin:0}iframe{width:4000px;height:600px;border:0}</style><iframe srcdoc='frame'></iframe>", "scrollTo(500,0); true", 80, 0),
            ("<!doctype html><style>body{margin:0}iframe{width:100%;height:600px;border:0}</style><iframe srcdoc='<p style=width:4000px;height:300px>wide'></iframe>", "frames[0].scrollTo(500,0); true", 80, 0)
        ]
        for (body, prepare, x, y) in cases {
            let server = try await LocalPages.start([
                "/": .init(body: "<a id='link' href='/top' target='_blank'>open</a>"), "/top": .init(body: body)
            ])
            defer { server.stop() }
            let browser = Browser(dataStore: .nonPersistent())
            browser.openArticle(server.url("/"))
            let article = try XCTUnwrap(browser.pages.first)
            let window = pageTestWindow(article, width: 800, height: 600)
            defer { window.contentView = nil; window.close() }
            try await waitForReader { browser.isPainted && !browser.isLoading }
            let top = try await openTestOverlay(article, browser: browser)
            window.contentView = top
            _ = try await top.evaluateJavaScript(prepare)
            try await sendAndSettleSwipe(top, x: x, y: y)
            XCTAssertEqual(browser.pages.count, 2)
            XCTAssertTrue(browser.pages.last === top)
        }
    }
}
