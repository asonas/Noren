import AppKit
import XCTest

@MainActor final class PageHandoffTests: XCTestCase {
    func testOpenAllowsOnlyWebPagesWithoutActivating() {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        var opened: [URL] = []
        let handoff = PageHandoff(open: { url, configuration in
            opened.append(url)
            XCTAssertFalse(configuration.activates)
        }, pasteboard: board)
        let allowed = ["http://localhost/article", "https://example.test/a?q=1#part"].map { URL(string: $0)! }
        for url in allowed { handoff.openInBrowser(url) }
        XCTAssertEqual(opened, allowed)
        for text in ["file:///tmp/a", "mailto:a@example.test", "javascript:alert(1)", "data:text/plain,a",
                     "about:blank", "choosy://example.test", "https:article", "https:///article"] {
            handoff.openInBrowser(URL(string: text)!)
        }
        XCTAssertEqual(opened, allowed)
    }

    func testCopyReplacesContentsWithAbsoluteString() {
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        board.setString("old", forType: .string)
        board.setData(Data([1]), forType: .tiff)
        let url = URL(string: "https://example.test/%E6%97%A5%E6%9C%AC?q=%E8%AA%9E#part")!
        PageHandoff(open: { _, _ in XCTFail("Unexpected open") }, pasteboard: board).copy(url)
        XCTAssertEqual(board.string(forType: .string), url.absoluteString)
        XCTAssertNil(board.data(forType: .tiff))
    }
}
