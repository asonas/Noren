import SwiftUI

struct AdBlockerSettings: View {
    @Bindable var blocker: AdBlocker
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Toggle("広告と追跡をブロックする", isOn: $blocker.enabled)
                .disabled(blocker.removing)
            Text("uBlock Origin Lite を使います。オンにすると、公式の配布元 (GitHub の uBlockOrigin/uBOL-home) から約 10 MB を取り、この Mac で約 180 MB を使います。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true).padding(.leading, 20)
            if blocker.enabled {
                HStack {
                    switch blocker.state {
                    case .off: EmptyView()
                    case .fetching(let progress):
                        ProgressView().controlSize(.small)
                        Text("取っています… \(Int(progress * 100))%")
                    case .preparing:
                        ProgressView().controlSize(.small)
                        Text("準備しています。最初は 30 秒ほどかかります。記事はそのまま読めます。")
                    case .ready(let version): Text("使えます (\(version))")
                    case .failed(let failure):
                        Text(message(failure)).foregroundStyle(.red)
                        Button("もう一度") { blocker.retry() }
                    }
                }.font(.caption).padding(.leading, 20)
            }
            if blocker.changed && (blocker.isReady || !blocker.enabled) {
                Text("今開いているページは、再読み込みすると変わります。")
                    .font(.caption).foregroundStyle(.secondary).padding(.leading, 20)
            }
            if !blocker.enabled && blocker.hasFiles {
                Button("取った物を消す") { blocker.removeFiles() }.disabled(blocker.removing)
                    .padding(.leading, 20)
            }
            if !blocker.enabled, case .failed(let failure) = blocker.state {
                Text(message(failure)).font(.caption).foregroundStyle(.red)
            }
        }
    }
    private func message(_ failure: AdBlocker.Failure) -> String {
        switch failure {
        case .package(.connection): "GitHub につながりません"
        case .package(.unexpectedRelease), .package(.mismatch): "配布元の内容が確かめられないため、使いませんでした"
        case .package(.damaged): "取った物が壊れているため、使いませんでした"
        case .package(.storage): "この Mac に保存できませんでした"
        case .notRunning: "uBlock Origin Lite を動かせませんでした"
        case .removal: "消せない物が残りました"
        }
    }
}
