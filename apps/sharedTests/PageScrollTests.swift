import WebKit
import XCTest

@MainActor func waitForPage(_ page: WKWebView, _ expression: String) async throws {
    let deadline = Date().addingTimeInterval(10)
    while Date() < deadline {
        if try await page.evaluateJavaScript(expression) as? Bool == true { return }
        try await Task.sleep(for: .milliseconds(20))
    }
    let geometry = try await page.evaluateJavaScript("JSON.stringify({y:scrollY,height:innerHeight,body:document.body.scrollTop,main:document.querySelector('main,#main')?.scrollTop})") as? String
    XCTFail("Page condition not met: \(expression); \(geometry ?? "")")
}

@MainActor final class PageScrollTests: XCTestCase {
    func testDocumentAndInnerFrames() async throws {
        let cases = [
            ("<!doctype html><style>body{margin:0;height:5000px}</style>", "document.scrollingElement", "innerHeight"),
            ("<style>html{overflow:hidden}body{margin:0;height:100vh;overflow:auto}</style><div style='height:5000px'>body</div>", "document.body", "document.body.clientHeight"),
            ("<!doctype html><style>html,body{margin:0;overflow:hidden}#main{height:100vh;overflow:auto}</style><div id='main'><div style='height:5000px'>div</div></div>", "document.querySelector('#main')", "document.querySelector('#main').clientHeight"),
            ("<!doctype html><style>html,body{margin:0;overflow:hidden}body{display:flex}nav{width:100px;height:100vh;overflow:auto}main{flex:1;height:100vh;overflow:auto}</style><nav><div style='height:5000px'>nav</div></nav><main><div style='height:5000px'>main</div></main>", "document.querySelector('main')", "document.querySelector('main').clientHeight")
        ]
        for (body, element, height) in cases {
            let server = try await LocalPages.start(["/": .init(body: body)])
            defer { server.stop() }
            let browser = Browser(dataStore: .nonPersistent())
            browser.openArticle(server.url("/"))
            let page = try XCTUnwrap(browser.pages.first)
            let window = pageTestWindow(page, width: 800, height: 600)
            defer { window.contentView = nil; window.close() }
            try await waitForReader { browser.isPainted && !browser.isLoading }
            await browser.scrollPage(down: true)
            try await waitForPage(page, "Math.abs(\(element).scrollTop - (\(height) - 40)) < 2")
            await browser.scrollPage(down: true)
            try await waitForPage(page, "Math.abs(\(element).scrollTop - 2 * (\(height) - 40)) < 2")
            await browser.scrollPage(down: false)
            try await waitForPage(page, "Math.abs(\(element).scrollTop - (\(height) - 40)) < 2")
            await browser.scrollPage(down: false)
            try await waitForPage(page, "\(element).scrollTop < 2")
        }
    }

    func testOnlyTopPageScrolls() async throws {
        let body = "<!doctype html><style>body{height:5000px}</style><a href='/top' target='_blank' id='link'>open</a>"
        let server = try await LocalPages.start(["/": .init(body: body), "/top": .init(body: body)])
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        browser.openArticle(server.url("/"))
        let article = try XCTUnwrap(browser.pages.first)
        let window = pageTestWindow(article, width: 800, height: 600)
        defer { window.contentView = nil; window.close() }
        try await waitForReader { browser.isPainted && !browser.isLoading }
        // Browser takes a page as painted after a second in any case, so ask whether the window really shows it.
        let visibility = try await article.evaluateJavaScript("document.visibilityState") as? String
        XCTAssertEqual(visibility, "visible")
        let top = try await openTestOverlay(article, browser: browser)
        window.contentView = top
        await browser.scrollPage(down: true)
        try await waitForPage(top, "scrollY > 500")
        let below = try await article.evaluateJavaScript("scrollY") as? Double
        XCTAssertEqual(below, 0)
    }
}
