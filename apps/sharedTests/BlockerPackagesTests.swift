import XCTest
import CryptoKit

private final class BlockerProtocol: URLProtocol, @unchecked Sendable {
    struct Reply: Sendable {
        var data: Data
        var status = 200
        var error: URLError?
        var redirect: URL?
    }
    private static let lock = NSLock()
    nonisolated(unsafe) private static var replies: [String: Reply] = [:]
    nonisolated(unsafe) private static var requests: [String] = []

    static func install(_ values: [String: Reply]) {
        lock.withLock { replies = values; requests = [] }
    }
    static var visited: [String] { lock.withLock { requests } }
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func startLoading() {
        let url = request.url!
        let reply = Self.lock.withLock {
            Self.requests.append(url.absoluteString)
            return Self.replies[url.absoluteString]
        }
        guard let reply else { client?.urlProtocol(self, didFailWithError: URLError(.resourceUnavailable)); return }
        if let redirect = reply.redirect {
            let response = HTTPURLResponse(url: url, statusCode: 302, httpVersion: nil, headerFields: ["Location": redirect.absoluteString])!
            client?.urlProtocol(self, wasRedirectedTo: URLRequest(url: redirect), redirectResponse: response)
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocolDidFinishLoading(self)
            return
        }
        let response = HTTPURLResponse(url: url, statusCode: reply.status, httpVersion: nil, headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: reply.data)
        if let error = reply.error { client?.urlProtocol(self, didFailWithError: error) }
        else { client?.urlProtocolDidFinishLoading(self) }
    }
    override func stopLoading() {}
}

