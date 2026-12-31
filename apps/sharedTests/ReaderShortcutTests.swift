import XCTest

final class ReaderShortcutTests: XCTestCase {
    func testKeysAndGuards() {
        func key(_ text: String, _ flags: [Bool] = [false, true, false, false, false, false]) -> ReaderShortcut? {
            readerShortcut(characters: text, hasModifiers: flags[0], readerIsKey: flags[1],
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
