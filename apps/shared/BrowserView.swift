import SwiftUI
import WebKit

struct BrowserView: NSViewRepresentable {
    let browser: Browser
    var previous: WKWebView? = nil
    var focusOnDisplay = true

    func makeNSView(context: Context) -> BrowserContainer { BrowserContainer() }

    func updateNSView(_ container: BrowserContainer, context: Context) {
        guard let page = browser.pages.last else {
            container.subviews.forEach { $0.removeFromSuperview() }
            container.isCovered = false
            return
        }
        let overlay = previous === page ? nil : previous
        let changed = container.subviews.first !== page
        container.subviews.filter { $0 !== page && $0 !== overlay }.forEach { $0.removeFromSuperview() }
        if changed {
            page.frame = container.bounds
            page.autoresizingMask = [.width, .height]
            container.addSubview(page, positioned: .below, relativeTo: nil)
        }
        container.isCovered = overlay != nil
        if let overlay {
            if let responder = container.window?.firstResponder as? NSView,
               responder === overlay || responder.isDescendant(of: overlay) {
                container.window?.makeFirstResponder(nil)
            }
            overlay.setAccessibilityHidden(true)
            overlay.frame = container.bounds
            overlay.autoresizingMask = [.width, .height]
            if overlay.superview !== container { container.addSubview(overlay) }
        }
        guard changed, focusOnDisplay else { return }
        Task { @MainActor [weak page] in
            guard let page, page.superview === container else { return }
            page.window?.makeFirstResponder(page)
        }
    }
}

final class BrowserContainer: NSView {
    var isCovered = false
    override func hitTest(_ point: NSPoint) -> NSView? {
        isCovered ? nil : super.hitTest(point)
    }
}
