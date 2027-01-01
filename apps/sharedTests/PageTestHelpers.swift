import WebKit
import XCTest

// WebKit paints a page only while its window says that it is visible. This window says so
// without being on screen, so the tests cover nobody's work.
@MainActor final class QuietWindow: NSWindow {
    fileprivate var actsAsKey = false
    // A button takes a click only in a window on screen, so this one is transparent and behind everything.
    fileprivate var takesClicks = false
    // WebKit asks again only when it hears of a change. Without this, a page put in before the window shows stays hidden.
    private var isShown = false {
        didSet { NotificationCenter.default.post(name: NSWindow.didChangeOcclusionStateNotification, object: self) }
    }
    override var isVisible: Bool { isShown || super.isVisible }
    override var occlusionState: NSWindow.OcclusionState { .visible }
    override var isKeyWindow: Bool { actsAsKey || super.isKeyWindow }

    private func show() {
        if takesClicks {
            alphaValue = 0
            ignoresMouseEvents = true
            super.orderBack(nil)
        } else {
            isShown = true
        }
    }

    override func orderFront(_ sender: Any?) { show() }
    override func orderFrontRegardless() { show() }
    override func makeKeyAndOrderFront(_ sender: Any?) { show() }
    override func orderBack(_ sender: Any?) { show() }

    override func orderOut(_ sender: Any?) {
        isShown = false
        super.orderOut(sender)
    }

    override func close() {
        isShown = false
        super.close()
    }
}

@MainActor func pageTestWindow(_ view: NSView? = nil, width: CGFloat, height: CGFloat,
                               isKey: Bool = true, takesClicks: Bool = false) -> QuietWindow {
    let window = QuietWindow(contentRect: NSRect(x: 0, y: 0, width: width, height: height),
                             styleMask: [.titled], backing: .buffered, defer: false)
    window.isReleasedWhenClosed = false
    window.actsAsKey = isKey
    window.takesClicks = takesClicks
    if let view { window.contentView = view }
    window.orderFrontRegardless()
    return window
}

@MainActor func openTestOverlay(_ article: WKWebView, browser: Browser) async throws -> WKWebView {
    _ = try await article.evaluateJavaScript("document.querySelector('#link').click()")
    // Browser learns of loading a moment later than the page, so ask the page.
    try await waitForReader { browser.pages.count == 2 && browser.pages[1].url != nil && !browser.pages[1].isLoading }
    return try XCTUnwrap(browser.pages.last)
}
