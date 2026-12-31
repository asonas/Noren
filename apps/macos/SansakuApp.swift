import SwiftUI
import WebKit

@main struct SansakuApp: App {
    @State private var updater = AppUpdater()
    @State private var connection = Connection()
    @State private var didRestore = false
    // Changing this identifier discards the reader's saved site logins.
    private static let articleDataStore: WKWebsiteDataStore = {
        #if NOREN_LOCAL
        .nonPersistent()
        #else
        .init(forIdentifier: UUID(uuidString: "C9F37D04-8A61-49A0-B768-B40BE8AA197E")!)
        #endif
    }()
    @State private var blocker = AdBlocker(dataStore: articleDataStore)
    @AppStorage("loadsNextArticleAhead") private var loadsNextArticleAhead = true

    var body: some Scene {
        Window("Noren", id: "reader") {
            Group {
                if let model = connection.model { ReaderView(model: model, blocker: blocker, dataStore: Self.articleDataStore).id(ObjectIdentifier(model)) }
                else { ConnectionView(connection: connection) }
            }
            .frame(minWidth: 900, minHeight: 560)
            .task {
                guard !didRestore else { return }
                didRestore = true
                await connection.restore()
            }
        }
        .windowStyle(.hiddenTitleBar)
        .commands {
            SidebarCommands()
            CommandGroup(after: .appInfo) {
                Button("アップデートを確認…") { updater.checkForUpdates() }
                    .disabled(!updater.canCheckForUpdates)
            }
            CommandGroup(after: .newItem) {
                Button("一覧を読み直す") { Task { await connection.model?.reload() } }
                    .keyboardShortcut("r", modifiers: .command)
                    .disabled(connection.model == nil)
            }
        }
        Settings {
            VStack(alignment: .leading, spacing: 0) {
                ConnectionView(connection: connection)
                VStack(alignment: .leading, spacing: 12) {
                    Divider()
                    VStack(alignment: .leading, spacing: 4) {
                        Toggle("次の \(ArticlePages.aheadCount) 件を先に読み込む", isOn: $loadsNextArticleAhead)
                        Text("読める本数に限りがあるサイトでは、開く前でも読んだ本数に数えられる事があります。")
                            .font(.caption).foregroundStyle(.secondary).padding(.leading, 20)
                    }
                    if AdBlocker.isAvailable { AdBlockerSettings(blocker: blocker) }
                }
                .padding([.horizontal, .bottom])
            }
            .frame(width: 460)
        }
    }
}

struct ConnectionView: View {
    @Bindable var connection: Connection
    @State private var confirmingForget = false
    @FocusState private var urlFocused: Bool
    var body: some View {
        Form {
            TextField("konpeito の URL", text: $connection.urlText)
                .focused($urlFocused)
                // Not on every key: a half-typed URL would look like another server.
                .onChange(of: urlFocused) { if !urlFocused { connection.checkDestination() } }
                .onChange(of: connection.urlText) { connection.refreshSavedToken() }
            SecureField("アクセストークン", text: $connection.tokenText)
            if connection.hasSavedToken { Text("保存済み").foregroundStyle(.secondary) }
            if let message = connection.message { Text(message).foregroundStyle(.red).lineLimit(1) }
            HStack {
                Button("つなぐ") { Task { await connection.connect() } }
                    .disabled(connection.isConnecting)
                if connection.isConnecting { ProgressView().controlSize(.small) }
                Spacer()
                Button("接続を消す") { confirmingForget = true }
                    .disabled(connection.isConnecting || !connection.hasSavedConnection)
            }
        }
        .padding()
        .frame(width: 460)
        .onAppear { connection.refreshSavedToken() }
        .alert("konpeito への接続を消しますか?", isPresented: $confirmingForget) {
            Button("消す", role: .destructive) { connection.forget() }
            Button("キャンセル", role: .cancel) {}
        } message: {
            Text("保存したアクセストークンをこの Mac から消します。もう一度つなぐには、トークンの入力が要ります。")
        }
    }
}
