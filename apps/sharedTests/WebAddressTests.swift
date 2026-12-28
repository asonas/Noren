import XCTest

final class WebAddressTests: XCTestCase {
    func testAddresses() {
        let cases = [
            " note.com/hello \n": "https://note.com/hello",
            "127.0.0.1:8080/x": "http://127.0.0.1:8080/x",
            "localhost:3000": "http://localhost:3000",
            "example.com:8080/x": "https://example.com:8080/x",
            "https://localhost:3000": "https://localhost:3000",
            "http://note.com/": "http://note.com/"
        ]
        for (input, expected) in cases {
            XCTAssertEqual(webAddress(input)?.absoluteString, expected, input)
        }
    }

    func testInvalidAddresses() {
        for input in ["", " \n", "https:///", "https://", "file:///tmp/a", "about:blank",
                      "javascript:alert(1)", "note.com/a b", "https://a\nb", "ftp://note.com", "localhost:99999"] {
            XCTAssertNil(webAddress(input), input)
        }
    }
}
