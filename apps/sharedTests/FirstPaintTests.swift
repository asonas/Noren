import WebKit
import XCTest

@MainActor final class VisibleWindow: NSWindow {
    override var occlusionState: NSWindow.OcclusionState { .visible }
}

@MainActor final class FirstPaintTests: XCTestCase {
    func testFallbackDoesNotDisplayUntilStylesheetArrives() async throws {
        let server = try await LocalPages.start([
            "/article": .init(body: "<html><head><link rel='stylesheet' href='/style'></head><body>article</body></html>"),
            "/style": .init(body: "body { color: red; }", contentType: "text/css", delay: 1.6)
        ])
        defer { server.stop() }
        var displayed: [Int] = []
        let pages = ArticlePages(dataStore: .nonPersistent(), openDelay: .zero, onDisplay: { displayed.append($0) })
        let window = window()
        defer { window.close() }
        await pages.show(.init(id: 1, url: server.url("/article")), next: [])
        window.contentView = pages.browser.pages.first
        try await wait { pages.browser.isPainted }
        XCTAssertTrue(pages.browser.isLoading)
        XCTAssertTrue(displayed.isEmpty)
        try await wait { !displayed.isEmpty }
        XCTAssertEqual(Set(displayed), [1])
        try await wait { !pages.browser.isLoading }
    }

    func testDisplayPrecedesMainThreadBlockCompletion() async throws {
        let server = try await LocalPages.start([
            "/article": .init(body: """
                <html><body>article<script>
                new PerformanceObserver(() => {
                  const end = performance.now() + 2500;
                  while (performance.now() < end) {}
                  // Still blocks, so the server hears of the end before the page can report its paint.
                  const done = new XMLHttpRequest();
                  done.open('GET', '/done', false);
                  done.send();
                }).observe({ type: 'paint', buffered: true });
                </script></body></html>
                """),
            "/done": .init()
        ])
        defer { server.stop() }
        var displayed = false
        let browser = Browser(dataStore: .nonPersistent())
        browser.onDisplay = {
            guard !displayed else { return }
            XCTAssertFalse(server.paths.contains("/done"))
            displayed = true
        }
        let window = window()
        defer { window.close() }
        browser.openArticle(server.url("/article"))
        window.contentView = browser.pages.first
        try await wait { displayed }
        browser.onDisplay = nil
        try await wait { server.paths.contains("/done") }
    }

    func testOutageBodyPaintsWithoutDisplay() async throws {
        let server = try await LocalPages.start(["/outage": .init(status: 503)])
        defer { server.stop() }
        var displayed = false
        let browser = Browser(dataStore: .nonPersistent())
        browser.onDisplay = { displayed = true }
        let window = window()
        defer { window.close() }
        browser.openArticle(server.url("/outage"))
        window.contentView = browser.pages.first
        try await wait { browser.isPainted && !browser.isLoading }
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertFalse(displayed)
    }

    func testBackdropSurvivesUnpaintedArticleAndClearsWithoutSelection() async throws {
        let server = try await LocalPages.start([
            "/dark": .init(body: "<html><body style='background:#101820'>article</body></html>"),
            "/slow": .init(delay: 2)
        ])
        defer { server.stop() }
        let pages = ArticlePages(dataStore: .nonPersistent(), openDelay: .zero)
        let window = window()
        defer { window.close() }
        await pages.show(.init(id: 1, url: server.url("/dark")), next: [])
        window.contentView = pages.browser.pages.first
        try await wait { pages.browser.isPainted }
        func assertDark() throws {
            let color = try XCTUnwrap(pages.backdrop?.usingColorSpace(.sRGB))
            XCTAssertEqual(color.redComponent, 16.0 / 255, accuracy: 0.005)
            XCTAssertEqual(color.greenComponent, 24.0 / 255, accuracy: 0.005)
            XCTAssertEqual(color.blueComponent, 32.0 / 255, accuracy: 0.005)
        }
        try assertDark()
        await pages.show(.init(id: 2, url: server.url("/slow")), next: [])
        XCTAssertFalse(pages.browser.isPainted)
        try assertDark()
        await pages.show(nil, next: [])
        XCTAssertNil(pages.backdrop)
    }

