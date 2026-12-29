import WebKit
import XCTest

@MainActor
final class BrowserTests: XCTestCase {
    func testArticleHTTPStatusAndIframe() async throws {
        let server = try await LocalPages.start([
            "/ok": .init(), "/redirect": .init(status: 302, location: "/ok"),
            "/forbidden": .init(status: 403), "/missing": .init(status: 404),
            "/empty": .init(status: 404, body: ""),
            "/error": .init(status: 500), "/unavailable": .init(status: 503),
            "/frame": .init(body: "<html><iframe src='/missing'></iframe></html>")
        ])
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        for (path, expected) in [("/ok", true), ("/redirect", true), ("/forbidden", true), ("/missing", true),
                                 ("/empty", false), ("/error", false), ("/unavailable", false), ("/frame", true)] {
            browser.openArticle(server.url(path))
            let deadline = Date().addingTimeInterval(10)
            while Date() < deadline {
                if browser.pages.first?.url == server.url(path == "/redirect" ? "/ok" : path), browser.pages.first?.isLoading == false { break }
                try await Task.sleep(for: .milliseconds(20))
            }
            XCTAssertEqual(browser.isShowingArticle, expected, path)
        }
        XCTAssertTrue(server.paths.contains("/missing"))
        let closed = try await LocalPages.start([:])
        let url = closed.url("/unreachable")
        closed.stop()
        browser.openArticle(url)
        let deadline = Date().addingTimeInterval(10)
        while browser.message == nil, Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
        XCTAssertNotNil(browser.message)
        XCTAssertFalse(browser.isShowingArticle)
    }
    func testInterruptedArticleRemainsShowingAfterFailure() async throws {
        let server = try await LocalPages.start([
            "/interrupted": .init(body: "<html><body>" + String(repeating: "article ", count: 10000), contentLength: 1000000)
        ])
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        browser.openArticle(server.url("/interrupted"))
        let deadline = Date().addingTimeInterval(10)
        while browser.message == nil, Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
        XCTAssertNotNil(browser.message)
        XCTAssertTrue(browser.isShowingArticle)
    }

    func testNewArticleReplacesPagesAndKeepsDataStore() {
        let store = WKWebsiteDataStore.nonPersistent()
        let browser = Browser(dataStore: store)
        let first = browser.pages.first
        browser.openArticle(URL(string: "about:blank")!)
        XCTAssertEqual(browser.pages.count, 1)
        XCTAssertFalse(browser.pages.first === first)
        XCTAssertTrue(browser.pages.first?.configuration.websiteDataStore === store)
        browser.discardPages()
        XCTAssertTrue(browser.pages.isEmpty)
        XCTAssertNil(browser.url)
        XCTAssertFalse(browser.isEditing)
    }

    func testClearsParentDomainOnly() async {
        let store = WKWebsiteDataStore.nonPersistent()
        await seed(store)
        let browser = Browser(dataStore: store)
        let removed = await browser.clearSiteData(for: "editor.note.com")
        XCTAssertTrue(removed.contains("note.com"))
        let remaining = await store.httpCookieStore.allCookies()
        XCTAssertEqual(Set(remaining.map { "\($0.name):\($0.domain.trimmingCharacters(in: CharacterSet(charactersIn: ".")))" }),
                       ["example_test:example.com"])
    }

    func testSimilarSuffixDoesNotMatch() async {
        let store = WKWebsiteDataStore.nonPersistent()
        await seed(store)
        let browser = Browser(dataStore: store)
        let removed = await browser.clearSiteData(for: "notnote.com")
        XCTAssertTrue(removed.isEmpty)
        let remaining = await store.httpCookieStore.allCookies()
        XCTAssertEqual(Set(remaining.map { "\($0.name):\($0.domain.trimmingCharacters(in: CharacterSet(charactersIn: ".")))" }),
                       ["note_test:note.com", "example_test:example.com"])
    }

    private func seed(_ store: WKWebsiteDataStore) async {
        for (name, domain) in [("note_test", "note.com"), ("example_test", "example.com")] {
            let cookie = HTTPCookie(properties: [
                .name: name, .value: "test", .domain: domain, .path: "/",
                .expires: Date().addingTimeInterval(3600)
            ])!
            await store.httpCookieStore.setCookie(cookie)
        }
    }
}
