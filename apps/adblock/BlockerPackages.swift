import Foundation
import CryptoKit

struct BlockerPackage: Codable, Equatable, Sendable {
    let version: String
    let sha256: String
}

enum BlockerError: Error, Equatable {
    case connection, unexpectedRelease, mismatch, damaged, storage
}

actor BlockerPackages {
    private struct State: Codable {
        var current: BlockerPackage?
        var candidate: BlockerPackage?
        var rejected: Set<String> = []
        var lastCheck: Date?
        var lastCheckFailed = false
    }

    private struct Release: Decodable {
        struct Asset: Decodable {
            let name: String
            let digest: String?
            let size: Int64
            let browser_download_url: String
        }
        let tag_name: String
        let draft: Bool
        let prerelease: Bool
        let assets: [Asset]
    }

    private let root: URL
    private let configuration: URLSessionConfiguration
    private var state: State
    private var fetching = false
    private let files = FileManager.default

    init(folder: URL, configuration: URLSessionConfiguration = .ephemeral) {
        root = folder
        self.configuration = configuration.copy() as! URLSessionConfiguration
        self.configuration.httpCookieStorage = nil
        self.configuration.httpShouldSetCookies = false
        self.configuration.urlCache = nil
        self.configuration.requestCachePolicy = .reloadIgnoringLocalCacheData
        let decoded = (try? Data(contentsOf: folder.appendingPathComponent("state.json")))
            .flatMap { try? JSONDecoder().decode(State.self, from: $0) }
        var restored = decoded ?? State()
        func valid(_ package: BlockerPackage?) -> Bool {
            guard let package, Self.validVersion(package.version) else { return false }
            return FileManager.default.fileExists(atPath: folder.appendingPathComponent(package.version)
                .appendingPathComponent("manifest.json").path)
        }
        if !valid(restored.current) { restored.current = nil }
        if !valid(restored.candidate) { restored.candidate = nil }
        state = restored
        let kept = Set([restored.current?.version, restored.candidate?.version].compactMap { $0 })
        if let entries = try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil) {
            for entry in entries where entry.lastPathComponent != "state.json" && !kept.contains(entry.lastPathComponent) {
                try? FileManager.default.removeItem(at: entry)
            }
        }
    }

    var current: BlockerPackage? { available(state.current) }
    var candidate: BlockerPackage? { available(state.candidate) }
    var lastCheck: Date? { state.lastCheck }
    var lastCheckFailed: Bool { state.lastCheckFailed }
    var hasFiles: Bool { current != nil || candidate != nil }

    func folder(for package: BlockerPackage) -> URL {
        root.appendingPathComponent(Self.validVersion(package.version) ? package.version : "invalid", isDirectory: true)
    }

    private func available(_ package: BlockerPackage?) -> BlockerPackage? {
        guard let package, files.fileExists(atPath: folder(for: package).appendingPathComponent("manifest.json").path) else { return nil }
        return package
    }

    private static func validVersion(_ value: String) -> Bool {
        value.range(of: #"\A[0-9]+(\.[0-9]+)+\z"#, options: .regularExpression) != nil
    }

    private static func older(_ lhs: String, than rhs: String) -> Bool {
        let a = lhs.split(separator: ".").map { String($0.drop(while: { $0 == "0" })) }
        let b = rhs.split(separator: ".").map { String($0.drop(while: { $0 == "0" })) }
        for index in 0..<max(a.count, b.count) {
            let x = index < a.count ? a[index] : ""
            let y = index < b.count ? b[index] : ""
            if x.count != y.count { return x.count < y.count }
            if x != y { return x < y }
        }
        return false
    }

    private func save(_ next: State) throws {
        do {
            try files.createDirectory(at: root, withIntermediateDirectories: true)
            try JSONEncoder().encode(next).write(to: root.appendingPathComponent("state.json"), options: .atomic)
            state = next
        } catch { throw BlockerError.storage }
    }

    func fetchLatest(progress: @escaping @Sendable (Double) -> Void) async throws {
        guard !fetching else { throw BlockerError.connection }
        fetching = true
        defer { fetching = false }
        var checking = state
        checking.lastCheck = Date()
        checking.lastCheckFailed = true
        try save(checking)
        progress(0)
        let temporary = root.appendingPathComponent(".download-\(UUID().uuidString)")
        let expanded = root.appendingPathComponent(".unpack-\(UUID().uuidString)")
        defer {
            try? files.removeItem(at: temporary)
            try? files.removeItem(at: expanded)
        }
        do {
            try Task.checkCancellation()
            var request = URLRequest(url: URL(string: "https://api.github.com/repos/uBlockOrigin/uBOL-home/releases/latest")!)
            request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
            let metadata = try await PackageTransfer(configuration: configuration, destination: nil, expected: nil, progress: { _ in }).run(request)
            guard let release = try? JSONDecoder().decode(Release.self, from: metadata),
                  Self.validVersion(release.tag_name), !release.draft, !release.prerelease else { throw BlockerError.unexpectedRelease }
            let name = "uBOLite_\(release.tag_name).safari.zip"
            let assets = release.assets.filter { $0.name == name }
            guard assets.count == 1, let asset = assets.first,
                  let digest = asset.digest,
                  digest.range(of: #"\Asha256:[0-9a-fA-F]{64}\z"#, options: .regularExpression) != nil,
                  asset.size > 0, asset.size <= 50_000_000,
                  asset.browser_download_url == "https://github.com/uBlockOrigin/uBOL-home/releases/download/\(release.tag_name)/\(name)" else { throw BlockerError.unexpectedRelease }
            let version = release.tag_name
            if version == state.current?.version || version == state.candidate?.version || state.rejected.contains(version)
                || state.current.map({ Self.older(version, than: $0.version) }) == true {
                var next = state
                next.lastCheckFailed = false
                try save(next)
                progress(1)
                return
            }
            _ = try await PackageTransfer(configuration: configuration, destination: temporary, expected: asset.size, progress: progress)
                .run(URLRequest(url: URL(string: asset.browser_download_url)!))
            try Task.checkCancellation()
            let handle: FileHandle
            do { handle = try FileHandle(forReadingFrom: temporary) } catch { throw BlockerError.storage }
            defer { try? handle.close() }
            var hash = SHA256()
            while true {
                try Task.checkCancellation()
                let chunk: Data
                do { chunk = try handle.read(upToCount: 64 * 1024) ?? Data() } catch { throw BlockerError.storage }
                if chunk.isEmpty { break }
                hash.update(data: chunk)
            }
            let checksum = hash.finalize().map { String(format: "%02x", $0) }.joined()
            guard checksum == String(digest.dropFirst(7)).lowercased() else { throw BlockerError.mismatch }
            do { try files.createDirectory(at: expanded, withIntermediateDirectories: true) } catch { throw BlockerError.storage }
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
            process.arguments = ["-x", "-k", temporary.path, expanded.path]
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            do { try process.run() } catch { throw BlockerError.damaged }
            while process.isRunning {
                do { try await Task.sleep(for: .milliseconds(20)) }
                catch {
                    process.terminate()
                    process.waitUntilExit()
                    throw CancellationError()
                }
            }
            guard process.terminationStatus == 0 else { throw BlockerError.damaged }
            try Task.checkCancellation()
            try validateLinks(in: expanded)
            guard let manifestData = try? Data(contentsOf: expanded.appendingPathComponent("manifest.json")),
                  let manifest = try? JSONSerialization.jsonObject(with: manifestData) as? [String: Any],
                  manifest["version"] as? String == version,
                  manifest["manifest_version"] as? Int == 3 else { throw BlockerError.damaged }
            let package = BlockerPackage(version: version, sha256: checksum)
            let destination = folder(for: package)
            try Task.checkCancellation()
            do { try files.moveItem(at: expanded, to: destination) } catch { throw BlockerError.storage }
            var next = state
            let previous = next.candidate
            next.candidate = package
            next.lastCheckFailed = false
            do { try save(next) } catch {
                try? files.removeItem(at: destination)
                throw error
            }
            if let previous, previous != package { try? files.removeItem(at: folder(for: previous)) }
            progress(1)
        } catch {
            if Task.isCancelled || error is CancellationError { throw CancellationError() }
            throw error
        }
    }

    private func validateLinks(in directory: URL) throws {
        var failed = false
        guard let enumerator = files.enumerator(at: directory, includingPropertiesForKeys: [.isSymbolicLinkKey],
                                               errorHandler: { _, _ in failed = true; return false }) else { throw BlockerError.damaged }
        for case let url as URL in enumerator {
            guard let values = try? url.resourceValues(forKeys: [.isSymbolicLinkKey]), values.isSymbolicLink != true else { throw BlockerError.damaged }
        }
        if failed { throw BlockerError.damaged }
    }

    func accept(_ package: BlockerPackage) throws {
        guard !fetching, candidate == package else { throw BlockerError.storage }
        let previous = state.current
        var next = state
        next.current = package
        next.candidate = nil
        try save(next)
        if let previous, previous != package {
            do { try files.removeItem(at: folder(for: previous)) } catch { throw BlockerError.storage }
        }
    }

    func reject(_ package: BlockerPackage) throws {
        guard !fetching, state.candidate == package else { throw BlockerError.storage }
        var next = state
        next.candidate = nil
        next.rejected.insert(package.version)
        try save(next)
        do { try files.removeItem(at: folder(for: package)) } catch { throw BlockerError.storage }
    }

    func removeAll() throws {
        guard !fetching else { throw BlockerError.storage }
        do {
            if files.fileExists(atPath: root.path) {
                for entry in try files.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) { try files.removeItem(at: entry) }
            }
            state = State()
        } catch { throw BlockerError.storage }
    }
}

