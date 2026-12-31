import SwiftUI

struct PageAddress: View {
    let url: URL
    let handoff: PageHandoff
    @State private var copied: URL?

    var body: some View {
        HStack(spacing: 10) {
            Text(url.absoluteString).lineLimit(1).truncationMode(.middle).help(url.absoluteString)
            Button {
                handoff.copy(url)
                copied = url
            } label: {
                Image(systemName: copied == url ? "checkmark" : "doc.on.doc").frame(width: 22, height: 22)
            }
            .buttonStyle(.borderless)
            .help("URL をコピー").accessibilityLabel("URL をコピー")
        }
        .task(id: copied) {
            guard copied != nil else { return }
            do { try await Task.sleep(for: .seconds(1.5)) } catch { return }
            copied = nil
        }
    }
}
