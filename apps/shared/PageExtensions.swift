import WebKit

@MainActor protocol PageExtensions: AnyObject {
    func configure(_ configuration: WKWebViewConfiguration, for url: URL)
    func didOpen(_ page: WKWebView)
    func didClose(_ page: WKWebView)
}
