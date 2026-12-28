import Foundation
import XCTest

final class BrowserErrorMessageTests: XCTestCase {
    func testNetworkErrors() {
        let cases: [(Int, String)] = [
            (NSURLErrorNotConnectedToInternet, "インターネットにつながっていません"),
            (NSURLErrorCannotFindHost, "サーバーが見つかりません"),
            (NSURLErrorDNSLookupFailed, "サーバーが見つかりません"),
            (NSURLErrorCannotConnectToHost, "サーバーにつながりません"),
            (NSURLErrorNetworkConnectionLost, "サーバーにつながりません"),
            (NSURLErrorTimedOut, "時間内に応答がありませんでした"),
            (NSURLErrorSecureConnectionFailed, "安全な接続ができませんでした"),
            (NSURLErrorServerCertificateHasBadDate, "安全な接続ができませんでした"),
            (NSURLErrorServerCertificateUntrusted, "安全な接続ができませんでした"),
            (NSURLErrorServerCertificateHasUnknownRoot, "安全な接続ができませんでした"),
            (NSURLErrorServerCertificateNotYetValid, "安全な接続ができませんでした")
        ]
        for (code, message) in cases {
            XCTAssertEqual(browserErrorMessage(domain: NSURLErrorDomain, code: code), message)
        }
    }

    func testFallbackIncludesDomainAndCode() {
        XCTAssertEqual(browserErrorMessage(domain: NSURLErrorDomain, code: NSURLErrorBadURL),
                       "ページを開けませんでした (NSURLErrorDomain -1000)")
        XCTAssertEqual(browserErrorMessage(domain: "WebKitErrorDomain", code: 101),
                       "ページを開けませんでした (WebKitErrorDomain 101)")
        XCTAssertEqual(browserErrorMessage(domain: "OtherDomain", code: NSURLErrorTimedOut),
                       "ページを開けませんでした (OtherDomain -1001)")
    }
}
