import Foundation

func webAddress(_ input: String) -> URL? {
    let text = input.trimmingCharacters(in: .whitespacesAndNewlines)
    guard !text.isEmpty, !text.contains(where: { $0.isWhitespace }) else { return nil }
    let address: String
    if text.contains("://") {
        address = text
    } else {
        let authority = text.split(whereSeparator: { "/?#".contains($0) }).first.map(String.init) ?? text
        if authority.contains(":") {
            let parts = authority.split(separator: ":", omittingEmptySubsequences: false)
            guard parts.count == 2, !parts[1].isEmpty, parts[1].allSatisfy({ $0.isASCII && $0.isNumber }) else { return nil }
        }
        let host = authority.split(separator: ":", maxSplits: 1).first.map(String.init)?.lowercased()
        address = "\(host == "localhost" || host == "127.0.0.1" ? "http" : "https")://\(text)"
    }
    guard let url = URL(string: address),
          ["http", "https"].contains(url.scheme?.lowercased() ?? ""),
          let host = url.host, !host.isEmpty,
          url.user == nil, url.password == nil,
          url.port.map({ (1...65535).contains($0) }) ?? true else { return nil }
    return url
}
