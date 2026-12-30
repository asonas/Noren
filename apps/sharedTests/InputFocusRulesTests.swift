import AppKit
import WebKit
import XCTest

private struct FocusRule: Decodable {
    let name: String; let html: String; let focus: String; let editing: Bool
    let then: String?; let thenEditing: Bool?
}

@MainActor final class InputFocusRulesTests: XCTestCase {
    func testSharedInputFocusRules() async throws {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent()
        let rules = try JSONDecoder().decode([FocusRule].self, from: Data(contentsOf: root.appendingPathComponent("rules/input-focus.json")))
        let server = try await LocalPages.start(Dictionary(uniqueKeysWithValues: rules.enumerated().map {
            ("/\($0.offset)", LocalPages.Page(body: "<html><body>\($0.element.html)</body></html>"))
        }))
        defer { server.stop() }
        let window = VisibleWindow(contentRect: NSRect(x: 0, y: 0, width: 500, height: 400),
                              styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.makeKeyAndOrderFront(nil)
        window.orderFrontRegardless()
        defer { window.close() }
        for (index, rule) in rules.enumerated() {
            let tracker = WebInputFocus()
            let config = WKWebViewConfiguration()
            config.websiteDataStore = .nonPersistent()
            tracker.install(on: config.userContentController)
            let page = WKWebView(frame: window.contentView!.bounds, configuration: config)
            window.contentView = page
            window.makeFirstResponder(page)
            page.load(URLRequest(url: server.url("/\(index)")))
            let deadline = Date().addingTimeInterval(10)
            while page.isLoading, Date() < deadline { try await Task.sleep(for: .milliseconds(10)) }
            XCTAssertFalse(page.isLoading, rule.name)
            _ = try await page.evaluateJavaScript("(() => { \(rule.focus); return true; })()")
            try await check(tracker, page, rule.editing, rule.name)
            if let script = rule.then {
                _ = try await page.evaluateJavaScript("(() => { \(script); return true; })()")
                try await check(tracker, page, try XCTUnwrap(rule.thenEditing), rule.name)
            }
            config.userContentController.removeAllScriptMessageHandlers()
        }
    }
    private func check(_ tracker: WebInputFocus, _ page: WKWebView, _ expected: Bool, _ name: String) async throws {
        // A page-world round trip lets focus events reach the isolated-world message handler.
        _ = try await page.callAsyncJavaScript("await Promise.race([new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))), new Promise(resolve => setTimeout(resolve, 100))]); return true",
                                             arguments: [:], in: nil, contentWorld: .page)
        let deadline = Date().addingTimeInterval(expected ? 5 : 0.1)
        repeat { try await Task.sleep(for: .milliseconds(10)) }
        while tracker.isEditing != expected && Date() < deadline
        if tracker.isEditing != expected {
            let focus = try await page.evaluateJavaScript("JSON.stringify({active:document.activeElement.outerHTML, focused:document.hasFocus()})")
            XCTFail("\(name): expected \(expected), got \(tracker.isEditing); \(focus)")
        }
    }
}
