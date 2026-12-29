import Observation
import WebKit

@MainActor @Observable
final class ArticlePages {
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
    @ObservationIgnored private(set) var ahead: (target: Target, browser: Browser)?
    private let dataStore: WKWebsiteDataStore
    private let openDelay: Duration
    private let previousDelay: Duration
    private let settleCheck: Duration
    private let settleLimit: Duration
    private var lastSize: CGSize = .zero

    init(dataStore: WKWebsiteDataStore, openDelay: Duration = .milliseconds(200),
         previousDelay: Duration = .milliseconds(300),
         settleCheck: Duration = .milliseconds(500), settleLimit: Duration = .seconds(10)) {
        self.dataStore = dataStore
        self.openDelay = openDelay
        self.previousDelay = previousDelay
        self.settleCheck = settleCheck
        self.settleLimit = settleLimit
        browser = Browser(dataStore: dataStore, createsPage: false)
    }

    func show(_ target: Target?, next: Target?) async {
        guard !Task.isCancelled else { return }
        rememberSize()
        if target == nil { savedBackdrop = nil }
        if let ahead, ahead.target != target && ahead.target != next {
            ahead.browser.discardPages()
            self.ahead = nil
        }
        if target?.id != openedID {
            if target != nil, browser.isPainted {
                savedBackdrop = browser.pages.last?.underPageBackgroundColor
            }
            previousWait?.cancel()
            if let ahead, ahead.target == target, ahead.browser.hasCommitted {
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
                if let ahead, ahead.target == target {
                    browser = ahead.browser
                    self.ahead = nil
                    browser.display()
                } else {
                    do { try await Task.sleep(for: openDelay) } catch { return }
                    guard !Task.isCancelled else { return }
                    browser.openArticle(target.url)
                }
                openedID = target.id
            }
        }
        guard let next, next != target, ahead?.target != next else { return }
        let clock = ContinuousClock()
        let deadline = clock.now.advanced(by: settleLimit)
        repeat {
            do { try await Task.sleep(for: settleCheck) } catch { return }
            guard !Task.isCancelled else { return }
        } while browser.isLoading && clock.now < deadline
        rememberSize()
        let page = Browser(dataStore: dataStore, createsPage: false)
        page.openAhead(next.url, size: lastSize)
        ahead = (next, page)
    }

    private func rememberSize() {
        if let size = browser.pages.last?.frame.size, size.width > 0, size.height > 0 { lastSize = size }
    }

    func canShowAtOnce(_ id: Int) -> Bool {
        ahead?.target.id == id && ahead?.browser.hasCommitted == true
    }
}
