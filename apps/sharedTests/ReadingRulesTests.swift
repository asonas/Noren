import Foundation
import WebKit
import XCTest

private struct PageRules: Decodable {
    let aheadCount: Int; let openDelayMs: Int; let displayedMs: Int
    let responses: [Response]
    struct Response: Decodable { let status: Int; let hasBody: Bool; let readable: Bool }
}

@MainActor final class ReadingRulesTests: XCTestCase {
    func testPageRules() async throws {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent()
        let rules = try JSONDecoder().decode(PageRules.self, from: Data(contentsOf: root.appendingPathComponent("rules/reading.json")))
        XCTAssertEqual(ArticlePages.aheadCount, rules.aheadCount)
        // These delays are private implementation values, so source checks keep the shared contract visible.
        let pages = try String(contentsOf: root.appendingPathComponent("apps/shared/ArticlePages.swift"), encoding: .utf8)
        let view = try String(contentsOf: root.appendingPathComponent("apps/macos/ReaderView.swift"), encoding: .utf8)
        XCTAssertTrue(pages.contains("openDelay: Duration = .milliseconds(\(rules.openDelayMs))"))
        XCTAssertEqual(rules.displayedMs % 1000, 0)
        XCTAssertTrue(view.contains("Task.sleep(for: .seconds(\(rules.displayedMs / 1000)))"))
        var responses: [String: LocalPages.Page] = [:]
        for (index, response) in rules.responses.enumerated() {
            responses["/\(index)"] = .init(status: response.status, body: response.hasBody ? "<html><body>article</body></html>" : "")
        }
        responses["/frame"] = .init(body: "<html><iframe src='/2'></iframe></html>")
        let server = try await LocalPages.start(responses)
        defer { server.stop() }
        let browser = Browser(dataStore: .nonPersistent())
        for (index, response) in rules.responses.enumerated() {
            browser.openArticle(server.url("/\(index)"))
            let deadline = Date().addingTimeInterval(10)
            while (!browser.hasCommitted || browser.isLoading), Date() < deadline {
                try await Task.sleep(for: .milliseconds(10))
            }
            XCTAssertTrue(browser.hasCommitted, "\(index)")
            XCTAssertEqual(browser.isShowingArticle, response.readable, "\(index)")
        }
        browser.openArticle(server.url("/frame"))
        let deadline = Date().addingTimeInterval(10)
        while (!browser.hasCommitted || browser.isLoading), Date() < deadline { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertTrue(browser.isShowingArticle)
        XCTAssertTrue(server.paths.contains("/2"))
    }
}
