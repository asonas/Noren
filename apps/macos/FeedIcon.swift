import AppKit
import Observation
import SwiftUI

struct FeedIcon: View {
    let url: URL?
    let name: String

    var body: some View {
        Group {
            if let url, let image = FeedIconCache.shared.images[url] {
                Image(nsImage: image).resizable().scaledToFit()
            } else {
                Text(name.trimmingCharacters(in: .whitespacesAndNewlines).first.map(String.init) ?? "?")
                    .font(.system(size: 10, weight: .bold)).foregroundStyle(.secondary)
                    .frame(width: 16, height: 16).background(.quaternary)
            }
        }
        .frame(width: 16, height: 16)
        .clipShape(RoundedRectangle(cornerRadius: 3))
        .accessibilityHidden(true)
        .task(id: url) {
            guard let url else { return }
            FeedIconCache.shared.load(url)
        }
    }
}

@MainActor @Observable private final class FeedIconCache {
    static let shared = FeedIconCache()
    private(set) var images: [URL: NSImage] = [:]
    private var pending: Set<URL> = []

    func load(_ url: URL) {
        guard images[url] == nil, pending.insert(url).inserted else { return }
        Task {
            defer { pending.remove(url) }
            guard let (data, response) = try? await URLSession.shared.data(from: url),
                  (response as? HTTPURLResponse)?.statusCode == 200 else { return }
            images[url] = NSImage(data: data)
        }
    }
}
