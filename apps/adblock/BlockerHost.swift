import WebKit

@available(macOS 15.6, *)
@MainActor final class BlockerHost: NSObject, WKWebExtensionControllerDelegate, PageExtensions {
    static let identifier = UUID(uuidString: "A7C85741-E523-442B-B6FA-B15B34BC0897")!
    static let storeIdentifier = UUID(uuidString: "0742D4DB-7C75-42A2-9EAC-CBA3A8787EF8")!
    private static let registerScheme: Void = WKWebExtension.MatchPattern.registerCustomURLScheme("safari-web-extension")
    let controller: WKWebExtensionController
    private(set) var context: WKWebExtensionContext?
    private let window = BlockerWindow()
    let controllerIdentifier: UUID
    let extensionIdentifier: String

    init(identifier: UUID = BlockerHost.identifier, storeIdentifier: UUID = BlockerHost.storeIdentifier) {
        controllerIdentifier = identifier
        extensionIdentifier = identifier.uuidString
        _ = Self.registerScheme
        let configuration = WKWebExtensionController.Configuration(identifier: identifier)
        configuration.defaultWebsiteDataStore = WKWebsiteDataStore(forIdentifier: storeIdentifier)
        controller = WKWebExtensionController(configuration: configuration)
        super.init()
        controller.delegate = self
    }

    func configure(_ configuration: WKWebViewConfiguration, for url: URL) {
        configuration.webExtensionController = controller
    }

    func didOpen(_ page: WKWebView) {
        guard page.configuration.webExtensionController === controller,
              !window.items.contains(where: { $0.page === page }) else { return }
        let tab = BlockerTab(page: page, window: window)
        window.items.append(tab)
        controller.didOpenTab(tab)
    }

    func didClose(_ page: WKWebView) {
        guard let index = window.items.firstIndex(where: { $0.page === page }) else { return }
        controller.didCloseTab(window.items.remove(at: index), windowIsClosing: false)
    }

    func load(folder: URL, dataStore: WKWebsiteDataStore) async throws {
        try unload()
        let ext = try await WKWebExtension(resourceBaseURL: folder)
        try Task.checkCancellation()
        let context = WKWebExtensionContext(for: ext)
        context.baseURL = URL(string: "safari-web-extension://\(controllerIdentifier.uuidString.lowercased())/")!
        context.uniqueIdentifier = extensionIdentifier
        context.hasAccessToPrivateData = !dataStore.isPersistent
        let allowed: Set<String> = ["alarms", "declarativeNetRequest", "declarativeNetRequestWithHostAccess", "scripting", "storage", "unlimitedStorage"]
        for permission in ext.requestedPermissions {
            context.setPermissionStatus(allowed.contains(permission.rawValue) ? .grantedExplicitly : .deniedExplicitly, for: permission)
        }
        for pattern in ext.requestedPermissionMatchPatterns {
            context.setPermissionStatus(.grantedExplicitly, for: pattern)
        }
        try controller.load(context)
        self.context = context
    }

    func unload() throws {
        if let context { try controller.unload(context) }
        context = nil
    }

