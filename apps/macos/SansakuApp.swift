import SwiftUI
import WebKit

@main struct SansakuApp: App {
    @State private var updater = AppUpdater()
    @State private var connection = Connection()
    @State private var didRestore = false

    var body: some Scene {
        Window("Sansaku", id: "reader") {
            Group {
                if let model = connection.model { ReaderView(model: model).id(ObjectIdentifier(model)) }
                else { ConnectionView(connection: connection) }
            }
            .frame(minWidth: 900, minHeight: 560)
            .task {
                guard !didRestore else { return }
                didRestore = true
                await connection.restore()
            }
        }
        .commands {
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
        Settings { ConnectionView(connection: connection) }
    }
}

struct ConnectionView: View {
    @Bindable var connection: Connection
    @State private var confirmingForget = false
    var body: some View {
        Form {
            TextField("konpeito の URL", text: $connection.urlText)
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
