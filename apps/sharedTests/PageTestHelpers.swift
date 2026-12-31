import WebKit
import XCTest

@MainActor func pageTestWindow(_ view: NSView, width: CGFloat, height: CGFloat) -> ReaderKeyWindow {
    let window = ReaderKeyWindow(contentRect: NSRect(x: 0, y: 0, width: width, height: height),
                                 styleMask: [.titled], backing: .buffered, defer: false)
    window.isReleasedWhenClosed = false
    window.contentView = view
    window.orderFrontRegardless()
    return window
}

@MainActor func openTestOverlay(_ article: WKWebView, browser: Browser) async throws -> WKWebView {
    _ = try await article.evaluateJavaScript("document.querySelector('#link').click()")
    // Browser learns of loading a moment later than the page, so ask the page.
    try await waitForReader { browser.pages.count == 2 && browser.pages[1].url != nil && !browser.pages[1].isLoading }
    return try XCTUnwrap(browser.pages.last)
}
