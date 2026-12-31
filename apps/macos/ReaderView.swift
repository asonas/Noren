import SwiftUI
import WebKit
import KonpeitoAPI
import ReaderCore

struct ReaderView: View {
    let model: ReaderModel
    let handoff: PageHandoff
    let blocker: AdBlocker
    @State private var pages: ArticlePages
    init(model: ReaderModel, blocker: AdBlocker, dataStore: WKWebsiteDataStore, handoff: PageHandoff) {
        self.handoff = handoff
        self.model = model
        self.blocker = blocker
        _pages = State(initialValue: ArticlePages(dataStore: dataStore, extensions: blocker))
    }
    @AppStorage("loadsNextArticleAhead") private var loadsNextArticleAhead = true
    private var browser: Browser { pages.browser }
    private var pageURL: URL? { pages.pageURL(for: selection.current) }
    private var openedID: Int? { pages.openedID }
    private struct Selection: Equatable {
        let current: ArticlePages.Target?
        let next: [ArticlePages.Target]
    }
    private struct Loading: Equatable {
        let selection: Selection
        let aheadRevision: Int
    }
    private var selection: Selection {
        Selection(current: model.selectedArticle.flatMap { article in
            article.url.map { ArticlePages.Target(id: article.id, url: $0) }
        }, next: (loadsNextArticleAhead ? model.nextArticles(ArticlePages.aheadCount) : []).compactMap { article in
            article.url.map { ArticlePages.Target(id: article.id, url: $0) }
        })
    }
    @State private var sidebarSelection: SidebarRow? = .init(scope: .unread)
    @State private var columns = NavigationSplitViewVisibility.automatic
    @FocusState private var articlesFocused: Bool
    @Environment(\.colorScheme) private var colorScheme

    private var backdropScheme: ColorScheme {
        guard let color = pages.backdrop?.usingColorSpace(.sRGB) else { return colorScheme }
        func linear(_ value: CGFloat) -> Double {
            let value = Double(value)
            return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
        }
        let luminance = 0.2126 * linear(color.redComponent)
            + 0.7152 * linear(color.greenComponent) + 0.0722 * linear(color.blueComponent)
        return luminance < 0.179 ? .dark : .light
    }

    private struct SidebarRow: Hashable {
        let scope: ItemScope
        // Distinguish duplicate feeds so only the clicked row is selected.
        var group: Int? = nil
    }

    private var titleBarHeight: CGFloat {
        if #available(macOS 26, *) { 32 } else { 28 }
    }

    private var isSidebarHidden: Bool {
        columns == .doubleColumn || columns == .detailOnly
    }

    // Keep controls inside the columns so no window-wide toolbar covers the page.
    private var sidebarToggle: some View {
        let label = isSidebarHidden ? "サイドバーを表示" : "サイドバーを非表示"
        return Button {
            withAnimation { columns = isSidebarHidden ? .all : .doubleColumn }
        } label: {
            Image(systemName: "sidebar.leading")
                .frame(width: 28, height: 24)
                .contentShape(.rect)
        }
        .buttonStyle(.borderless)
        .help(label)
        .accessibilityLabel(label)
    }

