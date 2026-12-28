import Foundation

func browserErrorMessage(domain: String, code: Int) -> String {
    if domain == NSURLErrorDomain {
        switch code {
        case NSURLErrorNotConnectedToInternet:
            return "インターネットにつながっていません"
        case NSURLErrorCannotFindHost, NSURLErrorDNSLookupFailed:
            return "サーバーが見つかりません"
        case NSURLErrorCannotConnectToHost, NSURLErrorNetworkConnectionLost:
            return "サーバーにつながりません"
        case NSURLErrorTimedOut:
            return "時間内に応答がありませんでした"
        case NSURLErrorSecureConnectionFailed, NSURLErrorServerCertificateHasBadDate,
             NSURLErrorServerCertificateUntrusted, NSURLErrorServerCertificateHasUnknownRoot,
             NSURLErrorServerCertificateNotYetValid:
            return "安全な接続ができませんでした"
        default:
            break
        }
    }
    return "ページを開けませんでした (\(domain) \(code))"
}
