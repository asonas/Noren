import SwiftUI
import XCTest

@MainActor func clickPageCopy(_ window: NSWindow, inset: CGFloat) {
    let point = NSPoint(x: window.contentView!.bounds.width - inset, y: 15)
    for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
        window.sendEvent(NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: 0,
                                          windowNumber: window.windowNumber, context: nil,
                                          eventNumber: 0, clickCount: 1, pressure: 1)!)
    }
}

@MainActor final class PageAddressTests: XCTestCase {
    func testCompleteURLCopy() async throws {
        let url = URL(string: "https://example.com/" + String(repeating: "%E6%97%A5", count: 100) + "?a=1&b=2#part")!
        let board = NSPasteboard.withUniqueName()
        defer { board.releaseGlobally() }
        let window = ReaderKeyWindow(contentRect: NSRect(x: 0, y: 0, width: 300, height: 30), styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = NSHostingView(rootView: PageAddress(url: url, handoff: PageHandoff(pasteboard: board)))
        window.orderFrontRegardless()
        defer { window.contentView = nil; window.close() }
        window.contentView!.layoutSubtreeIfNeeded()
        await Task.yield()
        let view = window.contentView!
        func look() -> Data? {
            guard let image = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return nil }
            view.cacheDisplay(in: view.bounds, to: image)
            return image.tiffRepresentation
        }
        let idle = try XCTUnwrap(look())
        clickPageCopy(window, inset: 11)
        try await waitForReader { board.string(forType: .string) == url.absoluteString }
        // The button shows a mark for a moment, then looks as before.
        try await waitForReader { look() != idle }
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertNotEqual(look(), idle)
        try await waitForReader { look() == idle }
    }
}
