import Foundation

public enum KonpeitoError: Error, Sendable, Equatable {
    case authentication, rateLimited, connection, httpStatus(Int), unreadableResponse
}

public struct KonpeitoServer: Sendable, Hashable {
    public let origin: URL
    public init(_ input: String) throws {
        try self.init(input, allowingPath: false)
    }
    public init(destinationOf input: String) throws {
        try self.init(input, allowingPath: true)
    }
    private init(_ input: String, allowingPath: Bool) throws {
        let text = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard var parts = URLComponents(string: text.contains("://") ? text : "https://" + text),
              let scheme = parts.scheme?.lowercased(), let host = parts.host?.lowercased(),
              !host.isEmpty, !host.contains("%"),
              scheme == "https" || (scheme == "http" && ["localhost", "127.0.0.1"].contains(host)),
              parts.user == nil, parts.password == nil,
              allowingPath || (parts.query == nil && parts.fragment == nil && (parts.path.isEmpty || parts.path == "/")),
              parts.port == nil || (1...65535).contains(parts.port!) else { throw KonpeitoError.unreadableResponse }
        parts.scheme = scheme
        parts.host = host
        parts.path = ""
        parts.query = nil
        parts.fragment = nil
        if parts.port == (scheme == "https" ? 443 : 80) { parts.port = nil }
        guard let url = parts.url else { throw KonpeitoError.unreadableResponse }
        origin = url
    }
}

public enum ItemScope: Sendable, Hashable { case all, unread, bookmarked, recommended, feed(Int), tag(Int) }
public enum SortOrder: String, Sendable, Decodable { case asc, desc }
public struct Feed: Sendable, Decodable, Identifiable {
    public let id: Int
    public let title: String
    public let customTitle: String?
    public let siteUrl: String?
    public var unreadCount: Int
    public let tags: [FeedTag]
    private let iconUrl: String?
    public var icon: URL? { webURL(iconUrl) }
    public var displayName: String { customTitle.flatMap { $0.isEmpty ? nil : $0 } ?? title }
}
public struct FeedTag: Sendable, Decodable { public let id: Int }
public struct Tag: Sendable, Decodable, Identifiable { public let id: Int; public let name: String }
public struct Bootstrap: Sendable, Decodable {
    public let feeds: [Feed]
    public let tags: [Tag]
    public let unreadCount: Int
    public let settings: Settings
    public struct Settings: Sendable, Decodable {
        public let defaultSort: SortOrder
        public let unreadOnlyFeeds: Bool? // Absent in older konpeito responses.
        public let autoMarkRead: Bool?
    }
}
public struct Article: Sendable, Decodable, Identifiable {
    public let id: Int
    public let feedId: Int
    public let title: String
    public let url: URL?
    public let publishedAt: Double
    public var isRead: Bool
    private enum CodingKeys: String, CodingKey { case id, feedId, title, url, publishedAt, isRead }
    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(Int.self, forKey: .id)
        feedId = try c.decode(Int.self, forKey: .feedId)
        title = try c.decode(String.self, forKey: .title)
        publishedAt = try c.decode(Double.self, forKey: .publishedAt)
        isRead = try c.decodeIfPresent(Bool.self, forKey: .isRead) ?? false
        let raw = try c.decodeIfPresent(String.self, forKey: .url)
        url = webURL(raw)
    }
}
public struct ItemPage: Sendable, Decodable {
    public let items: [Article]
    public let nextCursor: String?
}
public protocol KonpeitoReading: Sendable {
    func setRead(_ id: Int, to read: Bool) async throws
    func bootstrap() async throws -> Bootstrap
    func items(scope: ItemScope, order: SortOrder, cursor: String?, limit: Int) async throws -> ItemPage
}

private final class NoRedirect: NSObject, URLSessionTaskDelegate, Sendable {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping @Sendable (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}
public final class KonpeitoClient: KonpeitoReading {
    private let server: KonpeitoServer
    private let token: String
    private let session: URLSession
    public init(server: KonpeitoServer, token: String) {
        self.server = server
        self.token = token
        let config = URLSessionConfiguration.ephemeral
        config.httpCookieStorage = nil
        config.httpShouldSetCookies = false
        config.urlCache = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        session = URLSession(configuration: config, delegate: NoRedirect(), delegateQueue: nil)
    }
    deinit { session.invalidateAndCancel() }
    public func setRead(_ id: Int, to read: Bool) async throws {
        var request = URLRequest(url: server.origin.appendingPathComponent("api/v1/items/read"), timeoutInterval: 15)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(ReadRequest(ids: [id], read: read))
        _ = try await send(request)
    }
    private struct ReadRequest: Encodable { let ids: [Int]; let read: Bool }
    public func bootstrap() async throws -> Bootstrap { try await get("/api/v1/bootstrap") }
    public func items(scope: ItemScope = .unread, order: SortOrder = .desc, cursor: String? = nil, limit: Int = 50) async throws -> ItemPage {
        if scope == .recommended {
            return try await get("/api/v1/recommendations", query: [.init(name: "limit", value: String(limit))])
        }
        let stream = scope == .all ? "all" : scope == .bookmarked ? "bookmarked" : "unread"
        var query = [URLQueryItem(name: "stream", value: stream), .init(name: "order", value: order.rawValue), .init(name: "limit", value: String(limit))]
        switch scope {
        case .all, .unread, .bookmarked, .recommended: break
        case .feed(let id): query.append(.init(name: "feed_id", value: String(id)))
        case .tag(let id): query.append(.init(name: "tag_id", value: String(id)))
        }
        if let cursor { query.append(.init(name: "cursor", value: cursor)) }
        return try await get("/api/v1/items", query: query)
    }
    private func get<T: Decodable>(_ path: String, query: [URLQueryItem] = []) async throws -> T {
        var parts = URLComponents(url: server.origin, resolvingAgainstBaseURL: false)!
        parts.path = path
        parts.queryItems = query.isEmpty ? nil : query
        var request = URLRequest(url: parts.url!)
        request.httpMethod = "GET"
        let data = try await send(request)
        do {
            let decoder = JSONDecoder()
            decoder.keyDecodingStrategy = .convertFromSnakeCase
            return try decoder.decode(T.self, from: data)
        }
        catch { throw KonpeitoError.unreadableResponse }
    }
    private func send(_ input: URLRequest) async throws -> Data {
        var request = input
        request.setValue("Bearer " + token, forHTTPHeaderField: "Authorization")
        let data: Data
        let response: URLResponse
        do { (data, response) = try await session.data(for: request) }
        catch { throw KonpeitoError.connection }
        guard let http = response as? HTTPURLResponse else { throw KonpeitoError.unreadableResponse }
        switch http.statusCode {
        case 401: throw KonpeitoError.authentication
        case 429: throw KonpeitoError.rateLimited
        case 200..<300: break
        default: throw KonpeitoError.httpStatus(http.statusCode)
        }
        return data
    }
}

private func webURL(_ raw: String?) -> URL? {
    guard let raw, let url = URL(string: raw),
          ["http", "https"].contains(url.scheme?.lowercased() ?? ""),
          url.host != nil else { return nil }
    return url
}
