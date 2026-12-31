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
    public private(set) var writeError: KonpeitoError?
    public private(set) var order: SortOrder = .desc
    public private(set) var hasMore = false
    private let client: any KonpeitoReading
    private var generation = 0
    private var cursor: String?
    private var moreTask: Task<Void, Never>?
    private var listedScope: ItemScope?
    private var unreadOnlyFeeds = false
    private var autoMarkRead = false
    private var autoStopped = false
    private var judgedSelection = false
    private var writeRevision = 0
    private struct Write {
        let feedID: Int
        var confirmed: Bool
        var desired: Bool
        var task: Task<Void, Never>?
    }
    private var writes: [Int: Write] = [:]
    private var deferredWrites: [Int: Write] = [:]
    private let retryDelay: Duration
    private var nextRetryDelay: Duration
    private var retryTask: Task<Void, Never>?
    public init(client: any KonpeitoReading, retryDelay: Duration = .seconds(2)) {
        self.client = client
        self.retryDelay = retryDelay
        nextRetryDelay = retryDelay
    }
    public init(client: any KonpeitoReading, bootstrap: Bootstrap, retryDelay: Duration = .seconds(2)) {
        self.client = client
        self.retryDelay = retryDelay
        nextRetryDelay = retryDelay
        feeds = bootstrap.feeds
        tags = bootstrap.tags
        unreadCount = bootstrap.unreadCount
        order = bootstrap.settings.defaultSort
        unreadOnlyFeeds = bootstrap.settings.unreadOnlyFeeds ?? false
        autoMarkRead = bootstrap.settings.autoMarkRead == true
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
    public func nextArticles(_ count: Int) -> [Article] {
        guard count > 0, let index = items.firstIndex(where: { $0.id == selectedID }) else { return [] }
        return Array(items.dropFirst(index + 1).lazy.filter { $0.url != nil }.prefix(count))
    }
    public func reload() async { await replace(bootstrap: true) }
    public func select(_ scope: ItemScope) async {
        if self.scope != scope {
            items = []
            selectedID = nil
            judgedSelection = false
            cursor = nil
            hasMore = false
            listedScope = nil
        }
        self.scope = scope
        await replace(bootstrap: false)
    }
    private func replace(bootstrap: Bool) async {
        retryDeferredWrites()
        generation += 1
        let ticket = generation
        let requestedScope = scope
        isLoading = true
        isLoadingMore = false
        moreTask = nil
        lastError = nil
        writeError = nil
        defer { if generation == ticket { isLoading = false } }
        do {
            while true {
                await waitForWrites()
                guard ticket == generation else { return }
                let revision = writeRevision
                var snapshot: Bootstrap?
                if bootstrap { snapshot = try await client.bootstrap() }
                guard ticket == generation else { return }
                if snapshot != nil { autoStopped = false }
                let newOrder = snapshot?.settings.defaultSort ?? order
                let page = try await client.items(scope: requestedScope, order: newOrder, cursor: nil, limit: 50)
                guard ticket == generation else { return }
                if revision != writeRevision { continue }
                if let snapshot {
                    feeds = snapshot.feeds; tags = snapshot.tags; unreadCount = snapshot.unreadCount
                    unreadOnlyFeeds = snapshot.settings.unreadOnlyFeeds ?? false
                    autoMarkRead = snapshot.settings.autoMarkRead == true
                }
                order = newOrder
                var refreshed = page.items
                if let selected = selectedArticle, !refreshed.contains(where: { $0.id == selected.id }),
                   let index = items.firstIndex(where: { $0.id == selected.id }) {
                    let after = items.dropFirst(index + 1).first { old in refreshed.contains { $0.id == old.id } }
                    let before = items.prefix(index).last { old in refreshed.contains { $0.id == old.id } }
                    let position = after.flatMap { a in refreshed.firstIndex { $0.id == a.id } }
                        ?? before.flatMap { b in refreshed.firstIndex { $0.id == b.id }.map { $0 + 1 } } ?? 0
                    refreshed.insert(selected, at: position)
                }
                items = refreshed
                listedScope = requestedScope
                cursor = page.nextCursor
                hasMore = cursor != nil
                return
            }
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
        if selectedID != id { judgedSelection = false }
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
    public func toggleRead() {
        guard let article = selectedArticle else { return }
        judgedSelection = true
        setRead(article, to: !article.isRead)
    }
    public func markDisplayed(_ id: Int) {
        guard selectedID == id, !judgedSelection else { return }
        judgedSelection = true
        guard autoMarkRead, !autoStopped, let article = selectedArticle else { return }
        setRead(article, to: true)
    }
    private func update(_ id: Int, feedID: Int, from old: Bool, to read: Bool) {
        guard old != read else { return }
        if let index = items.firstIndex(where: { $0.id == id }) { items[index].isRead = read }
        let delta = read ? -1 : 1
        unreadCount = max(0, unreadCount + delta)
        if let index = feeds.firstIndex(where: { $0.id == feedID }) {
            feeds[index].unreadCount = max(0, feeds[index].unreadCount + delta)
        }
    }
    private func setRead(_ article: Article, to read: Bool) {
        deferredWrites[article.id] = nil
        guard article.isRead != read else { return }
        if deferredWrites.isEmpty { writeError = nil }
        writeRevision += 1
        update(article.id, feedID: article.feedId, from: article.isRead, to: read)
        if writes[article.id] != nil { writes[article.id]?.desired = read; return }
        writes[article.id] = Write(feedID: article.feedId, confirmed: article.isRead, desired: read)
        writes[article.id]?.task = Task { await sendRead(article.id) }
    }
    private func retryDeferredWrites() {
        retryTask?.cancel()
        retryTask = nil
        guard !deferredWrites.isEmpty else { return }
        let pending = deferredWrites
        deferredWrites.removeAll()
        for (id, write) in pending {
            let confirmed = items.first { $0.id == id }?.isRead ?? write.confirmed
            guard confirmed != write.desired else { continue }
            writeRevision += 1
            update(id, feedID: write.feedID, from: confirmed, to: write.desired)
            writes[id] = Write(feedID: write.feedID, confirmed: confirmed, desired: write.desired)
            writes[id]?.task = Task { await sendRead(id) }
        }
        writeError = nil
    }
    private func scheduleDeferredWrites() {
        guard retryTask == nil else { return }
        let delay = min(nextRetryDelay, .seconds(60))
        retryTask = Task { [weak self] in
            do { try await Task.sleep(for: delay) }
            catch { return }
            guard !Task.isCancelled else { return }
            guard let self else { return }
            self.retryTask = nil
            guard !self.deferredWrites.isEmpty else { return }
            self.nextRetryDelay = min(delay * 2, .seconds(60))
            self.retryDeferredWrites()
        }
    }
    private func sendRead(_ id: Int) async {
        defer { writes[id] = nil }
        while let write = writes[id], write.confirmed != write.desired {
            let target = write.desired
            do {
                do { try await client.setRead(id, to: target) }
                catch {
                    let reason = error as? KonpeitoError ?? .connection
                    switch reason {
                    case .connection, .httpStatus(500...599): try await client.setRead(id, to: target)
                    default: throw reason
                    }
                }
                writes[id]?.confirmed = target
                nextRetryDelay = retryDelay
                retryDeferredWrites()
            } catch {
                let reason = error as? KonpeitoError ?? .connection
                if let current = writes[id] {
                    update(id, feedID: current.feedID, from: current.desired, to: current.confirmed)
                    if current.confirmed != current.desired {
                        switch reason {
                        case .connection, .httpStatus(500...599), .rateLimited:
                            deferredWrites[id] = Write(feedID: current.feedID, confirmed: current.confirmed, desired: current.desired)
                            scheduleDeferredWrites()
                        default: break
                        }
                    }
                }
                writeError = reason
                if reason == .authentication { autoStopped = true }
                return
            }
        }
    }
    private func waitForWrites() async {
        while let task = writes.values.compactMap(\.task).first { await task.value }
    }
}
