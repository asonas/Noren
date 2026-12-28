import SwiftUI
import WebKit

@main
struct SansakuLoginCheckApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    // Changing this identifier discards access to the existing login data.
    private static let storeID = UUID(uuidString: "6A9DE571-C421-492A-9942-CE031D7389FD")!
    @State private var browser = Browser(dataStore: WKWebsiteDataStore(forIdentifier: storeID))

    var body: some Scene {
        Window("Sansaku ログイン確認", id: "login-check") {
            LoginCheckView(browser: browser)
        }
        .defaultSize(width: 1200, height: 850)
        .windowResizability(.contentMinSize)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
}

private struct LoginCheckView: View {
    let browser: Browser
    @State private var address = ""
    @State private var notice: String?
    @State private var clearing = false
    @State private var confirming = false
    @State private var clearHost = ""
    @FocusState private var addressFocused: Bool

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Button(action: navigateBack) { Image(systemName: "chevron.backward") }
                    .help("戻る").accessibilityLabel("戻る")
                    .keyboardShortcut("[", modifiers: .command).disabled(!browser.canGoBack)
                Button { notice = nil; browser.goForward() } label: { Image(systemName: "chevron.forward") }
                    .help("進む").accessibilityLabel("進む")
                    .keyboardShortcut("]", modifiers: .command).disabled(!browser.canGoForward)
                Button { notice = nil; browser.reload() } label: { Image(systemName: "arrow.clockwise") }
                    .help("再読み込み").accessibilityLabel("再読み込み")
                    .keyboardShortcut("r", modifiers: .command)
                TextField("URL", text: $address)
                    .focused($addressFocused)
                    .onSubmit {
                        guard let url = webAddress(address) else { notice = "URL を確認してください"; return }
                        notice = nil
                        addressFocused = false
                        browser.load(url)
                    }
                Button("このサイトのログインを消す") {
                    clearHost = browser.url?.host ?? ""
                    confirming = true
                }
                .disabled(browser.url?.host == nil || clearing)
            }
            .padding(8)
            if let message = browser.message ?? notice {
                Text(message).lineLimit(1).frame(maxWidth: .infinity, alignment: .leading).padding(8)
            }
            BrowserView(browser: browser)
        }
        .frame(minWidth: 800, minHeight: 600)
        .background {
            Button("") { addressFocused = true }
                .keyboardShortcut("l", modifiers: .command).opacity(0).accessibilityHidden(true)
        }
        .onChange(of: browser.url) { _, url in
            if !addressFocused { address = url?.absoluteString ?? "" }
        }
        .onChange(of: addressFocused) { _, focused in
            if !focused { address = browser.url?.absoluteString ?? address }
        }
        .task(id: notice) {
            guard notice != nil, (try? await Task.sleep(for: .seconds(6))) != nil else { return }
            notice = nil
        }
        .task {
            let start = UserDefaults.standard.string(forKey: "startURL") ?? "https://note.com/"
            if let url = webAddress(start) { browser.load(url) }
            else { notice = "開始 URL を確認してください" }
        }
        .alert("\(clearHost) のログインを消しますか?", isPresented: $confirming) {
            Button("消す", role: .destructive) {
                clearing = true
                Task {
                    let removed = await browser.clearSiteData(for: clearHost)
                    browser.message = nil
                    browser.reload()
                    notice = removed.isEmpty ? "\(clearHost) の保存データはありません" : "\(clearHost) のログインを消しました"
                    clearing = false
                }
            }
            Button("キャンセル", role: .cancel) {}
        } message: {
            Text("cookie と保存データを消します。ほかのサイトのログインは残ります。")
        }
    }

    private func navigateBack() { notice = nil; browser.goBack() }
}
