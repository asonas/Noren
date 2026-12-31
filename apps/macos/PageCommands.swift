import SwiftUI

extension FocusedValues {
    @Entry var pageURL: URL?
}

struct PageCommands: Commands {
    let handoff: PageHandoff
    let canReload: Bool
    let reload: () -> Void
    @FocusedValue(\.pageURL) private var pageURL

    var body: some Commands {
        CommandGroup(after: .newItem) {
            Button("一覧を読み直す", action: reload)
                .keyboardShortcut("r", modifiers: .command)
                .disabled(!canReload)
            Divider()
            Button("ページを既定のブラウザで開く") {
                if let pageURL { handoff.openInBrowser(pageURL) }
            }
            .disabled(pageURL == nil)
            Button("ページの URL をコピー") {
                if let pageURL { handoff.copy(pageURL) }
            }
            .disabled(pageURL == nil)
        }
    }
}
