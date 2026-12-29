import WebKit
import XCTest

@MainActor final class AdBlockerTests: XCTestCase {
    func testWaitUntilSteadyResetsAfterPassing() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        let results = [true, false, false, true, true, false, true, true, true]
        var calls = 0
        let passed = try await BlockerHost.waitUntilSteady(rounds: 3, limit: 120) {
            defer { calls += 1 }
            return results[calls]
        }
        XCTAssertTrue(passed)
        XCTAssertEqual(calls, 9)
    }

    func testWaitUntilSteadyAlreadyBlocking() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        var calls = 0
        let passed = try await BlockerHost.waitUntilSteady(rounds: 3, limit: 120) {
            calls += 1
            return true
        }
        XCTAssertFalse(passed)
        XCTAssertEqual(calls, 3)
    }

    func testWaitUntilSteadyStopsAtLimit() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        var calls = 0
        do {
            _ = try await BlockerHost.waitUntilSteady(rounds: 3, limit: 8) {
                calls += 1
                return calls % 3 != 0
            }
            XCTFail("Expected notRunning")
        } catch {
            XCTAssertEqual(error as? AdBlocker.Failure, .notRunning)
        }
        XCTAssertEqual(calls, 8)
    }

    func testExtensionAndFirstPaintRunTogetherAfterPromotion() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        let folder = try extensionFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let server = try await LocalPages.start(["/1": .init(), "/2": .init()])
        defer { server.stop() }
        let host = BlockerHost()
        let store = WKWebsiteDataStore.nonPersistent()
        try await host.load(folder: folder, dataStore: store)
        defer { try? host.unload() }
        let pages = ArticlePages(dataStore: store, openDelay: .zero,
                                 settleCheck: .milliseconds(10), extensions: host)
        defer { pages.browser.discardPages(); pages.reopenAhead() }
        let second = ArticlePages.Target(id: 2, url: server.url("/2"))
        await pages.show(.init(id: 1, url: server.url("/1")), next: [second])
        try await wait { pages.ahead.first?.browser.isShowingArticle == true && pages.ahead.first?.browser.isLoading == false }
        let ahead = try XCTUnwrap(pages.ahead.first?.browser.pages.first)
        let marker = try await ahead.evaluateJavaScript("document.documentElement.dataset.norenExtension") as? String
        XCTAssertEqual(marker, "yes")
        XCTAssertFalse(pages.ahead[0].browser.isPainted)
        let window = VisibleWindow(contentRect: NSRect(x: 0, y: 0, width: 400, height: 300),
                                   styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        defer { window.close() }
        window.orderFrontRegardless()
        let clock = ContinuousClock()
        let start = clock.now
        await pages.show(second, next: [])
        XCTAssertTrue(pages.browser.pages.first === ahead)
        XCTAssertFalse(pages.browser.isPainted)
        window.contentView = ahead
        try await wait { pages.browser.isPainted || start.duration(to: clock.now) >= .milliseconds(800) }
        XCTAssertTrue(pages.browser.isPainted)
        XCTAssertLessThan(start.duration(to: clock.now), .milliseconds(800))
    }

    func testRemoveCompiledRulesAndReload() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        let folder = try extensionFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let identifier = UUID()
        let storeIdentifier = UUID()
        addTeardownBlock {
            try await WKWebsiteDataStore.remove(forIdentifier: storeIdentifier)
            let root = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/WebKit")
            if let bundles = try? FileManager.default.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) {
                for bundle in bundles {
                    let folder = bundle.appendingPathComponent("WebExtensions").appendingPathComponent(identifier.uuidString)
                    if FileManager.default.fileExists(atPath: folder.path) { try FileManager.default.removeItem(at: folder) }
                }
            }
        }
        let host = BlockerHost(identifier: identifier, storeIdentifier: storeIdentifier)
        let store = WKWebsiteDataStore.nonPersistent()
        let server = try await LocalPages.start([
            "/": .init(body: "<script src='/ad.js'></script>article"),
            "/ad.js": .init(body: "window.adLoaded = true", contentType: "text/javascript")])
        defer { server.stop() }
        let browser = Browser(dataStore: store, createsPage: false, extensions: host)
        defer { browser.discardPages(); try? host.unload() }
        for _ in 0..<2 {
            try await host.load(folder: folder, dataStore: store)
            var blocked = false
            for _ in 0..<120 {
                browser.openArticle(server.url("/"))
                try await wait { browser.isShowingArticle && !browser.isLoading }
                blocked = try await browser.pages[0].evaluateJavaScript("window.adLoaded !== true") as? Bool == true
                if blocked { break }
                try await Task.sleep(for: .milliseconds(100))
            }
            XCTAssertTrue(blocked)
            let rules = try XCTUnwrap(host.compiledRules).path
            XCTAssertTrue(FileManager.default.fileExists(atPath: rules))
            browser.discardPages()
            try await host.removeData()
            XCTAssertFalse(FileManager.default.fileExists(atPath: rules))
        }
        await host.controller.configuration.defaultWebsiteDataStore?.removeData(
            ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), modifiedSince: .distantPast)
    }
    private func extensionFolder() throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let manifest = #"""
        {"manifest_version":3,"name":"Noren test","version":"1.0",
         "permissions":["declarativeNetRequest","scripting","cookies","nativeMessaging"],
         "host_permissions":["<all_urls>"],
         "content_scripts":[{"matches":["<all_urls>"],"js":["content.js"]}],
         "declarative_net_request":{"rule_resources":[{"id":"test","enabled":true,"path":"rules.json"}]}}
        """#
        let rules = #"""
        [{"id":1,"priority":1,"action":{"type":"block"},"condition":{"urlFilter":"/ad.js","resourceTypes":["script"]}},
         {"id":2,"priority":1,"action":{"type":"block"},"condition":{"urlFilter":"||doubleclick.net","resourceTypes":["script"]}}]
        """#
        try Data(manifest.utf8).write(to: folder.appendingPathComponent("manifest.json"))
        try Data(rules.utf8).write(to: folder.appendingPathComponent("rules.json"))
        try Data("document.documentElement.dataset.norenExtension = 'yes';".utf8).write(to: folder.appendingPathComponent("content.js"))
        return folder
    }

    private func wait(_ condition: () -> Bool) async throws {
        let deadline = Date().addingTimeInterval(15)
        while !condition(), Date() < deadline { try await Task.sleep(for: .milliseconds(30)) }
        XCTAssertTrue(condition())
    }

    func testBlockingAheadPromotionAndToggle() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        let folder = try extensionFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let html = "<html><script src='/ad.js'></script><script src='/plain.js'></script><body>article</body></html>"
        let server = try await LocalPages.start([
            "/1": .init(body: html), "/2": .init(body: html), "/3": .init(body: html),
            "/ad.js": .init(body: "window.adLoaded = true", contentType: "text/javascript"),
            "/plain.js": .init(body: "window.plainLoaded = true", contentType: "text/javascript")])
        defer { server.stop() }
        let host = BlockerHost()
        let store = WKWebsiteDataStore.nonPersistent()
        try await host.load(folder: folder, dataStore: store)
        defer { try? host.unload() }
        let pages = ArticlePages(dataStore: store, openDelay: .zero, settleCheck: .milliseconds(30), extensions: host)
        defer { pages.browser.discardPages(); pages.reopenAhead() }
        // A page round trip waits for WebKit's asynchronous rule compilation without an external request.
        let warmup = Browser(dataStore: store, createsPage: false, extensions: host)
        defer { warmup.discardPages() }
        let deadline = Date().addingTimeInterval(30)
        repeat {
            warmup.openArticle(server.url("/1"))
            try await wait { warmup.isShowingArticle && !warmup.isLoading }
            if try await warmup.pages[0].evaluateJavaScript("window.adLoaded !== true") as? Bool == true { break }
            try await Task.sleep(for: .milliseconds(200))
        } while Date() < deadline
        let before = server.paths.filter { $0 == "/ad.js" }.count
        let first = ArticlePages.Target(id: 1, url: server.url("/1"))
        let second = ArticlePages.Target(id: 2, url: server.url("/2"))
        await pages.show(first, next: [second])
        try await wait { pages.ahead.first?.browser.isShowingArticle == true && pages.ahead.first?.browser.isLoading == false }
        XCTAssertEqual(server.paths.filter { $0 == "/ad.js" }.count, before)
        let current = pages.browser.pages.first
        let previousAhead = pages.ahead.first?.browser.pages.first
        pages.reopenAhead()
        await pages.show(first, next: [second])
        XCTAssertTrue(pages.browser.pages.first === current)
        XCTAssertFalse(pages.ahead.first?.browser.pages.first === previousAhead)
        try await wait { pages.ahead.first?.browser.isShowingArticle == true && pages.ahead.first?.browser.isLoading == false }
        let ahead = try XCTUnwrap(pages.ahead.first?.browser.pages.first)
        let marker = try await ahead.evaluateJavaScript("document.documentElement.dataset.norenExtension") as? String
        XCTAssertEqual(marker, "yes")
        XCTAssertEqual(server.paths.filter { $0 == "/ad.js" }.count, before)
        let loads = server.paths.filter { $0 == "/2" }.count
        await pages.show(second, next: [])
        XCTAssertTrue(pages.browser.pages.first === ahead)
        XCTAssertEqual(server.paths.filter { $0 == "/2" }.count, loads)
        try host.unload()
        pages.browser.openArticle(server.url("/3"))
        try await wait { server.paths.filter { $0 == "/ad.js" }.count > before }
        try await host.load(folder: folder, dataStore: store)
        let offCount = server.paths.filter { $0 == "/ad.js" }.count
        try await Task.sleep(for: .seconds(1))
        pages.browser.openArticle(server.url("/1"))
        try await wait { pages.browser.isShowingArticle && !pages.browser.isLoading }
        XCTAssertEqual(server.paths.filter { $0 == "/ad.js" }.count, offCount)
        let context = try XCTUnwrap(host.context)
        XCTAssertEqual(context.permissionStatus(for: WKWebExtension.Permission(rawValue: "cookies")), .deniedExplicitly)
        XCTAssertEqual(context.permissionStatus(for: WKWebExtension.Permission(rawValue: "nativeMessaging")), .deniedExplicitly)
    }

    func testExceptionsAndExtensionMainFrameNavigation() async throws {
        guard #available(macOS 15.6, *) else { throw XCTSkip("Requires macOS 15.6") }
        let folder = try extensionFolder()
        defer { try? FileManager.default.removeItem(at: folder) }
        let server = try await LocalPages.start([
            "/": .init(body: "<script src='/ad.js'></script>article"),
            "/ad.js": .init(body: "void 0", contentType: "text/javascript")])
        defer { server.stop() }
        let suite = "Noren.AdBlockerTests.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        defaults.set(["127.0.0.1"], forKey: "adBlockExceptions")
        let store = WKWebsiteDataStore.nonPersistent()
        let blocker = AdBlocker(defaults: defaults, folder: folder.appendingPathComponent("packages"), dataStore: store)
        let configuration = WKWebViewConfiguration()
        blocker.configure(configuration, for: URL(string: "http://localhost/")!)
        let controller = try XCTUnwrap(configuration.webExtensionController)
        let ext = try await WKWebExtension(resourceBaseURL: folder)
        let context = WKWebExtensionContext(for: ext)
        context.baseURL = URL(string: "safari-web-extension://noren-test/")!
        context.hasAccessToPrivateData = true
        context.setPermissionStatus(.grantedExplicitly, for: WKWebExtension.Permission(rawValue: "declarativeNetRequest"))
        for pattern in ext.requestedPermissionMatchPatterns { context.setPermissionStatus(.grantedExplicitly, for: pattern) }
        try controller.load(context)
        defer { try? controller.unload(context) }
        let browser = Browser(dataStore: store, createsPage: false, extensions: blocker)
        defer { browser.discardPages() }
        browser.openArticle(server.url("/"))
        try await wait { server.paths.contains("/ad.js") && !browser.isLoading }
        XCTAssertNil(browser.pages[0].configuration.webExtensionController)
        blocker.toggleException("127.0.0.1")
        let protected = Browser(dataStore: store, createsPage: false, extensions: blocker)
        defer { protected.discardPages() }
        protected.openArticle(server.url("/"))
        try await wait { protected.isShowingArticle && !protected.isLoading }
        let previous = protected.url
        protected.load(context.baseURL)
        try await wait { protected.message == "この URL は開けません" }
        XCTAssertEqual(protected.url, previous)
    }
}
