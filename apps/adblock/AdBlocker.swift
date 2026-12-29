import Observation
import WebKit

@MainActor @Observable final class AdBlocker: PageExtensions {
    enum Failure: Error, Equatable { case package(BlockerError), notRunning, removal }
    enum State: Equatable { case off, fetching(Double), preparing, ready(String), failed(Failure) }
    static var isAvailable: Bool { if #available(macOS 15.6, *) { true } else { false } }
    private(set) var state: State = .off
    private(set) var rulesRevision = 0
    private(set) var hasFiles = false
    private(set) var changed = false
    private(set) var removing = false
    private(set) var exceptions: [String]
    var isReady: Bool { if case .ready = state { true } else { false } }
    var enabled: Bool {
        get { defaults.bool(forKey: "blocksAds") }
        set { defaults.set(newValue, forKey: "blocksAds"); changed = true; restart(reopen: newValue) }
    }
    private let defaults: UserDefaults
    private let packages: BlockerPackages
    private let dataStore: WKWebsiteDataStore
    @ObservationIgnored private var hostStorage: AnyObject?
    @ObservationIgnored private var operation: Task<Void, Never>?
    @ObservationIgnored private var timer: Task<Void, Never>?
    @ObservationIgnored private var generation = UUID()
    @ObservationIgnored private var deferredCandidate: BlockerPackage?

    init(defaults: UserDefaults = .standard, folder: URL? = nil, packages: BlockerPackages? = nil,
         dataStore: WKWebsiteDataStore) {
        self.defaults = defaults
        self.dataStore = dataStore
        self.packages = packages ?? BlockerPackages(folder: folder ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent(Bundle.main.bundleIdentifier ?? "Noren").appendingPathComponent("AdBlock"))
        exceptions = defaults.stringArray(forKey: "adBlockExceptions") ?? []
        if #available(macOS 15.6, *) { hostStorage = BlockerHost() }
        restart()
    }

    @available(macOS 15.6, *) private var host: BlockerHost { hostStorage as! BlockerHost }

    func configure(_ configuration: WKWebViewConfiguration, for url: URL) {
        if #available(macOS 15.6, *), !isException(url.host) { host.configure(configuration, for: url) }
    }
    func didOpen(_ page: WKWebView) { if #available(macOS 15.6, *) { host.didOpen(page) } }
    func didClose(_ page: WKWebView) { if #available(macOS 15.6, *) { host.didClose(page) } }
    func isException(_ host: String?) -> Bool { host.map { exceptions.contains($0.lowercased()) } ?? false }
    func toggleException(_ host: String) {
        let host = host.lowercased()
        if exceptions.contains(host) { exceptions.removeAll { $0 == host } } else { exceptions.append(host) }
        defaults.set(exceptions, forKey: "adBlockExceptions")
    }
    func retry() { restart(reopen: true) }

    private func restart(reopen: Bool = false) {
        guard !removing else { return }
        let previous = operation
        let previousTimer = timer
        operation?.cancel(); timer?.cancel()
        generation = UUID()
        let token = generation
        if #available(macOS 15.6, *) {
            do { try host.unload() } catch { state = .failed(.notRunning); return }
            if !enabled, state != .off { rulesRevision += 1 }
        }
        state = .off
        operation = Task { [weak self] in
            guard let self else { return }
            await previous?.value
            await previousTimer?.value
            guard token == generation, !Task.isCancelled else { return }
            let files = await packages.hasFiles
            guard token == generation, !Task.isCancelled else { return }
            hasFiles = files
            guard enabled, Self.isAvailable else { return }
            if #available(macOS 15.6, *) {
                do {
                    if await packages.candidate == nil, await packages.current == nil {
                        try Task.checkCancellation()
                        guard token == generation else { return }
                        state = .fetching(0)
                        try await packages.fetchLatest { [weak self] value in
                            Task { @MainActor in
                                guard let self, token == self.generation, case .fetching = self.state else { return }
                                self.state = .fetching(value)
                            }
                        }
                    }
                    try Task.checkCancellation()
                    guard token == generation else { return }
                    let files = await packages.hasFiles
                    try Task.checkCancellation()
                    guard token == generation else { return }
                    hasFiles = files
                    state = .preparing
                    let downloaded = await packages.candidate
                    let candidate = downloaded == deferredCandidate ? nil : downloaded
                    let current = await packages.current
                    guard let package = candidate ?? current else { throw Failure.notRunning }
                    var active = package
                    do {
                        try await prepare(package, token: token, reopen: reopen)
                    } catch {
                        try Task.checkCancellation()
                        guard token == generation else { return }
                        try host.unload()
                        guard candidate != nil else { throw error }
                        try await packages.reject(package)
                        guard let current else { throw error }
                        active = current
                        try await prepare(current, token: token, reopen: reopen)
                    }
                    startTimer()
                    while try await host.watch(dataStore: dataStore) {
                        try Task.checkCancellation()
                        guard token == generation else { return }
                        state = .preparing
                        _ = try await host.verify(dataStore: dataStore)
                        try Task.checkCancellation()
                        guard token == generation else { return }
                        rulesRevision += 1
                        state = .ready(active.version)
                    }
                } catch {
                    guard token == generation, !Task.isCancelled else { return }
                    try? host.unload()
                    state = .failed((error as? BlockerError).map(Failure.package) ?? .notRunning)
                }
            }
        }
    }

    @available(macOS 15.6, *) private func prepare(_ package: BlockerPackage, token: UUID, reopen: Bool) async throws {
        let folder = await packages.folder(for: package)
        try Task.checkCancellation()
        guard token == generation else { throw CancellationError() }
        try await host.load(folder: folder, dataStore: dataStore)
        let passed = try await host.verify(dataStore: dataStore)
        try Task.checkCancellation()
        guard token == generation else { throw CancellationError() }
        if await packages.candidate == package { try await packages.accept(package) }
        try Task.checkCancellation()
        guard token == generation else { throw CancellationError() }
        if reopen || passed { rulesRevision += 1 }
        state = .ready(package.version)
    }

    private func startTimer() {
        timer = Task { [weak self] in
            while !Task.isCancelled {
                guard let self else { return }
                let failed = await packages.lastCheckFailed
                let last = await packages.lastCheck
                if last == nil || Date().timeIntervalSince(last!) >= (failed ? 86400 : 7 * 86400) {
                    try? await packages.fetchLatest { _ in }
                    deferredCandidate = await packages.candidate
                }
                do { try await Task.sleep(for: .seconds(6 * 3600)) } catch { return }
            }
        }
    }

    func removeFiles() {
        guard !enabled, !removing else { return }
        operation?.cancel(); timer?.cancel()
        generation = UUID()
        let previous = operation
        let previousTimer = timer
        removing = true
        operation = Task {
            await previous?.value
            await previousTimer?.value
            defer { removing = false }
            var failed = false
            do { try await packages.removeAll() } catch { failed = true }
            if #available(macOS 15.6, *) {
                do { try await host.removeData() } catch { failed = true }
            }
            deferredCandidate = nil
            hasFiles = failed
            state = failed ? .failed(.removal) : .off
            if enabled { removing = false; restart() }
        }
    }
}
