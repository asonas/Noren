import WebKit
import XCTest

@MainActor
final class BrowserTests: XCTestCase {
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
