import SwiftUI
import KonpeitoAPI

struct ArticleRow: View {
    let article: Article
    let feedName: String
    let isHighlighted: Bool
    @Environment(\.appearsActive) private var appearsActive

    private var hasBlueBackground: Bool { isHighlighted && appearsActive }

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Circle()
                // Only hierarchical styles turn white on blue selection; backgroundProminence stays unchanged.
                .fill(hasBlueBackground ? AnyShapeStyle(.primary) : AnyShapeStyle(Color.blue))
                .frame(width: 8, height: 8)
                .opacity(article.isRead ? 0 : 1)
                .alignmentGuide(.firstTextBaseline) { dimensions in
                    dimensions[.top] + 4 + NSFont.systemFont(ofSize: 13).capHeight / 2
                }
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 4) {
                Text(article.title).font(.system(size: 13)).lineLimit(2).lineSpacing(2)
                    .foregroundStyle(article.isRead && !hasBlueBackground ? .secondary : .primary)
                Text(feedName).font(.subheadline).foregroundStyle(.secondary)
                Text(Date(timeIntervalSince1970: article.publishedAt), style: .date)
                    .font(.subheadline).foregroundStyle(.secondary)
            }
        }
        .accessibilityElement(children: .combine)
        .accessibilityValue(article.isRead ? "既読" : "未読")
    }
}
