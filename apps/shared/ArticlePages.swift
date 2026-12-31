import Observation
import WebKit

@MainActor @Observable
final class ArticlePages {
    // Ad-heavy pages use 160 to 450 MB each.
    static let aheadCount = 2

    struct Target: Equatable {
        let id: Int
        let url: URL
    }

    private(set) var browser: Browser
    private(set) var openedID: Int?
    private(set) var previous: WKWebView?
    private var savedBackdrop: NSColor?
    var backdrop: NSColor? {
        browser.isPainted ? browser.pages.last?.underPageBackgroundColor : savedBackdrop
    }
    @ObservationIgnored private var previousWait: Task<Void, Never>?
    @ObservationIgnored private(set) var ahead: [(target: Target, browser: Browser)] = []
    @ObservationIgnored private var memoryPressure: (any DispatchSourceMemoryPressure)?
    private(set) var aheadLimit = aheadCount
    private(set) var aheadRevision = 0
    private let dataStore: WKWebsiteDataStore
    private let extensions: (any PageExtensions)?
    private let onDisplay: (@MainActor (Int) -> Void)?
    private let openDelay: Duration
    private let previousDelay: Duration
    private let settleCheck: Duration
    private let settleLimit: Duration
    private var lastSize: CGSize = .zero

    init(dataStore: WKWebsiteDataStore, openDelay: Duration = .milliseconds(200),
         previousDelay: Duration = .milliseconds(300),
         settleCheck: Duration = .milliseconds(500), settleLimit: Duration = .seconds(10),
         extensions: (any PageExtensions)? = nil, onDisplay: (@MainActor (Int) -> Void)? = nil) {
        self.dataStore = dataStore
        self.extensions = extensions
        self.onDisplay = onDisplay
        self.openDelay = openDelay
        self.previousDelay = previousDelay
        self.settleCheck = settleCheck
        self.settleLimit = settleLimit
        browser = Browser(dataStore: dataStore, createsPage: false, extensions: extensions)
        reportDisplay(from: browser)
        let source = DispatchSource.makeMemoryPressureSource(eventMask: [.normal, .warning, .critical], queue: .main)
        source.setEventHandler { [weak self, weak source] in
            guard let event = source?.data else { return }
            MainActor.assumeIsolated { self?.memoryPressureChanged(event) }
        }
        source.resume()
        memoryPressure = source
    }

    deinit { memoryPressure?.cancel() }

    func pageURL(for article: Target?) -> URL? {
        guard let article else { return nil }
        // Follow in-page navigation; use the article URL after a failed load or while the previous article is still open.
        let url = openedID == article.id ? browser.url ?? article.url : article.url
        return isWebPageURL(url) ? url : nil
    }

    func memoryPressureChanged(_ event: DispatchSource.MemoryPressureEvent) {
        if event.contains(.critical) {
            aheadLimit = 0
        } else if event.contains(.warning) {
            aheadLimit = max(0, ahead.count - 1)
        } else if event.contains(.normal) {
            aheadLimit = Self.aheadCount
        }
        for page in ahead.dropFirst(aheadLimit) { page.browser.discardPages() }
        ahead = Array(ahead.prefix(aheadLimit))
    }

    func show(_ target: Target?, next: [Target]) async {
        guard !Task.isCancelled else { return }
        let revision = aheadRevision
        let next = Array(next.filter { $0 != target }.prefix(aheadLimit))
        rememberSize()
        if target == nil { savedBackdrop = nil }
        for page in ahead where page.target != target && !next.contains(page.target) {
            page.browser.discardPages()
        }
        ahead.removeAll { $0.target != target && !next.contains($0.target) }
        if target?.id != openedID {
            if target != nil, browser.isPainted {
                savedBackdrop = browser.pages.last?.underPageBackgroundColor
            }
            previousWait?.cancel()
            if let page = ahead.first(where: { $0.target == target }), page.browser.hasCommitted {
                if browser.isPainted { previous = browser.pages.last }
                previousWait = Task { @MainActor [weak self] in
                    guard let self else { return }
                    do { try await Task.sleep(for: self.previousDelay) } catch { return }
                    guard !Task.isCancelled else { return }
                    self.previous = nil
                }
            } else {
                previous = nil
            }
            openedID = nil
            browser.discardPages()
            if let target {
                if let index = ahead.firstIndex(where: { $0.target == target }) {
                    browser = ahead.remove(at: index).browser
                    browser.display()
                } else {
                    do { try await Task.sleep(for: openDelay) } catch { return }
                    guard !Task.isCancelled else { return }
                    browser.openArticle(target.url)
                }
                openedID = target.id
            }
        }
        ahead = next.compactMap { target in ahead.first { $0.target == target } }
        for (index, target) in next.enumerated() {
            guard await settle(index: index, isLoading: {
                (index == 0 && self.browser.isLoading) || self.ahead.contains { $0.browser.isLoading }
            }), revision == aheadRevision else { return }
            if ahead.contains(where: { $0.target == target }) { continue }
            rememberSize()
            let page = Browser(dataStore: dataStore, createsPage: false, extensions: extensions)
            reportDisplay(from: page)
            page.openAhead(target.url, size: lastSize)
            ahead.append((target, page))
            ahead.sort { next.firstIndex(of: $0.target)! < next.firstIndex(of: $1.target)! }
        }
    }

    private func reportDisplay(from page: Browser) {
        page.onDisplay = { [weak self, weak page] in
            guard let self, let page, page === self.browser, let id = self.openedID else { return }
            self.onDisplay?(id)
        }
    }

    private func settle(index: Int, isLoading: () -> Bool) async -> Bool {
        let clock = ContinuousClock()
        let deadline = clock.now.advanced(by: settleLimit)
        repeat {
            do { try await Task.sleep(for: settleCheck) } catch { return false }
            guard !Task.isCancelled, index < aheadLimit else { return false }
        } while isLoading() && clock.now < deadline
        return true
    }

    private func rememberSize() {
        if let size = browser.pages.last?.frame.size, size.width > 0, size.height > 0 { lastSize = size }
    }

    // Loads the page on screen again as a new page, so that it gets the current extensions.
    func reopen() {
        guard openedID != nil, let url = browser.url else { return }
        if browser.isPainted { savedBackdrop = browser.pages.last?.underPageBackgroundColor }
        previousWait?.cancel()
        previous = nil
        browser.openArticle(url)
        reopenAhead()
    }

    // Lets go of every page at once, because a kept one would appear in the old state when selected.
    // The caller runs show(_:next:) again on a new revision, which loads them one at a time within aheadLimit.
    func reopenAhead() {
        for page in ahead { page.browser.discardPages() }
        ahead = []
        aheadRevision += 1
    }

    func canShowAtOnce(_ id: Int) -> Bool {
        ahead.contains { $0.target.id == id && $0.browser.hasCommitted }
    }
}