private final class PackageTransfer: NSObject, URLSessionDataDelegate, @unchecked Sendable {
    private let lock = NSLock()
    private let configuration: URLSessionConfiguration
    private let destination: URL?
    private let expected: Int64?
    private let progress: @Sendable (Double) -> Void
    private var session: URLSession?
    private var continuation: CheckedContinuation<Data, Error>?
    private var handle: FileHandle?
    private var body = Data()
    private var count: Int64 = 0
    private var failure: Error?
    private var cancelled = false

    init(configuration: URLSessionConfiguration, destination: URL?, expected: Int64?, progress: @escaping @Sendable (Double) -> Void) {
        self.configuration = configuration
        self.destination = destination
        self.expected = expected
        self.progress = progress
    }

    func run(_ request: URLRequest) async throws -> Data {
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                lock.withLock {
                    if cancelled { continuation.resume(throwing: CancellationError()); return }
                    if let destination {
                        guard FileManager.default.createFile(atPath: destination.path, contents: nil),
                              let handle = try? FileHandle(forWritingTo: destination) else {
                            continuation.resume(throwing: BlockerError.storage)
                            return
                        }
                        self.handle = handle
                    }
                    self.continuation = continuation
                    let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
                    self.session = session
                    session.dataTask(with: request).resume()
                }
            }
        } onCancel: {
            self.lock.withLock {
                self.cancelled = true
                self.session?.invalidateAndCancel()
            }
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        let host = request.url?.host?.lowercased() ?? ""
        let allowed = destination != nil && request.url?.scheme == "https"
            && (host == "github.com" || host == "githubusercontent.com" || host.hasSuffix(".githubusercontent.com"))
        completionHandler(allowed ? request : nil)
    }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse,
                    completionHandler: @escaping (URLSession.ResponseDisposition) -> Void) {
        let valid = (response as? HTTPURLResponse)?.statusCode == 200
        if !valid { lock.withLock { failure = BlockerError.connection } }
        completionHandler(valid ? .allow : .cancel)
    }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        let fraction: Double? = lock.withLock {
            count += Int64(data.count)
            if let expected, count > expected { failure = BlockerError.mismatch; dataTask.cancel(); return nil }
            do {
                if let handle { try handle.write(contentsOf: data) } else { body.append(data) }
            } catch { failure = BlockerError.storage; dataTask.cancel(); return nil }
            return expected.map { min(0.95, Double(count) / Double($0) * 0.95) }
        }
        if let fraction { progress(fraction) }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        lock.withLock {
            do { try handle?.close() } catch { failure = failure ?? BlockerError.storage }
            handle = nil
            let result: Error? = cancelled ? CancellationError() : failure ?? (error == nil ? nil : BlockerError.connection)
            if let result { continuation?.resume(throwing: result) }
            else if let expected, count != expected { continuation?.resume(throwing: BlockerError.mismatch) }
            else { continuation?.resume(returning: body) }
            continuation = nil
            self.session = nil
            session.finishTasksAndInvalidate()
        }
    }
}
