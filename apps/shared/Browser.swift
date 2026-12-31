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
    private(set) var hasCommitted = false
    private(set) var isPainted = false
    @ObservationIgnored var onDisplay: (() -> Void)?
    @ObservationIgnored private var hasContent = false
    @ObservationIgnored private var paintWait: Task<Void, Never>?
    private var articleResponseIsReadable = true
    private(set) var canGoBack = false
    private(set) var canGoForward = false
    var message: String?
    @ObservationIgnored private var observations: [NSKeyValueObservation] = []
    private let dataStore: WKWebsiteDataStore
    private let extensions: (any PageExtensions)?
    private var isAhead = false
    private var needsReload = false
    @ObservationIgnored private var inputTrackers: [ObjectIdentifier: WebInputFocus] = [:]
    var isEditing: Bool { !isAhead && (pages.last.flatMap { inputTrackers[ObjectIdentifier($0)] }?.isEditing ?? false) }

    init(dataStore: WKWebsiteDataStore, createsPage: Bool = true, extensions: (any PageExtensions)? = nil) {
        self.dataStore = dataStore
        self.extensions = extensions
        super.init()
        if createsPage { makePage() }
    }

    private func makePage(size: CGSize = .zero, for url: URL = URL(string: "about:blank")!) {
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = dataStore
        extensions?.configure(configuration, for: url)
        let tracker = WebInputFocus()
        tracker.install(on: configuration.userContentController)
        let paint = FirstPaint()
        paint.onContent = { [weak self] page in
            guard let self, page === self.pages.first, !self.isAhead else { return }
            self.hasContent = true
            self.reportDisplay()
        }
        paint.onPaint = { [weak self] page in
            guard let self, page === self.pages.first, !self.isAhead else { return }
            self.hasContent = true
            self.isPainted = true
            self.paintWait?.cancel()
            self.reportDisplay()
        }
        paint.install(on: configuration.userContentController)
        let page = WKWebView(frame: CGRect(origin: .zero, size: size), configuration: configuration)
        inputTrackers[ObjectIdentifier(page)] = tracker
        append(page)
        if isAhead { page.setAllMediaPlaybackSuspended(true) }
    }

    func openArticle(_ url: URL) {
        discardPages()
        makePage(for: url)
        load(url)
        refresh()
    }

    func openAhead(_ url: URL, size: CGSize) {
        discardPages()
        isAhead = true
        makePage(size: size, for: url)
        load(url)
    }

    func display() {
        isAhead = false
        if hasCommitted { waitForPaint() }
        for page in pages { page.setAllMediaPlaybackSuspended(false) }
        if needsReload { needsReload = false; reload() }
    }

    func discardPages() {
        paintWait?.cancel()
        paintWait = nil
        hasCommitted = false
        isPainted = false
        hasContent = false
        isAhead = false
        needsReload = false
        isShowingArticle = false
        articleResponseIsReadable = true
        for page in pages { page.stopLoading(); extensions?.didClose(page) }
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
        page.allowsBackForwardNavigationGestures = true
        page.navigationDelegate = self
        page.uiDelegate = self
        pages.append(page)
        extensions?.didOpen(page)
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
    func scrollPage(down: Bool) async { await pages.last?.scrollPage(down: down) }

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
        guard !isAhead else { return nil }
        guard navigationAction.request.url?.scheme?.lowercased() != "safari-web-extension" else {
            message = "この URL は開けません"
            return nil
        }
        configuration.userContentController = WKUserContentController()
        let tracker = WebInputFocus()
        tracker.install(on: configuration.userContentController)
        let page = SwipeBackPage(frame: .zero, configuration: configuration)
        page.onSwipeBack = { [weak self, weak page] in
            guard let self, let page, page === self.pages.last else { return }
            self.webViewDidClose(page)
        }
        inputTrackers[ObjectIdentifier(page)] = tracker
        append(page)
        return page
    }

    func webViewDidClose(_ webView: WKWebView) {
        guard webView !== pages.first, let index = pages.firstIndex(of: webView) else { return }
        pages.remove(at: index)
        extensions?.didClose(webView)
        inputTrackers.removeValue(forKey: ObjectIdentifier(webView))
        pages.last.flatMap { inputTrackers[ObjectIdentifier($0)] }?.reset()
        observeTopPage()
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard let scheme = navigationAction.request.url?.scheme?.lowercased(),
              ["http", "https", "about", "blob", "data"].contains(scheme)
                || (scheme == "safari-web-extension" && navigationAction.targetFrame?.isMainFrame == false) else {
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
            let response = navigationResponse.response
            let status = (response as? HTTPURLResponse)?.statusCode ?? 200
            // A 5xx page is an outage notice; the article itself may open later, so it must stay unread.
            articleResponseIsReadable = !(500...599).contains(status) && response.expectedContentLength != 0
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
        if webView === pages.first { articleResponseIsReadable = true }
        inputTrackers[ObjectIdentifier(webView)]?.reset()
        if webView === pages.last { message = nil }
    }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        show(error, in: webView)
    }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        show(error, in: webView)
    }
    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        if webView === pages.first {
            hasContent = false
            isShowingArticle = articleResponseIsReadable
            hasCommitted = true
            if !isAhead { waitForPaint() }
        }
    }
    private func waitForPaint() {
        guard !isPainted, paintWait == nil else { return }
        paintWait = Task { @MainActor [weak self] in
            do { try await Task.sleep(for: .seconds(1)) } catch { return }
            guard let self, !Task.isCancelled else { return }
            self.isPainted = true
            // The fallback can uncover a white page still waiting for CSS.
            self.reportDisplay()
        }
    }
    private func reportDisplay() {
        if !isAhead && isPainted && hasContent && isShowingArticle { onDisplay?() }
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
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        if isAhead { needsReload = true } else { webView.reload() }
    }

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