    var body: some View {
        NavigationSplitView(columnVisibility: $columns) {
            VStack(spacing: 0) {
                HStack {
                    Spacer(minLength: 0)
                    sidebarToggle
                }
                .padding(.trailing, 8)
                .frame(height: titleBarHeight)
                // Keep column headers above the List scroll edge effect.
                .zIndex(1)
                List(selection: $sidebarSelection) {
                    Section {
                        countLabel("すべての記事").tag(SidebarRow(scope: .all))
                        countLabel("未読の記事", model.unreadCount).tag(SidebarRow(scope: .unread))
                        countLabel("ブックマークした記事").tag(SidebarRow(scope: .bookmarked))
                        countLabel("おすすめ").tag(SidebarRow(scope: .recommended))
                    }
                    ForEach(model.sidebarTags) { tag in
                        Section {
                            countLabel(tag.name).tag(SidebarRow(scope: .tag(tag.id), group: tag.id))
                            ForEach(model.sectionFeeds(tag.id)) { feed in
                                feedRow(feed).tag(SidebarRow(scope: .feed(feed.id), group: tag.id))
                            }
                        }
                        // macOS drops a section whose ID equals a row ID, and tag & feed IDs both start at 1.
                        .id("tag \(tag.id)")
                    }
                    if !model.sectionFeeds(nil).isEmpty {
                        Section {
                            countLabel("未分類").foregroundStyle(.secondary).selectionDisabled()
                            ForEach(model.sectionFeeds(nil)) { feed in
                                feedRow(feed).tag(SidebarRow(scope: .feed(feed.id)))
                            }
                        }
                    }
                }
                .onChange(of: sidebarSelection) { _, row in
                    if let row { Task { await model.select(row.scope) } }
                }
            }
            .ignoresSafeArea(.container, edges: .top)
            .toolbar(removing: .sidebarToggle)
            .navigationSplitViewColumnWidth(min: 170, ideal: 220)
        } content: {
            VStack(spacing: 0) {
                VStack(spacing: 0) {
                    HStack {
                        if isSidebarHidden { sidebarToggle }
                        Spacer(minLength: 0)
                    }
                    .padding(.leading, 74)
                    .frame(height: titleBarHeight)
                    if !model.isLoadingMore && (model.isLoading || model.lastError != nil || model.writeError != nil) {
                        HStack(spacing: 7) {
                            if model.isLoading {
                                ProgressView().controlSize(.small)
                                Text("記事を読み込み中…").foregroundStyle(.secondary)
                            } else if let error = model.lastError {
                                Text(connectionMessage(error)).foregroundStyle(.red).lineLimit(1)
                            } else if let error = model.writeError {
                                Text(writeMessage(error)).foregroundStyle(.red).lineLimit(1)
                            }
                        }
                        .font(.system(size: 12))
                        .frame(maxWidth: .infinity).frame(height: 28)
                        Divider()
                    }
                }
                .zIndex(1)
                ScrollViewReader { proxy in
                    List(selection: Binding<Int?>(get: { model.selectedID }, set: { id in
                        if let id { Task { await model.selectArticle(id) } }
                    })) {
                        ForEach(model.items) { article in
                            ArticleRow(article: article, feedName: model.feeds.first { $0.id == article.feedId }?.displayName ?? "", isHighlighted: articlesFocused && model.selectedID == article.id)
                                .padding(6).listRowSeparator(.hidden)
                                .tag(article.id).id(article.id)
                        }
                        if model.hasMore {
                            Group {
                                if model.isLoadingMore { ProgressView().controlSize(.small) }
                                else { Button("さらに読む") { Task { await model.loadMore() } } }
                            }
                            .padding(6).listRowSeparator(.hidden)
                        }
                    }
                    .focused($articlesFocused)
                    .overlay {
                        if !model.isLoading && model.lastError == nil && model.items.isEmpty {
                            Text(emptyMessage).font(.system(size: 13)).foregroundStyle(.secondary)
                                .allowsHitTesting(false)
                        }
                    }
                    .onChange(of: model.selectedID) { _, id in
                        if let id { proxy.scrollTo(id) }
                    }
                }
            }
            .ignoresSafeArea(.container, edges: .top)
            .navigationSplitViewColumnWidth(min: 230, ideal: 320)
        } detail: {
            VStack(spacing: 0) {
                if let article = model.selectedArticle {
                    if article.url == nil { placeholder(.noURL) }
                    else {
                        let canShow = openedID == article.id
                            ? browser.isPainted || pages.previous != nil
                            : pages.canShowAtOnce(article.id)
                        BrowserView(browser: browser, previous: browser.isPainted ? nil : pages.previous,
                                    focusOnDisplay: false)
                            .allowsHitTesting(canShow)
                            .accessibilityHidden(!canShow)
                            .overlay {
                                if !canShow {
                                    Color(nsColor: pages.backdrop ?? .textBackgroundColor)
                                        .overlay {
                                            if openedID != article.id || browser.isLoading { placeholder(.opening) }
                                        }
                                        .environment(\.colorScheme, backdropScheme)
                                }
                            }
                    }
                } else { placeholder(.unselected) }
                Divider()
                HStack(spacing: 10) {
                    Button { browser.goBack() } label: { Image(systemName: "chevron.left").frame(width: 22, height: 22) }
                        .help("戻る").disabled(!browser.canGoBack || openedID != model.selectedID)
                    Button { browser.goForward() } label: { Image(systemName: "chevron.right").frame(width: 22, height: 22) }
                        .help("進む").disabled(!browser.canGoForward || openedID != model.selectedID)
                    Button { browser.reload() } label: { Image(systemName: "arrow.clockwise").frame(width: 22, height: 22) }
                        .help("再読み込み").disabled(openedID == nil || openedID != model.selectedID)
                    if blocker.isReady, let host = browser.url?.host {
                        Button {
                            blocker.toggleException(host)
                            pages.reopen()
                        } label: {
                            Image(systemName: blocker.isException(host) ? "shield.slash" : "shield").frame(width: 22, height: 22)
                        }
                        .help(blocker.isException(host) ? "このサイトでも広告をブロックする" : "このサイトでは広告をブロックしない")
                        .disabled(openedID == nil || openedID != model.selectedID)
                    }
                    Text(openedID == model.selectedID ? (browser.url?.host ?? "") : "")
                        .lineLimit(1).truncationMode(.middle)
                    if browser.isLoading && openedID == model.selectedID { ProgressView().controlSize(.small) }
                    if let message = browser.message, openedID == model.selectedID {
                        Text(message).foregroundStyle(.secondary).lineLimit(1)
                    }
                    Spacer(minLength: 0)
                }
                .buttonStyle(.borderless).padding(.vertical, 4).padding(.horizontal, 8).background(.bar)
            }
            .ignoresSafeArea(.container, edges: .top)
        }
        .background(ReaderKeys(browser: browser) { action in
            if action == .next || action == .previous { articlesFocused = true }
            Task {
                switch action {
                case .next: await model.selectNext()
                case .previous: await model.selectPrevious()
                case .reload: await model.reload()
                case .toggleRead: model.toggleRead()
                case .openInBrowser:
                    if let pageURL { handoff.openInBrowser(pageURL) }
                }
            }
        })
        .task(id: openedID == model.selectedID && browser.isShowingArticle && browser.isPainted ? openedID : nil) {
            guard openedID == model.selectedID, browser.isShowingArticle, browser.isPainted, let id = openedID else { return }
            do { try await Task.sleep(for: .seconds(1)) } catch { return }
            guard !Task.isCancelled else { return }
            model.markDisplayed(id)
        }
        .task(id: Loading(selection: selection, aheadRevision: pages.aheadRevision)) {
            await pages.show(selection.current, next: selection.next)
        }
        .focusedSceneValue(\.pageURL, pageURL)
        .onChange(of: blocker.rulesRevision) { pages.reopenAhead() }
    }

