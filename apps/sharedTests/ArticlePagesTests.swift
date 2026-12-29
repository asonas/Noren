import WebKit
import XCTest

@MainActor
final class ArticlePagesTests: XCTestCase {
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

    func testCancellationWhileSettlingNeverLoadsNext() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        let pages = pages(settleCheck: .seconds(1))
        let first = Task { await pages.show(target(1, server), next: target(2, server)) }
        try await wait { pages.openedID == 1 && pages.browser.isShowingArticle }
        first.cancel()
        await pages.show(target(3, server), next: nil)
        await first.value
        try await wait { pages.browser.isShowingArticle && pages.openedID == 3 }
        XCTAssertFalse(server.paths.contains("/2"))
        XCTAssertNil(pages.ahead)
    }

    func testOnlyNextLoadsAndPromotionReusesPage() async throws {
        let server = try await LocalPages.start(["/1": .init(), "/2": .init(), "/3": .init()])
        defer { server.stop() }
        let pages = pages()
        await pages.show(target(1, server), next: target(2, server))
        try await wait { pages.ahead?.browser.isShowingArticle == true }
        XCTAssertEqual(pages.openedID, 1)
        XCTAssertEqual(pages.browser.url, server.url("/1"))
        XCTAssertFalse(server.paths.contains("/3"))
        let ahead = try XCTUnwrap(pages.ahead?.browser)
        let webView = ahead.pages.first
        await pages.show(target(2, server), next: nil)
        XCTAssertTrue(pages.browser === ahead)
        XCTAssertTrue(pages.browser.pages.first === webView)
        XCTAssertEqual(pages.openedID, 2)
        XCTAssertEqual(server.paths.filter { $0 == "/2" }.count, 1)
    }

    func testWaitsForCurrentResponse() async throws {
        let server = try await LocalPages.start(["/1": .init(delay: 0.4), "/2": .init()])
        defer { server.stop() }
        let pages = pages()
        let show = Task { await pages.show(target(1, server), next: target(2, server)) }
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
        let first = Task { await pages.show(target(1, server), next: target(2, server)) }
        try await Task.sleep(for: .milliseconds(20))
        first.cancel()
        let second = Task { await pages.show(target(2, server), next: target(3, server)) }
        try await Task.sleep(for: .milliseconds(20))
        second.cancel()
        await pages.show(target(3, server), next: nil)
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
            await pages.show(target(1, server), next: target(2, server))
            try await wait { pages.ahead?.browser.isShowingArticle == true }
            weak var browser = pages.ahead?.browser
            weak var webView = browser?.pages.first
            let current = pages.browser.pages.first
            let count = server.paths.filter { $0 == "/1" }.count
            await pages.show(target(switchesArticle ? 3 : 1, server), next: nil)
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
        await pages.show(target(1, server), next: target(2, server))
        try await wait { pages.ahead?.browser.pages.first?.isLoading == false }
        XCTAssertNil(pages.browser.message)
        await pages.show(target(2, server), next: nil)
        XCTAssertFalse(pages.browser.isShowingArticle)
        let closed = try await LocalPages.start([:])
        let unreachable = ArticlePages.Target(id: 3, url: closed.url("/3"))
        closed.stop()
        await pages.show(target(1, server), next: unreachable)
        try await wait { pages.ahead?.browser.message != nil }
        XCTAssertNil(pages.browser.message)
        await pages.show(unreachable, next: nil)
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
        await pages.show(target(1, server), next: target(2, server))
        let ahead = try XCTUnwrap(pages.ahead?.browser)
        try await wait { server.paths.contains { $0.hasPrefix("/state?") } }
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertFalse(ahead.isEditing)
        XCTAssertEqual(ahead.pages.count, 1)
        XCTAssertFalse(server.paths.contains("/popup"))
        let reports = server.paths.filter { $0.hasPrefix("/state?") }
        XCTAssertTrue(reports.allSatisfy { $0.contains("audio=false&web=false") })
        await pages.show(target(2, server), next: nil)
        let window = VisibleWindow(contentRect: NSRect(x: 0, y: 0, width: 240, height: 160),
                              styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        window.contentView = ahead.pages.first
        window.orderFrontRegardless()
        try await wait { server.paths.contains { $0.contains("audio=true&web=true") } }
    }
}