    func removeData() async throws {
        try unload()
        let types = WKWebExtensionController.allExtensionDataTypes
        let records = await controller.dataRecords(ofTypes: types)
        await controller.removeData(ofTypes: types, from: records)
        let store = controller.configuration.defaultWebsiteDataStore
        await store?.removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), modifiedSince: .distantPast)
        // WebKit has no public API for removing compiled declarative rules.
        var failed = store == nil
        if let folder = compiledRules {
            for attempt in 0..<5 {
                guard context == nil else { throw AdBlocker.Failure.removal }
                do {
                    if FileManager.default.fileExists(atPath: folder.path) { try FileManager.default.removeItem(at: folder) }
                    break
                } catch {
                    if attempt == 4 { failed = true; break }
                    try await Task.sleep(for: .milliseconds(100))
                }
            }
        }
        if failed { throw AdBlocker.Failure.removal }
    }

    // Only this app's folder: another copy of the app uses the same identifiers.
    var compiledRules: URL? {
        Bundle.main.bundleIdentifier.map {
            FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/WebKit").appendingPathComponent($0)
                .appendingPathComponent("WebExtensions").appendingPathComponent(controllerIdentifier.uuidString)
                .appendingPathComponent(extensionIdentifier)
        }
    }

    static func waitUntilSteady(rounds: Int, limit: Int, isBlocking: () async throws -> Bool) async throws -> Bool {
        var consecutive = 0
        var passed = false
        for _ in 0..<limit {
            try Task.checkCancellation()
            if try await isBlocking() { consecutive += 1 }
            else { consecutive = 0; passed = true }
            if consecutive == rounds { return passed }
        }
        throw AdBlocker.Failure.notRunning
    }

    func verify(dataStore: WKWebsiteDataStore) async throws -> Bool {
        try await Self.waitUntilSteady(rounds: 3, limit: 120) {
            try await self.isBlocking(dataStore: dataStore)
        }
    }

    func watch(dataStore: WKWebsiteDataStore) async throws -> Bool {
        for _ in 0..<12 {
            try Task.checkCancellation()
            if try await !isBlocking(dataStore: dataStore) { return true }
        }
        return false
    }

    private func isBlocking(dataStore: WKWebsiteDataStore) async throws -> Bool {
        // A new page each time: WebKit gives no rules to pages created while it compiles them again,
        // which happens several times while the extension sets itself up.
        let handler = BlockerCheck()
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = dataStore
        configure(configuration, for: URL(string: "noren-check://page/")!)
        configuration.setURLSchemeHandler(handler, forURLScheme: "noren-check")
        let page = WKWebView(frame: .zero, configuration: configuration)
        didOpen(page)
        defer { page.stopLoading(); didClose(page) }
        page.load(URLRequest(url: URL(string: "noren-check://page/?\(UUID())")!))
        // A busy Mac may answer late, which must not look like a request that got through.
        for _ in 0..<5 where !handler.received.contains("page/plain.js") { try await Task.sleep(for: .seconds(1)) }
        return handler.received.contains("page/plain.js") && handler.received.count < 4
    }

    func webExtensionController(_ controller: WKWebExtensionController, openWindowsFor context: WKWebExtensionContext) -> [any WKWebExtensionWindow] { [window] }
    func webExtensionController(_ controller: WKWebExtensionController, focusedWindowFor context: WKWebExtensionContext) -> (any WKWebExtensionWindow)? { window }
}

@available(macOS 15.6, *)
@MainActor private final class BlockerWindow: NSObject, WKWebExtensionWindow {
    var items: [BlockerTab] = []
    func tabs(for context: WKWebExtensionContext) -> [any WKWebExtensionTab] { items }
    func activeTab(for context: WKWebExtensionContext) -> (any WKWebExtensionTab)? { items.last { $0.page?.window != nil } }
}

@available(macOS 15.6, *)
@MainActor private final class BlockerTab: NSObject, WKWebExtensionTab {
    weak var page: WKWebView?
    weak var owner: BlockerWindow?
    init(page: WKWebView, window: BlockerWindow) { self.page = page; owner = window }
    func webView(for context: WKWebExtensionContext) -> WKWebView? { page }
    func window(for context: WKWebExtensionContext) -> (any WKWebExtensionWindow)? { owner }
    func url(for context: WKWebExtensionContext) -> URL? { page?.url }
}

@MainActor private final class BlockerCheck: NSObject, WKURLSchemeHandler {
    var received: Set<String> = []
    func webView(_ webView: WKWebView, start task: any WKURLSchemeTask) {
        let url = task.request.url!
        let isPage = url.path == "/"
        if !isPage { received.insert((url.host ?? "") + url.path) }
        let body = isPage ? "<script src='noren-check://securepubads.g.doubleclick.net/noren.js?\(url.query ?? "")'></script><script src='noren-check://pagead2.googlesyndication.com/noren.js?\(url.query ?? "")'></script><script src='noren-check://static.criteo.net/noren.js?\(url.query ?? "")'></script><script src='noren-check://page/plain.js?\(url.query ?? "")'></script>" : "void 0;"
        task.didReceive(URLResponse(url: url, mimeType: isPage ? "text/html" : "text/javascript", expectedContentLength: body.utf8.count, textEncodingName: "utf-8"))
        task.didReceive(Data(body.utf8))
        task.didFinish()
    }
    func webView(_ webView: WKWebView, stop task: any WKURLSchemeTask) {}
}
