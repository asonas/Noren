import KonpeitoAPI
import Observation

@MainActor @Observable public final class ReaderModel {
    public private(set) var feeds: [Feed] = []
    public private(set) var tags: [Tag] = []
    public private(set) var unreadCount = 0
    public private(set) var scope: ItemScope = .unread
    public private(set) var items: [Article] = []
    public private(set) var selectedID: Int?
    public private(set) var isLoading = false
    public private(set) var isLoadingMore = false
    public private(set) var lastError: KonpeitoError?
    public private(set) var order: SortOrder = .desc
    public private(set) var hasMore = false
    private let client: any KonpeitoReading
    private var generation = 0
    private var cursor: String?
    private var moreTask: Task<Void, Never>?
    private var listedScope: ItemScope?
    private var unreadOnlyFeeds = false
    public init(client: any KonpeitoReading) { self.client = client }
    public init(client: any KonpeitoReading, bootstrap: Bootstrap) {
        self.client = client
        feeds = bootstrap.feeds
        tags = bootstrap.tags
        unreadCount = bootstrap.unreadCount
        order = bootstrap.settings.defaultSort
        unreadOnlyFeeds = bootstrap.settings.unreadOnlyFeeds ?? false
    }
    // Match konpeito's web sidebar; keep open feeds and tags at zero unread so reloads preserve the selected row.
    public func sectionFeeds(_ tagID: Int?) -> [Feed] {
        feeds.filter { feed in
            let member = tagID.map { id in feed.tags.contains { $0.id == id } } ?? feed.tags.isEmpty
            return member && (!unreadOnlyFeeds || feed.unreadCount > 0 || scope == .feed(feed.id))
        }
    }
    public var sidebarTags: [Tag] {
        tags.filter { !unreadOnlyFeeds || scope == .tag($0.id) || !sectionFeeds($0.id).isEmpty }
    }
    public var selectedArticle: Article? { items.first { $0.id == selectedID } }
    public func reload() async { await replace(bootstrap: true) }
    public func select(_ scope: ItemScope) async {
        if self.scope != scope {
            items = []
            selectedID = nil
            cursor = nil
            hasMore = false
            listedScope = nil
        }
        self.scope = scope
        await replace(bootstrap: false)
    }
    private func replace(bootstrap: Bool) async {
        generation += 1
        let ticket = generation
        let requestedScope = scope
        isLoading = true
        isLoadingMore = false
        moreTask = nil
        lastError = nil
        defer { if generation == ticket { isLoading = false } }
        do {
            var snapshot: Bootstrap?
            if bootstrap { snapshot = try await client.bootstrap() }
            guard ticket == generation else { return }
            let newOrder = snapshot?.settings.defaultSort ?? order
            let page = try await client.items(scope: requestedScope, order: newOrder, cursor: nil, limit: 50)
            guard ticket == generation else { return }
            if let snapshot {
                feeds = snapshot.feeds; tags = snapshot.tags; unreadCount = snapshot.unreadCount
                unreadOnlyFeeds = snapshot.settings.unreadOnlyFeeds ?? false
            }
            order = newOrder
            items = page.items
            listedScope = requestedScope
            cursor = page.nextCursor
            hasMore = cursor != nil
            if !items.contains(where: { $0.id == selectedID }) { selectedID = nil }
        } catch { if ticket == generation { lastError = error as? KonpeitoError ?? .connection } }
    }
    public func loadMore() async {
        if let moreTask { await moreTask.value; return }
        guard !isLoading, listedScope == scope, let next = cursor else { return }
        let ticket = generation
        let task = Task { await fetchMore(next, ticket: ticket) }
        moreTask = task
        await task.value
    }
    private func fetchMore(_ next: String, ticket: Int) async {
        guard ticket == generation else { return }
        isLoadingMore = true
        defer { if ticket == generation { moreTask = nil; isLoadingMore = false } }
        do {
            let page = try await client.items(scope: scope, order: order, cursor: next, limit: 50)
            guard ticket == generation else { return }
            var ids = Set(items.map(\.id))
            items.append(contentsOf: page.items.filter { ids.insert($0.id).inserted })
            cursor = page.nextCursor == next ? nil : page.nextCursor
            hasMore = cursor != nil
            lastError = nil
        } catch { if ticket == generation { lastError = error as? KonpeitoError ?? .connection } }
    }
    public func selectArticle(_ id: Int) async {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        selectedID = id
        if index >= items.count - 5 { await loadMore() }
    }
    public func selectNext() async {
        let ticket = generation
        let current = selectedID
        if let index = items.firstIndex(where: { $0.id == current }), index == items.count - 1 { await loadMore() }
        guard ticket == generation, current == selectedID else { return }
        let next = items.firstIndex(where: { $0.id == current }).map { $0 + 1 } ?? 0
        if items.indices.contains(next) { await selectArticle(items[next].id) }
    }
    public func selectPrevious() async {
        guard let index = items.firstIndex(where: { $0.id == selectedID }), index > 0 else { return }
        await selectArticle(items[index - 1].id)
    }
}
