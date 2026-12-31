import WebKit
import XCTest

@MainActor
final class ArticlePagesTests: XCTestCase {
    func testPageURLFollowsNavigationAndUsesNewSelection() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init()])
        defer { server.stop() }
        let pages = pages()
        let first = target(1, server), second = target(2, server)
        XCTAssertNil(pages.pageURL(for: nil))
        for text in ["about:blank", "data:text/plain,a", "mailto:a@example.test", "https:article"] {
            XCTAssertNil(pages.pageURL(for: .init(id: 9, url: URL(string: text)!)))
        }
        await pages.show(first, next: [])
        try await wait { pages.browser.isShowingArticle && !pages.browser.isLoading }
        XCTAssertEqual(pages.pageURL(for: first), first.url)
        XCTAssertEqual(pages.pageURL(for: second), second.url)
        pages.browser.load(second.url)
        try await wait { pages.browser.url == second.url && !pages.browser.isLoading }
        XCTAssertEqual(pages.pageURL(for: first), second.url)
        pages.browser.load(URL(string: "about:blank")!)
        try await wait { pages.browser.url?.scheme == "about" }
        XCTAssertNil(pages.pageURL(for: first))
    }

    func testPageURLFallsBackAfterConnectionFailure() async throws {
        let server = try await LocalPages.start([:])
        let article = target(1, server)
        server.stop()
        let pages = pages()
        await pages.show(article, next: [])
        try await wait { pages.browser.message != nil }
        XCTAssertNil(pages.browser.url)
        XCTAssertEqual(pages.pageURL(for: article), article.url)
    }

    private func pages(delay: Duration = .milliseconds(10), settleCheck: Duration = .milliseconds(20)) -> ArticlePages {
        ArticlePages(dataStore: .nonPersistent(), openDelay: delay,
                     settleCheck: settleCheck, settleLimit: .seconds(3))
    }
    private func target(_ id: Int, _ server: LocalPages) -> ArticlePages.Target {
        .init(id: id, url: server.url("/\(id)"))
    }
    private func wait(_ condition: () -> Bool) async throws {
        let deadline = Date().addingTimeInterval(10)
        while !condition(), Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
        XCTAssertTrue(condition())
    }

    func testWarningReleasesFarthestAndNormalRestoresLimit() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init(), "/4": .init()])
        defer { server.stop() }
        let pages = pages()
        let next = (2...ArticlePages.aheadCount + 1).map { target($0, server) }
        await pages.show(target(1, server), next: next)
        let nearest = pages.ahead[0].browser.pages.first
        weak var farthest = pages.ahead.last?.browser
        pages.memoryPressureChanged(.warning)
        XCTAssertEqual(pages.aheadLimit, ArticlePages.aheadCount - 1)
        XCTAssertTrue(pages.ahead[0].browser.pages.first === nearest)
        try await wait { farthest == nil }
        pages.memoryPressureChanged(.warning)
        XCTAssertEqual(pages.aheadLimit, ArticlePages.aheadCount - 2)
        pages.memoryPressureChanged(.critical)
        XCTAssertTrue(pages.ahead.isEmpty)
        XCTAssertEqual(pages.openedID, 1)
        pages.memoryPressureChanged(.normal)
        XCTAssertEqual(pages.aheadLimit, ArticlePages.aheadCount)
        XCTAssertTrue(pages.ahead.isEmpty)
        await pages.show(target(1, server), next: next)
        XCTAssertEqual(pages.ahead.count, ArticlePages.aheadCount)
    }

    func testAheadLoadsSeriallyAndStopsAtLimit() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(delay: 0.5),
                                                 "/3": .init(), "/4": .init(), "/5": .init()])
        defer { server.stop() }
        let pages = pages()
        let show = Task { await pages.show(target(1, server), next: (2...5).map { target($0, server) }) }
        try await wait { server.paths.contains("/2") }
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertFalse(server.paths.contains("/3"))
        await show.value
        try await wait { pages.ahead.count == ArticlePages.aheadCount && pages.ahead.allSatisfy { $0.browser.isShowingArticle } }
        XCTAssertEqual(server.paths.filter { (1...ArticlePages.aheadCount + 1).map { "/\($0)" }.contains($0) }, (1...ArticlePages.aheadCount + 1).map { "/\($0)" })
        XCTAssertFalse(server.paths.contains("/5"))
        XCTAssertTrue(pages.ahead.allSatisfy { !$0.browser.isPainted && $0.target.id != pages.openedID })
        await pages.show(target(1, server), next: [])
        XCTAssertTrue(pages.ahead.isEmpty)
    }

    func testSkippedArticlesPromoteWithoutReloading() async throws {
        for destination in 3...ArticlePages.aheadCount + 1 {
            let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init(), "/4": .init()])
            defer { server.stop() }
            let pages = pages()
            await pages.show(target(1, server), next: (2...ArticlePages.aheadCount + 1).map { target($0, server) })
            try await wait { pages.ahead.allSatisfy { $0.browser.isShowingArticle } }
            let ahead = try XCTUnwrap(pages.ahead.first { $0.target.id == destination }?.browser)
            let webView = ahead.pages.first
            XCTAssertTrue(pages.canShowAtOnce(destination))
            await pages.show(target(destination, server), next: [])
            XCTAssertTrue(pages.browser === ahead)
            XCTAssertTrue(pages.browser.pages.first === webView)
            XCTAssertEqual(server.paths.filter { $0 == "/\(destination)" }.count, 1)
        }
    }

    func testRetainsOnlyAheadInNewRange() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init(), "/4": .init(), "/5": .init()])
        defer { server.stop() }
        let pages = pages()
        await pages.show(target(1, server), next: (2...ArticlePages.aheadCount + 1).map { target($0, server) })
        try await wait { pages.ahead.allSatisfy { $0.browser.isShowingArticle } }
        weak var discarded = pages.ahead.first?.browser
        weak var discardedView = discarded?.pages.first
        let retained = pages.ahead[1].browser
        let retainedView = retained.pages.first
        await pages.show(target(4, server), next: [target(3, server), target(5, server)])
        try await wait { discarded == nil && discardedView == nil && server.paths.contains("/5") }
        XCTAssertEqual(pages.ahead.map { $0.target.id }, [3, 5])
        XCTAssertTrue(pages.ahead[0].browser === retained)
        XCTAssertTrue(pages.ahead[0].browser.pages.first === retainedView)
        XCTAssertEqual(server.paths.filter { $0 == "/3" }.count, 1)
        XCTAssertEqual(server.paths.filter { $0 == "/5" }.count, 1)
    }

    func testReleaseAheadStopsPendingLoadsUntilNextShow() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(delay: 0.5), "/3": .init()])
        defer { server.stop() }
        let pages = pages()
        let next = [target(2, server), target(3, server)]
        let show = Task { await pages.show(target(1, server), next: next) }
        try await wait { server.paths.contains("/2") }
        weak var ahead = pages.ahead.first?.browser
        weak var webView = ahead?.pages.first
        let current = pages.browser.pages.first
        pages.memoryPressureChanged(.critical)
        await show.value
        try await wait { ahead == nil && webView == nil }
        try await Task.sleep(for: .milliseconds(600))
        XCTAssertTrue(pages.ahead.isEmpty)
        XCTAssertFalse(server.paths.contains("/3"))
        XCTAssertTrue(pages.browser.pages.first === current)
        XCTAssertEqual(pages.openedID, 1)
        pages.memoryPressureChanged(.normal)
        await pages.show(target(1, server), next: next)
        try await wait { server.paths.contains("/3") }
    }

    func testCancelledShowRetainsLoadingAheadAndWaitsBeforeContinuing() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(delay: 0.6), "/3": .init()])
        defer { server.stop() }
        let pages = pages()
        let next = [target(2, server), target(3, server)]
        let first = Task { await pages.show(target(1, server), next: next) }
        try await wait { server.paths.contains("/2") }
        let retained = try XCTUnwrap(pages.ahead.first?.browser)
        let webView = retained.pages.first
        first.cancel()
        await first.value
        XCTAssertTrue(pages.ahead.first?.browser === retained)
        XCTAssertFalse(server.paths.contains("/3"))
        let second = Task { await pages.show(target(1, server), next: next) }
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertFalse(server.paths.contains("/3"))
        await second.value
        try await wait { server.paths.contains("/3") }
        XCTAssertTrue(pages.ahead.first?.browser.pages.first === webView)
        XCTAssertEqual(server.paths.filter { $0 == "/2" }.count, 1)
    }

    func testCancellationWhileSettlingNeverLoadsNext() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        let pages = pages(settleCheck: .seconds(1))
        let first = Task { await pages.show(target(1, server), next: [target(2, server)]) }
        try await wait { pages.openedID == 1 && pages.browser.isShowingArticle }
        first.cancel()
        await pages.show(target(3, server), next: [])
        await first.value
        try await wait { pages.browser.isShowingArticle && pages.openedID == 3 }
        XCTAssertFalse(server.paths.contains("/2"))
        XCTAssertTrue(pages.ahead.isEmpty)
    }

    func testOnlyNextLoadsAndPromotionReusesPage() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        let pages = pages()
        await pages.show(target(1, server), next: [target(2, server)])
        try await wait { pages.ahead.first?.browser.isShowingArticle == true }
        XCTAssertEqual(pages.openedID, 1)
        XCTAssertEqual(pages.browser.url, server.url("/1"))
        XCTAssertFalse(server.paths.contains("/3"))
        let ahead = try XCTUnwrap(pages.ahead.first?.browser)
        let webView = ahead.pages.first
        await pages.show(target(2, server), next: [])
        XCTAssertTrue(pages.browser === ahead)
        XCTAssertTrue(pages.browser.pages.first === webView)
        XCTAssertEqual(pages.openedID, 2)
        XCTAssertEqual(server.paths.filter { $0 == "/2" }.count, 1)
    }

    func testWaitsForCurrentResponse() async throws {
        let server = try await LocalPages.start(["/1": .init(delay: 0.4), "/2": .init()])
        defer { server.stop() }
        let pages = pages()
        let show = Task { await pages.show(target(1, server), next: [target(2, server)]) }
        try await wait { server.paths.contains("/1") }
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertFalse(server.paths.contains("/2"))
        await show.value
        try await wait { server.paths.contains("/2") }
    }

    func testCancelledSelectionsNeverLoad() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        let pages = pages(delay: .milliseconds(100))
        let first = Task { await pages.show(target(1, server), next: [target(2, server)]) }
        try await Task.sleep(for: .milliseconds(20))
        first.cancel()
        let second = Task { await pages.show(target(2, server), next: [target(3, server)]) }
        try await Task.sleep(for: .milliseconds(20))
        second.cancel()
        await pages.show(target(3, server), next: [])
        await first.value
        await second.value
        try await wait { server.paths.contains("/3") }
        XCTAssertFalse(server.paths.contains("/1"))
        XCTAssertFalse(server.paths.contains("/2"))
    }

    func testDiscardReleasesAheadWithoutReopeningCurrent() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        let pages = pages()
        for switchesArticle in [false, true] {
            await pages.show(target(1, server), next: [target(2, server)])
            try await wait { pages.ahead.first?.browser.isShowingArticle == true }
            weak var browser = pages.ahead.first?.browser
            weak var webView = browser?.pages.first
            let current = pages.browser.pages.first
            let count = server.paths.filter { $0 == "/1" }.count
            await pages.show(target(switchesArticle ? 3 : 1, server), next: [])
            try await wait { browser == nil && webView == nil }
            if !switchesArticle {
                XCTAssertTrue(pages.browser.pages.first === current)
                XCTAssertEqual(server.paths.filter { $0 == "/1" }.count, count)
            }
        }
    }

    func testAheadFailuresStayWithTheirBrowser() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(status: 500)])
        defer { server.stop() }
        let pages = pages()
        await pages.show(target(1, server), next: [target(2, server)])
        try await wait { pages.ahead.first?.browser.pages.first?.isLoading == false }
        XCTAssertNil(pages.browser.message)
        await pages.show(target(2, server), next: [])
        XCTAssertFalse(pages.browser.isShowingArticle)
        let closed = try await LocalPages.start([:])
        let unreachable = ArticlePages.Target(id: 3, url: closed.url("/3"))
        closed.stop()
        await pages.show(target(1, server), next: [unreachable])
        try await wait { pages.ahead.first?.browser.message != nil }
        XCTAssertNil(pages.browser.message)
        await pages.show(unreachable, next: [])
        XCTAssertNotNil(pages.browser.message)
        XCTAssertFalse(pages.browser.isShowingArticle)
    }

    func testAheadSuspendsMediaPopupsAndEditingUntilDisplay() async throws {
        let html = #"""
        <html><body><input autofocus><audio autoplay loop></audio><script>
        const samples = 800;
        const data = new ArrayBuffer(44 + samples * 2), view = new DataView(data);
        const text = (offset, value) => [...value].forEach((c, i) => view.setUint8(offset + i, c.charCodeAt(0)));
        text(0, 'RIFF'); view.setUint32(4, 36 + samples * 2, true); text(8, 'WAVEfmt ');
        view.setUint32(16, 16, true); view.setUint16(20, 1, true); view.setUint16(22, 1, true);
        view.setUint32(24, 8000, true); view.setUint32(28, 16000, true);
        view.setUint16(32, 2, true); view.setUint16(34, 16, true);
        text(36, 'data'); view.setUint32(40, samples * 2, true);
        for (let i = 0; i < samples; i++) view.setInt16(44 + i * 2, Math.sin(i / 8) * 2, true);
        const audio = document.querySelector('audio');
        audio.src = URL.createObjectURL(new Blob([data], {type: 'audio/wav'}));
        const context = new AudioContext(), oscillator = context.createOscillator(), gain = context.createGain();
        gain.gain.value = 0.00001; oscillator.connect(gain).connect(context.destination); oscillator.start();
        window.open('/popup');
        setInterval(() => fetch('/state?audio=' + (audio.currentTime > 0) + '&web=' +
          (context.currentTime > 0) + '&focus=' + (document.activeElement.tagName === 'INPUT')), 50);
        </script></body></html>
        """#
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(body: html), "/popup": .init()])
        defer { server.stop() }
        let pages = pages()
        await pages.show(target(1, server), next: [target(2, server)])
        let ahead = try XCTUnwrap(pages.ahead.first?.browser)
        try await wait { server.paths.contains { $0.hasPrefix("/state?") } }
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertFalse(ahead.isEditing)
        XCTAssertEqual(ahead.pages.count, 1)
        XCTAssertFalse(server.paths.contains("/popup"))
        let reports = server.paths.filter { $0.hasPrefix("/state?") }
        XCTAssertTrue(reports.allSatisfy { $0.contains("audio=false&web=false") })
        await pages.show(target(2, server), next: [])
        let window = VisibleWindow(contentRect: NSRect(x: 0, y: 0, width: 240, height: 160),
                              styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        window.contentView = ahead.pages.first
        window.orderFrontRegardless()
        try await wait { server.paths.contains { $0.contains("audio=true&web=true") } }
    }
}