    private func countLabel(_ title: String, _ count: Int = 0) -> some View {
        HStack {
            Text(title).lineLimit(1)
            Spacer()
            if count > 0 { Text(count.formatted()).foregroundStyle(.secondary).monospacedDigit() }
        }
    }

    private func feedRow(_ feed: Feed) -> some View {
        HStack(spacing: 6) {
            FeedIcon(url: feed.icon, name: feed.displayName)
            countLabel(feed.displayName, feed.unreadCount)
        }
    }

    private var emptyMessage: String {
        switch model.scope {
        case .unread: "未読の記事はありません"
        case .bookmarked: "ブックマークした記事はありません"
        case .recommended: "おすすめはまだありません"
        default: "記事はありません"
        }
    }

    private enum Placeholder { case unselected, opening, noURL }

    private func placeholder(_ state: Placeholder) -> some View {
        Group {
            switch state {
            case .unselected:
                HStack(spacing: 6) {
                    Text("j").font(.system(size: 14)).frame(width: 23, height: 23)
                        .background(.background, in: RoundedRectangle(cornerRadius: 5))
                        .overlay { RoundedRectangle(cornerRadius: 5).stroke(.separator, lineWidth: 0.5) }
                        .shadow(color: Color(nsColor: .separatorColor), radius: 0, y: 1)
                    Text("で最初の記事を開く")
                }
                .accessibilityElement(children: .ignore)
                .accessibilityLabel("j で最初の記事を開く")
            case .opening:
                HStack(spacing: 6) {
                    ProgressView().controlSize(.small)
                    Text("ページを開きます")
                }
            case .noURL:
                VStack(spacing: 8) {
                    Image(decorative: "Unlinked")
                    Text("この記事には元のページの URL がありません")
                }
            }
        }
        .font(.system(size: 13)).foregroundStyle(.secondary)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
