import SwiftUI
import WebKit

struct BrowserView: NSViewRepresentable {
    let browser: Browser

    func makeNSView(context: Context) -> NSView { NSView() }

    func updateNSView(_ container: NSView, context: Context) {
        guard let page = browser.pages.last, container.subviews.first !== page else { return }
        container.subviews.forEach { $0.removeFromSuperview() }
        page.frame = container.bounds
        page.autoresizingMask = [.width, .height]
        container.addSubview(page)
        Task { @MainActor [weak page] in
            guard let page, page.superview === container else { return }
            page.window?.makeFirstResponder(page)
        }
    }
}