@MainActor
final class BlockerPackagesTests: XCTestCase {
    private let api = "https://api.github.com/repos/uBlockOrigin/uBOL-home/releases/latest"
    private let temporary = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)

    override func setUpWithError() throws {
        try FileManager.default.createDirectory(at: temporary, withIntermediateDirectories: true)
    }
    override func tearDownWithError() throws { try FileManager.default.removeItem(at: temporary) }

    private func store() -> BlockerPackages {
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [BlockerProtocol.self]
        return BlockerPackages(folder: temporary.appendingPathComponent("packages"), configuration: config)
    }
    private func archive(_ version: String, symbolicLink: Bool = false) throws -> Data {
        let source = temporary.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: source, withIntermediateDirectories: true)
        let manifest = try JSONSerialization.data(withJSONObject: ["manifest_version": 3, "version": version, "name": "Fixture"])
        try manifest.write(to: source.appendingPathComponent("manifest.json"))
        if symbolicLink {
            try FileManager.default.createSymbolicLink(atPath: source.appendingPathComponent("linked.json").path,
                                                      withDestinationPath: "manifest.json")
        }
        let zip = temporary.appendingPathComponent(UUID().uuidString + ".zip")
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        process.arguments = ["-c", "-k", source.path, zip.path]
        try process.run()
        process.waitUntilExit()
        XCTAssertEqual(process.terminationStatus, 0)
        return try Data(contentsOf: zip)
    }
    private func downloadURL(_ version: String) -> String {
        "https://github.com/uBlockOrigin/uBOL-home/releases/download/\(version)/uBOLite_\(version).safari.zip"
    }
    private func serve(_ version: String, zip: Data, digest: String? = "auto", url: String? = nil,
                       error: URLError? = nil, redirect: URL? = nil) throws {
        var asset: [String: Any] = ["name": "uBOLite_\(version).safari.zip", "size": zip.count,
                                    "browser_download_url": url ?? downloadURL(version)]
        if let digest {
            asset["digest"] = digest == "auto" ? "sha256:" + SHA256.hash(data: zip).map { String(format: "%02x", $0) }.joined() : digest
        }
        let release: [String: Any] = ["tag_name": version, "draft": false, "prerelease": false, "assets": [asset]]
        BlockerProtocol.install([
            api: .init(data: try JSONSerialization.data(withJSONObject: release)),
            downloadURL(version): .init(data: zip, error: error, redirect: redirect)
        ])
    }
    private func fetch(_ packages: BlockerPackages) async throws { try await packages.fetchLatest { _ in } }
    private func accepted(_ packages: BlockerPackages) async throws -> BlockerPackage {
        try serve("2026.1", zip: archive("2026.1"))
        try await fetch(packages)
        let value = await packages.candidate
        let package = try XCTUnwrap(value)
        try await packages.accept(package)
        return package
    }
    private func assertFailure(_ expected: BlockerError, packages: BlockerPackages) async {
        do { try await fetch(packages); XCTFail("Expected failure") }
        catch { XCTAssertEqual(error as? BlockerError, expected) }
    }

    func testCandidateAcceptanceAndRemoval() async throws {
        let packages = store()
        let old = try await accepted(packages)
        let oldFolder = await packages.folder(for: old)
        try serve("2026.2", zip: archive("2026.2"))
        try await fetch(packages)
        let value = await packages.candidate
        let candidate = try XCTUnwrap(value)
        let path = await packages.folder(for: candidate)
        XCTAssertTrue(FileManager.default.fileExists(atPath: path.appendingPathComponent("manifest.json").path))
        try await packages.accept(candidate)
        let current = await packages.current
        XCTAssertEqual(current, candidate)
        XCTAssertFalse(FileManager.default.fileExists(atPath: oldFolder.path))
        try await packages.removeAll()
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: temporary.appendingPathComponent("packages").path), [])
        let hasFiles = await packages.hasFiles
        XCTAssertFalse(hasFiles)
    }

    func testFailuresPreserveCurrent() async throws {
        let packages = store()
        let old = try await accepted(packages)
        let zip = try archive("2026.2")
        try serve("2026.2", zip: zip, digest: "sha256:" + String(repeating: "0", count: 64))
        await assertFailure(.mismatch, packages: packages)
        try serve("2026.2", zip: zip, error: URLError(.networkConnectionLost))
        await assertFailure(.connection, packages: packages)
        try serve("2026.2", zip: zip, digest: nil)
        await assertFailure(.unexpectedRelease, packages: packages)
        XCTAssertEqual(BlockerProtocol.visited, [api])
        try serve("2026.2", zip: zip, url: "https://example.com/other.zip")
        await assertFailure(.unexpectedRelease, packages: packages)
        XCTAssertEqual(BlockerProtocol.visited, [api])
        try serve("2026.2", zip: Data("broken zip".utf8))
        await assertFailure(.damaged, packages: packages)
        try serve("2026.2", zip: archive("2026.3"))
        await assertFailure(.damaged, packages: packages)
        try serve("2026.2", zip: archive("2026.2", symbolicLink: true))
        await assertFailure(.damaged, packages: packages)
        let current = await packages.current
        let candidate = await packages.candidate
        let failed = await packages.lastCheckFailed
        XCTAssertEqual(current, old)
        XCTAssertNil(candidate)
        XCTAssertTrue(failed)
        let restored = store()
        let restoredCurrent = await restored.current
        XCTAssertEqual(restoredCurrent, old)
    }

    func testRejectAndOlderVersionsDoNotDownload() async throws {
        let packages = store()
        _ = try await accepted(packages)
        try serve("2026.2", zip: archive("2026.2"))
        try await fetch(packages)
        let value = await packages.candidate
        try await packages.reject(XCTUnwrap(value))
        try serve("2026.2", zip: archive("2026.2"))
        try await fetch(store())
        XCTAssertEqual(BlockerProtocol.visited, [api])
        try serve("2025.9999", zip: archive("2025.9999"))
        try await fetch(packages)
        XCTAssertEqual(BlockerProtocol.visited, [api])
    }

    func testDisallowedRedirectIsNotFollowed() async throws {
        let packages = store()
        try serve("2026.2", zip: archive("2026.2"), redirect: URL(string: "https://example.com/asset.zip")!)
        await assertFailure(.connection, packages: packages)
        XCTAssertFalse(BlockerProtocol.visited.contains("https://example.com/asset.zip"))
    }

    func testStartupRemovesUnrecordedFolders() throws {
        let root = temporary.appendingPathComponent("packages")
        try FileManager.default.createDirectory(at: root.appendingPathComponent(".unpack-interrupted"), withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: root.appendingPathComponent("2026.9"), withIntermediateDirectories: true)
        _ = store()
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: root.path), [])
    }

    func testCancellationPreservesCurrentAndCleansTemporaryFiles() async throws {
        let packages = store()
        let old = try await accepted(packages)
        BlockerProtocol.install([:])
        let task = Task {
            withUnsafeCurrentTask { $0?.cancel() }
            try await packages.fetchLatest { _ in }
        }
        do { try await task.value; XCTFail("Expected cancellation") }
        catch { XCTAssertTrue(error is CancellationError) }
        let current = await packages.current
        XCTAssertEqual(current, old)
        XCTAssertEqual(BlockerProtocol.visited, [])
        let contents = try FileManager.default.contentsOfDirectory(atPath: temporary.appendingPathComponent("packages").path)
        XCTAssertEqual(Set(contents), Set(["state.json", old.version]))
    }
}
