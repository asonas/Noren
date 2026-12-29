import AppKit
import Observation
import WebKit

@MainActor @Observable
final class Browser: NSObject, WKNavigationDelegate, WKUIDelegate {
    private(set) var pages: [WKWebView] = []
    private(set) var url: URL?
    private(set) var title: String = ""
    private(set) var isLoading = false
    private(set) var isShowingArticle = false
    private var articleStatus: Int?
    private(set) var canGoBack = false
    private(set) var canGoForward = false
    var message: String?
    @ObservationIgnored private var observations: [NSKeyValueObservation] = []
    private let dataStore: WKWebsiteDataStore
    @ObservationIgnored private var inputTrackers: [ObjectIdentifier: WebInputFocus] = [:]
    var isEditing: Bool { pages.last.flatMap { inputTrackers[ObjectIdentifier($0)] }?.isEditing ?? false }

    init(dataStore: WKWebsiteDataStore) {
        self.dataStore = dataStore
        super.init()
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = dataStore
        let tracker = WebInputFocus()
        tracker.install(on: configuration.userContentController)
        let page = WKWebView(frame: .zero, configuration: configuration)
        inputTrackers[ObjectIdentifier(page)] = tracker
        append(page)
    }

    func openArticle(_ url: URL) {
        discardPages()
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = dataStore
        let tracker = WebInputFocus()
        tracker.install(on: configuration.userContentController)
        let page = WKWebView(frame: .zero, configuration: configuration)
        inputTrackers[ObjectIdentifier(page)] = tracker
        append(page)
        load(url)
    }

    func discardPages() {
        isShowingArticle = false
        articleStatus = nil
        for page in pages { page.stopLoading() }
        observations.removeAll()
        pages.removeAll()
        inputTrackers.removeAll()
        url = nil
        title = ""
        message = nil
        isLoading = false
        canGoBack = false
        canGoForward = false
    }

    private func append(_ page: WKWebView) {
        page.navigationDelegate = self
        page.uiDelegate = self
        pages.append(page)
        observeTopPage()
    }

    private func observeTopPage() {
        observations.removeAll()
        guard let page = pages.last else { return }
        observations = [observe(page, \.url), observe(page, \.title), observe(page, \.isLoading),
                        observe(page, \.canGoBack), observe(page, \.canGoForward)]
        refresh()
    }

    private func observe<Value>(_ page: WKWebView, _ key: KeyPath<WKWebView, Value>) -> NSKeyValueObservation {
        page.observe(key) { [weak self] _, _ in
            Task { @MainActor in self?.refresh() }
        }
    }

    private func refresh() {
        guard let page = pages.last else { return }
        url = page.url
        title = page.title ?? ""
        isLoading = page.isLoading
        canGoBack = page.canGoBack || pages.count > 1
        canGoForward = page.canGoForward
    }

    func load(_ url: URL) { pages.last?.load(URLRequest(url: url)) }
    func goBack() {
        guard let page = pages.last else { return }
        if page.canGoBack { page.goBack() } else { webViewDidClose(page) }
    }
    func goForward() { pages.last?.goForward() }
    func reload() { pages.last?.reload() }

    func clearSiteData(for host: String) async -> [String] {
        let types = WKWebsiteDataStore.allWebsiteDataTypes()
        let records = await dataStore.dataRecords(ofTypes: types).filter {
            $0.displayName == host || host.hasSuffix("." + $0.displayName)
        }
        await dataStore.removeData(ofTypes: types, for: records)
        return records.map(\.displayName)
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for navigationAction: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        configuration.userContentController = WKUserContentController()
        let tracker = WebInputFocus()
        tracker.install(on: configuration.userContentController)
        let page = WKWebView(frame: .zero, configuration: configuration)
        inputTrackers[ObjectIdentifier(page)] = tracker
        append(page)
        return page
    }

    func webViewDidClose(_ webView: WKWebView) {
        guard webView !== pages.first, let index = pages.firstIndex(of: webView) else { return }
        pages.remove(at: index)
        inputTrackers.removeValue(forKey: ObjectIdentifier(webView))
        pages.last.flatMap { inputTrackers[ObjectIdentifier($0)] }?.reset()
        observeTopPage()
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard let scheme = navigationAction.request.url?.scheme?.lowercased(),
              ["http", "https", "about", "blob", "data"].contains(scheme) else {
            message = "この URL は開けません"
            return .cancel
        }
        if navigationAction.shouldPerformDownload {
            message = "このファイルは表示できません"
            return .cancel
        }
        return .allow
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationResponse: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        if webView === pages.first, navigationResponse.isForMainFrame {
            articleStatus = (navigationResponse.response as? HTTPURLResponse)?.statusCode
        }
        let disposition = (navigationResponse.response as? HTTPURLResponse)?
            .value(forHTTPHeaderField: "Content-Disposition")?
            .split(separator: ";").first?.trimmingCharacters(in: .whitespaces).lowercased()
        guard navigationResponse.canShowMIMEType, disposition != "attachment" else {
            message = "このファイルは表示できません"
            return .cancel
        }
        return .allow
    }

    func webView(_ webView: WKWebView, didStartProvisionalNavigation navigation: WKNavigation!) {
        if webView === pages.first { articleStatus = nil }
        inputTrackers[ObjectIdentifier(webView)]?.reset()
        if webView === pages.last { message = nil }
    }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        show(error, in: webView)
    }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        if webView === pages.first, !ignored(error) { isShowingArticle = false }
        show(error, in: webView)
    }
    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        if webView === pages.first { isShowingArticle = (articleStatus ?? 200) < 400 }
    }
    private func ignored(_ error: Error) -> Bool {
        let error = error as NSError
        return (error.domain == NSURLErrorDomain && error.code == NSURLErrorCancelled)
            || (error.domain == "WebKitErrorDomain" && error.code == 102)
    }
    private func show(_ error: Error, in page: WKWebView) {
        let error = error as NSError
        guard page === pages.last, !ignored(error) else { return }
        message = browserErrorMessage(domain: error.domain, code: error.code)
    }
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) { webView.reload() }

    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping @MainActor () -> Void) {
        guard let window = webView.window else { completionHandler(); return }
        let alert = NSAlert()
        alert.messageText = frame.request.url?.host ?? "このページ"
        alert.informativeText = message
        alert.addButton(withTitle: "OK")
        alert.beginSheetModal(for: window) { _ in completionHandler() }
    }
    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String,
                 initiatedByFrame frame: WKFrameInfo, completionHandler: @escaping @MainActor (Bool) -> Void) {
        guard let window = webView.window else { completionHandler(false); return }
        let alert = NSAlert()
        alert.messageText = frame.request.url?.host ?? "このページ"
        alert.informativeText = message
        alert.addButton(withTitle: "OK")
        alert.addButton(withTitle: "キャンセル")
        alert.beginSheetModal(for: window) { completionHandler($0 == .alertFirstButtonReturn) }
    }
}
