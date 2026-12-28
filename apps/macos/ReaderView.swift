import SwiftUI
import WebKit
import KonpeitoAPI
import ReaderCore

struct ReaderView: View {
    let model: ReaderModel
    // Changing this identifier discards the reader's saved site logins.
    private static let dataStoreID = UUID(uuidString: "C9F37D04-8A61-49A0-B768-B40BE8AA197E")!
    @State private var browser = Browser(dataStore: .init(forIdentifier: dataStoreID))
    @State private var openedID: Int?

    var body: some View {
        NavigationSplitView {
            List(selection: Binding<ItemScope?>(get: { model.scope }, set: { scope in
                if let scope { Task { await model.select(scope) } }
            })) {
                Section {
                    countLabel("すべての未読", model.unreadCount).tag(ItemScope.all)
                }
                Section("タグ") {
                    ForEach(model.tags) { tag in
                        countLabel(tag.name, model.unreadCount(for: tag)).tag(ItemScope.tag(tag.id))
                    }
                }
                Section("フィード") {
                    ForEach(model.feeds) { feed in
                        countLabel(feed.displayName, feed.unreadCount).tag(ItemScope.feed(feed.id))
                    }
                }
            }
            .navigationSplitViewColumnWidth(min: 170, ideal: 220)
        } content: {
            VStack(spacing: 0) {
                if let error = model.lastError {
                    Text(connectionMessage(error)).foregroundStyle(.red).lineLimit(1).padding(8)
                }
                if model.isLoading { ProgressView().controlSize(.small).padding(4) }
                ScrollViewReader { proxy in
                    List(selection: Binding<Int?>(get: { model.selectedID }, set: { id in
                        if let id { Task { await model.selectArticle(id) } }
                    })) {
                        ForEach(model.items) { article in
                            VStack(alignment: .leading, spacing: 4) {
                                Text(article.title).lineLimit(2)
                                Text(model.feeds.first { $0.id == article.feedId }?.displayName ?? "")
                                    .font(.caption).foregroundStyle(.secondary)
                                Text(Date(timeIntervalSince1970: article.publishedAt), style: .date)
                                    .font(.caption).foregroundStyle(.secondary)
                            }
                            .tag(article.id).id(article.id)
                        }
                        if model.hasMore {
                            Button("さらに読む") { Task { await model.loadMore() } }
                        }
                    }
                    .onChange(of: model.selectedID) { _, id in
                        if let id { proxy.scrollTo(id) }
                    }
                }
            }
            .navigationSplitViewColumnWidth(min: 230, ideal: 320)
        } detail: {
            VStack(spacing: 0) {
                HStack(spacing: 10) {
                    Button { browser.goBack() } label: { Image(systemName: "chevron.left") }
                        .help("戻る").disabled(!browser.canGoBack || openedID != model.selectedID)
                    Button { browser.goForward() } label: { Image(systemName: "chevron.right") }
                        .help("進む").disabled(!browser.canGoForward || openedID != model.selectedID)
                    Button { browser.reload() } label: { Image(systemName: "arrow.clockwise") }
                        .help("再読み込み").disabled(openedID == nil || openedID != model.selectedID)
                    Text(openedID == model.selectedID ? (browser.url?.host ?? "") : "")
                        .lineLimit(1).truncationMode(.middle)
                    if browser.isLoading && openedID == model.selectedID { ProgressView().controlSize(.small) }
                    if let message = browser.message, openedID == model.selectedID {
                        Text(message).foregroundStyle(.secondary).lineLimit(1)
                    }
                    Spacer(minLength: 0)
                }
                .buttonStyle(.borderless).padding(8)
                Divider()
                if let article = model.selectedArticle {
                    if article.url == nil {
                        placeholder("この記事には元のページの URL がありません")
                    } else if openedID == article.id {
                        BrowserView(browser: browser, focusOnDisplay: false)
                    } else {
                        placeholder("ページを開きます")
                    }
                } else {
                    placeholder("j で最初の記事を開く")
                }
            }
        }
        .background(ReaderKeys(browser: browser) { action in
            Task {
                switch action {
                case .next: await model.selectNext()
                case .previous: await model.selectPrevious()
                case .reload: await model.reload()
                }
            }
        })
        .task(id: model.selectedID) {
            openedID = nil
            browser.discardPages()
            guard let article = model.selectedArticle, let url = article.url else { return }
            do { try await Task.sleep(for: .milliseconds(200)) } catch { return }
            guard !Task.isCancelled, model.selectedID == article.id else { return }
            browser.openArticle(url)
            openedID = article.id
        }
    }

    private func countLabel(_ title: String, _ count: Int) -> some View {
        HStack { Text(title); Spacer(); if count > 0 { Text(count.formatted()).foregroundStyle(.secondary) } }
    }
    private func placeholder(_ text: String) -> some View {
        Text(text).foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
