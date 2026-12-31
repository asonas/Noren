import AppKit
import WebKit
import XCTest

@MainActor final class ReaderKeyWindow: NSWindow {
    override var isKeyWindow: Bool { true }
    override var occlusionState: NSWindow.OcclusionState { .visible }
}

@MainActor func readerKey(_ text: String = ";", repeat repeating: Bool = false,
                          modifiers: NSEvent.ModifierFlags = [], window: NSWindow) -> NSEvent {
    NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: modifiers, timestamp: 0,
                    windowNumber: window.windowNumber, context: nil, characters: text,
                    charactersIgnoringModifiers: text, isARepeat: repeating, keyCode: text == ";" ? 41 : 38)!
}

@MainActor func waitForReader(_ condition: () -> Bool) async throws {
    let deadline = Date().addingTimeInterval(10)
    while !condition(), Date() < deadline { try await Task.sleep(for: .milliseconds(20)) }
    XCTAssertTrue(condition())
}

@MainActor final class ReaderKeysTests: XCTestCase {
    func testNonTextInputClientMarkedText() {
        let window = window()
        defer { window.close() }
        let input = MarkedInputView()
        let key = ReaderKeys.KeyView()
        window.contentView!.addSubview(input)
        window.contentView!.addSubview(key)
        key.perform = { _ in XCTFail("Unexpected shortcut") }
        XCTAssertTrue(window.makeFirstResponder(input))
        input.setMarkedText("きじ", selectedRange: NSRange(location: 2, length: 0), replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssertFalse(key.handle(readerKey(window: window)))
        XCTAssertFalse(key.handle(readerKey("\u{0E}", modifiers: .control, window: window)))
        XCTAssertFalse(key.handle(readerKey("\u{10}", modifiers: .control, window: window)))
        input.unmarkText()
        var actions: [ReaderShortcut] = []
        key.perform = { actions.append($0) }
        XCTAssertTrue(key.handle(readerKey(window: window)))
        XCTAssertEqual(actions, [.openInBrowser])
    }
    private func window() -> ReaderKeyWindow {
        let window = ReaderKeyWindow(contentRect: NSRect(x: 0, y: 0, width: 600, height: 400),
                                     styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.orderFrontRegardless()
        return window
    }

    func testRepeatAndModifiers() {
        let window = window()
        defer { window.close() }
        let key = ReaderKeys.KeyView()
        window.contentView!.addSubview(key)
        window.makeFirstResponder(nil)
        var actions: [ReaderShortcut] = []
        key.perform = { actions.append($0) }
        XCTAssertTrue(key.handle(readerKey(window: window)))
        XCTAssertEqual(actions, [.openInBrowser])
        XCTAssertTrue(key.handle(readerKey(repeat: true, window: window)))
        XCTAssertEqual(actions, [.openInBrowser])
        XCTAssertTrue(key.handle(readerKey("j", repeat: true, window: window)))
        XCTAssertEqual(actions, [.openInBrowser, .next])
        for (text, action) in [("\u{0E}", ReaderShortcut.pageDown), ("\u{10}", .pageUp)] {
            XCTAssertTrue(key.handle(readerKey(text, modifiers: .control, window: window)))
            XCTAssertTrue(key.handle(readerKey(text, repeat: true, modifiers: .control, window: window)))
            XCTAssertEqual(Array(actions.suffix(2)), [action, action])
            for extra in [NSEvent.ModifierFlags.shift, .command, .option] {
                XCTAssertFalse(key.handle(readerKey(text, modifiers: [.control, extra], window: window)))
            }
            XCTAssertFalse(key.handle(readerKey(text, window: window)))
        }
        XCTAssertTrue(key.handle(readerKey("\u{0E}", modifiers: [.control, .capsLock], window: window)))
        XCTAssertTrue(key.handle(readerKey("j", modifiers: .capsLock, window: window)))
        actions.removeLast(2)
        for text in ["n", "p"] { XCTAssertFalse(key.handle(readerKey(text, window: window))) }
        for modifier in [NSEvent.ModifierFlags.command, .shift, .control, .option] {
            XCTAssertFalse(key.handle(readerKey(modifiers: modifier, window: window)))
        }
        XCTAssertEqual(actions, [.openInBrowser, .next, .pageDown, .pageDown, .pageUp, .pageUp])
    }

    func testNativeTextReceivesSemicolonAndMarkedTextIsIgnored() {
        let window = window()
        defer { window.close() }
        let text = NSTextView(frame: window.contentView!.bounds)
        window.contentView!.addSubview(text)
        let key = ReaderKeys.KeyView()
        window.contentView!.addSubview(key)
        key.perform = { _ in XCTFail("Unexpected shortcut") }
        XCTAssertTrue(window.makeFirstResponder(text))
        XCTAssertFalse(key.handle(readerKey("\u{0E}", modifiers: .control, window: window)))
        XCTAssertFalse(key.handle(readerKey("\u{10}", modifiers: .control, window: window)))
        let event = readerKey(window: window)
        let handled = key.handle(event)
        XCTAssertFalse(handled)
        if !handled { window.sendEvent(event) }
        XCTAssertTrue(text.string.contains(";") || text.string.contains("；") || text.hasMarkedText())
        text.setMarkedText("きじ", selectedRange: NSRange(location: 2, length: 0), replacementRange: NSRange(location: NSNotFound, length: 0))
        XCTAssertTrue(text.hasMarkedText())
        XCTAssertFalse(key.handle(readerKey(window: window)))
        text.unmarkText()
    }

    func testWebInputs() async throws {
        let server = try await LocalPages.start(["/": .init(body: "<html><body><input id='input'><div id='edit' contenteditable>text</div></body></html>")])
        defer { server.stop() }
        let window = window()
        defer { window.close() }
        let browser = Browser(dataStore: .nonPersistent())
        browser.openArticle(server.url("/"))
        let page = try XCTUnwrap(browser.pages.first)
        window.contentView = page
        window.makeFirstResponder(page)
        let key = ReaderKeys.KeyView()
        page.addSubview(key)
        key.browser = browser
        var actions: [ReaderShortcut] = []
        key.perform = { actions.append($0) }
        try await waitForReader { browser.isShowingArticle && !browser.isLoading }
        for id in ["input", "edit"] {
            _ = try await page.evaluateJavaScript("document.getElementById('\(id)').focus(); true")
            try await waitForReader { browser.isEditing }
            XCTAssertFalse(key.handle(readerKey(window: window)))
            XCTAssertFalse(key.handle(readerKey("\u{0E}", modifiers: .control, window: window)))
            XCTAssertFalse(key.handle(readerKey("\u{10}", modifiers: .control, window: window)))
            XCTAssertTrue(actions.isEmpty)
            _ = try await page.evaluateJavaScript("document.activeElement.blur(); true")
            try await waitForReader { !browser.isEditing }
        }
        window.makeFirstResponder(nil)
        XCTAssertTrue(key.handle(readerKey(window: window)))
        XCTAssertEqual(actions, [.openInBrowser])
    }
}

@MainActor private final class MarkedInputView: NSView, @MainActor NSTextInputClient {
    private var marked = false
    override var acceptsFirstResponder: Bool { true }
    func insertText(_ string: Any, replacementRange: NSRange) {}
    func setMarkedText(_ string: Any, selectedRange: NSRange, replacementRange: NSRange) { marked = true }
    func unmarkText() { marked = false }
    func selectedRange() -> NSRange { NSRange(location: 0, length: 0) }
    func markedRange() -> NSRange { NSRange(location: marked ? 0 : NSNotFound, length: marked ? 2 : 0) }
    func hasMarkedText() -> Bool { marked }
    func attributedSubstring(forProposedRange range: NSRange, actualRange: NSRangePointer?) -> NSAttributedString? { nil }
    func validAttributesForMarkedText() -> [NSAttributedString.Key] { [] }
    func firstRect(forCharacterRange range: NSRange, actualRange: NSRangePointer?) -> NSRect { .zero }
    func characterIndex(for point: NSPoint) -> Int { 0 }
}
