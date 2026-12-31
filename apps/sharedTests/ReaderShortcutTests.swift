import AppKit
import XCTest

final class ReaderShortcutTests: XCTestCase {
    func testAllModifiersAndGuards() {
        let plain: [String: ReaderShortcut] = ["j": .next, "k": .previous, "r": .reload, "m": .toggleRead, ";": .openInBrowser]
        let control: [String: ReaderShortcut] = ["\u{0E}": .pageDown, "\u{10}": .pageUp]
        for text in ["j", "k", "r", "m", ";", "\u{0E}", "\u{10}", "n", "p", "J", ""] {
            for mask in 0..<16 {
                let flags: [NSEvent.ModifierFlags] = [.control, .shift, .option, .command]
                let modifiers = flags.enumerated().reduce(NSEvent.ModifierFlags()) { result, entry in
                    mask & (1 << entry.offset) != 0 ? result.union(entry.element) : result
                }
                for guards in 0..<32 {
                    let expected = guards != 0 ? nil : mask == 0 ? plain[text] : mask == 1 ? control[text] : nil
                    let actual = readerShortcut(characters: text, modifiers: modifiers,
                        readerIsKey: guards & 1 == 0, hasSheet: guards & 2 != 0,
                        nativeInput: guards & 4 != 0, markedText: guards & 8 != 0, webInput: guards & 16 != 0)
                    XCTAssertEqual(actual, expected, "\(text) modifiers=\(mask) guards=\(guards)")
                }
            }
        }
    }
    func testKeysAndGuards() {
        func key(_ text: String, _ flags: [Bool] = [false, true, false, false, false, false]) -> ReaderShortcut? {
            readerShortcut(characters: text, modifiers: flags[0] ? .command : [], readerIsKey: flags[1],
                           hasSheet: flags[2], nativeInput: flags[3], markedText: flags[4], webInput: flags[5])
        }
        XCTAssertEqual(key("j"), .next)
        XCTAssertEqual(key("k"), .previous)
        XCTAssertEqual(key("r"), .reload)
        XCTAssertEqual(key("m"), .toggleRead)
        XCTAssertEqual(key(";"), .openInBrowser)
        for text in ["J", "K", "R", "f", ""] { XCTAssertNil(key(text)) }
        for index in 0..<6 {
            var flags = [false, true, false, false, false, false]
            flags[index].toggle()
            XCTAssertNil(key("j", flags))
            XCTAssertNil(key(";", flags))
        }
    }
}