    private func wait(_ condition: () -> Bool) async throws {
        let deadline = Date().addingTimeInterval(10)
        while !condition(), Date() < deadline { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertTrue(condition())
    }

    private func window() -> VisibleWindow {
        let window = VisibleWindow(contentRect: NSRect(x: 0, y: 0, width: 400, height: 300),
                                   styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.orderFrontRegardless()
        return window
    }

    func testWaitsForCSSAndPaintsEmptyBody() async throws {
        let server = try await LocalPages.start([
            "/slow": .init(body: "<html><head><link rel='stylesheet' href='/style'></head><body>article</body></html>"),
            "/style": .init(body: "body { color: red; }", contentType: "text/css", delay: 0.5),
            "/empty": .init(body: "<html><body></body></html>")
        ])
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        let window = window()
        defer { window.close() }
        browser.openArticle(server.url("/slow"))
        XCTAssertTrue(browser.isLoading)
        window.contentView = browser.pages.first
        try await wait { browser.isShowingArticle }
        XCTAssertFalse(browser.isPainted)
        try await Task.sleep(for: .milliseconds(150))
        XCTAssertFalse(browser.isPainted)
        try await wait { browser.isPainted }
        XCTAssertFalse(browser.isLoading)
        browser.openArticle(server.url("/empty"))
        XCTAssertFalse(browser.isPainted)
        window.contentView = browser.pages.first
        try await wait { browser.isPainted }
        browser.reload()
        XCTAssertTrue(browser.isPainted)
        browser.discardPages()
        XCTAssertFalse(browser.hasCommitted)
        XCTAssertFalse(browser.isPainted)
    }

    func testPromotionWaitsForWindowAndPreviousExpires() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        var displayed: [Int] = []
        let pages = ArticlePages(dataStore: .nonPersistent(), openDelay: .zero,
                                 previousDelay: .milliseconds(300), settleCheck: .milliseconds(10),
                                 onDisplay: { displayed.append($0) })
        let targets = (1...3).map { ArticlePages.Target(id: $0, url: server.url("/\($0)")) }
        let window = window()
        defer { window.close() }
        await pages.show(targets[0], next: [targets[1]])
        window.contentView = pages.browser.pages.first
        try await wait { pages.browser.isPainted && pages.canShowAtOnce(2) }
        let old = pages.browser.pages.last
        let ahead = try XCTUnwrap(pages.ahead.first?.browser.pages.first)
        let hidden = try await ahead.evaluateJavaScript("document.visibilityState") as? String
        XCTAssertEqual(hidden, "hidden")
        XCTAssertEqual(Set(displayed), [1])
        await pages.show(targets[1], next: [])
        XCTAssertTrue(pages.previous === old)
        XCTAssertFalse(pages.browser.isPainted)
        let stillHidden = try await ahead.evaluateJavaScript("document.visibilityState") as? String
        XCTAssertEqual(stillHidden, "hidden")
        XCTAssertFalse(displayed.contains(2))
        window.contentView = ahead
        try await wait { pages.browser.isPainted }
        try await wait { displayed.contains(2) }
        XCTAssertEqual(Set(displayed), [1, 2])
        let visible = try await ahead.evaluateJavaScript("document.visibilityState") as? String
        XCTAssertEqual(visible, "visible")
        await pages.show(targets[1], next: [targets[2]])
        try await wait { pages.canShowAtOnce(3) }
        let promotion = Task { await pages.show(targets[2], next: []) }
        await promotion.value
        promotion.cancel()
        XCTAssertNotNil(pages.previous)
        XCTAssertFalse(pages.browser.isPainted)
        try await wait { pages.previous == nil }
        XCTAssertFalse(pages.browser.isPainted)
    }

    func testUncommittedAheadHasNoPrevious() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(delay: 2)])
        defer { server.stop() }
        let pages = ArticlePages(dataStore: .nonPersistent(), openDelay: .zero, settleCheck: .milliseconds(10))
        let first = ArticlePages.Target(id: 1, url: server.url("/1"))
        let next = ArticlePages.Target(id: 2, url: server.url("/2"))
        await pages.show(first, next: [next])
        XCTAssertFalse(pages.canShowAtOnce(2))
        await pages.show(next, next: [])
        XCTAssertNil(pages.previous)
        XCTAssertFalse(pages.browser.hasCommitted)
        await pages.show(nil, next: [])
        XCTAssertNil(pages.previous)
    }
}
