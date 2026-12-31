import Foundation
import Network

final class LocalPages: @unchecked Sendable {
    struct Page: Sendable {
        var status = 200
        var body = "<html><body>article</body></html>"
        var location: String? = nil
        var contentType = "text/html"
        var delay: TimeInterval = 0
        var contentLength: Int? = nil
    }
    private let listener: NWListener
    private let queue = DispatchQueue(label: "Noren.test.pages")
    private let lock = NSLock()
    private var received: [String] = []
    private var receivedAuthorizations: [String] = []
    var paths: [String] { lock.withLock { received } }
    var authorizations: [String] { lock.withLock { receivedAuthorizations } }
    private init(_ listener: NWListener, pages: [String: Page]) {
        self.listener = listener
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { connection.cancel(); return }
            connection.start(queue: queue)
            connection.receive(minimumIncompleteLength: 1, maximumLength: 65536) { [self] data, _, _, _ in
                let path = String(decoding: data ?? Data(), as: UTF8.self).split(separator: " ").dropFirst().first.map(String.init) ?? "/"
                let headers = String(decoding: data ?? Data(), as: UTF8.self).components(separatedBy: "\r\n\r\n")[0]
                    .components(separatedBy: "\r\n").dropFirst()
                let authorization = headers.first { $0.lowercased().hasPrefix("authorization:") }
                    .map { String($0.dropFirst("authorization:".count)).trimmingCharacters(in: .whitespaces) }
                lock.withLock {
                    received.append(path)
                    if let authorization { receivedAuthorizations.append(authorization) }
                }
                let page = pages[path] ?? Page(status: 404)
                let location = page.location.map { "Location: \($0)\r\n" } ?? ""
                let response = "HTTP/1.1 \(page.status) Test\r\n\(location)Content-Type: \(page.contentType)\r\nContent-Length: \(page.contentLength ?? page.body.utf8.count)\r\nConnection: close\r\n\r\n\(page.body)"
                queue.asyncAfter(deadline: .now() + page.delay) {
                    connection.send(content: Data(response.utf8), completion: .contentProcessed { _ in connection.cancel() })
                }
            }
        }
    }
    static func start(_ pages: [String: Page]) async throws -> LocalPages {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        let server = LocalPages(try NWListener(using: parameters), pages: pages)
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, any Error>) in
            server.listener.stateUpdateHandler = { state in
                switch state {
                case .ready: continuation.resume()
                case .failed(let error): continuation.resume(throwing: error)
                default: break
                }
            }
            server.listener.start(queue: server.queue)
        }
        return server
    }
    func url(_ path: String) -> URL { URL(string: "http://127.0.0.1:\(listener.port!.rawValue)\(path)")! }
    func stop() { listener.cancel() }
}
