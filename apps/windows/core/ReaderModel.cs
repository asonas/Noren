namespace Noren.Core;

public enum ReaderChange { Replaced, Appended, ReadChanged, StateChanged }
public sealed class ReaderChangedEventArgs(ReaderChange kind, int? articleId = null) : EventArgs
{
    public ReaderChange Kind { get; } = kind;
    public int? ArticleId { get; } = articleId;
}

public sealed class ReaderModel
{
    // The UI owns this model; calls and continuations must use its SynchronizationContext.
    private readonly IKonpeitoClient client;
    private Dictionary<int, string> feedNames = [];
    public string FeedName(int feedId) => feedNames.GetValueOrDefault(feedId, "");
    private List<Article> items = [];
    private List<Feed> feeds = [];
    private Tag[] tags = [];
    private bool unreadOnlyFeeds;
    public IReadOnlyList<Feed> Feeds => feeds.AsReadOnly();
    public ItemScope Scope { get; private set; } = ItemScope.Unread;
    public Feed[] SectionFeeds(int? tagId) => feeds.Where(f =>
        (tagId is { } id ? f.Tags.Any(t => t.Id == id) : f.Tags.Length == 0) &&
        (!unreadOnlyFeeds || f.UnreadCount > 0 || Scope == ItemScope.ForFeed(f.Id))).ToArray();
    public Tag[] SidebarTags => tags.Where(t => !unreadOnlyFeeds || Scope == ItemScope.ForTag(t.Id) ||
        SectionFeeds(t.Id).Length > 0).ToArray();
    public IReadOnlyList<Article> Items => items.AsReadOnly();
    public int UnreadCount { get; private set; }
    public int? SelectedId { get; private set; }
    public Article? SelectedArticle => items.Find(a => a.Id == SelectedId);
    public bool IsLoading { get; private set; }
    public bool IsLoadingMore { get; private set; }
    public bool HasMore => cursor is not null;
    public SortOrder Order { get; private set; } = SortOrder.Desc;
    public KonpeitoException? LastError { get; private set; }
    public KonpeitoException? WriteError { get; private set; }
    public event EventHandler<ReaderChangedEventArgs>? Changed;
    private void Notify(ReaderChange kind = ReaderChange.StateChanged, int? id = null) =>
        Changed?.Invoke(this, new ReaderChangedEventArgs(kind, id));
    private int generation, writeRevision;
    private string? cursor;
    private ItemScope? listedScope;
    private bool autoMarkRead, autoStopped, judgedSelection;
    private Task? moreTask;
    private sealed class Write(int feedId, bool confirmed, bool desired)
    {
        public int FeedId = feedId;
        public bool Confirmed = confirmed;
        public bool Desired = desired;
        public Task Task = System.Threading.Tasks.Task.CompletedTask;
    }
    private readonly Dictionary<int, Write> writes = [];
    private readonly Dictionary<int, Write> deferred = [];
    public ReaderModel(IKonpeitoClient client, Bootstrap? bootstrap = null)
    {
        this.client = client;
        if (bootstrap is not null) Apply(bootstrap);
    }
    private void Apply(Bootstrap snapshot)
    {
        feeds = snapshot.Feeds.ToList(); tags = snapshot.Tags;
        unreadOnlyFeeds = snapshot.Settings.UnreadOnlyFeeds == true;
        feedNames = snapshot.Feeds.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First().DisplayName);
        UnreadCount = snapshot.UnreadCount;
        Order = snapshot.Settings.DefaultSort;
        autoMarkRead = snapshot.Settings.AutoMarkRead == true;
    }
    public Article[] NextArticles(int count)
    {
        var index = items.FindIndex(a => a.Id == SelectedId);
        if (count <= 0 || index < 0) return [];
        return items.Skip(index + 1).Where(a => a.Url is not null).Take(count).ToArray();
    }
    public Task Reload() => Replace(true);
    public Task Select(ItemScope scope)
    {
        if (Scope != scope)
        {
            items = []; SelectedId = null; judgedSelection = false;
            cursor = null; listedScope = null;
            Scope = scope;
            Notify(ReaderChange.Replaced);
        }
        return Replace(false);
    }
    private async Task Replace(bool bootstrap)
    {
        RetryDeferred();
        var ticket = ++generation;
        var requestedScope = Scope;
        IsLoading = true; IsLoadingMore = false; moreTask = null;
        LastError = null; WriteError = null; Notify();
        try
        {
            while (true)
            {
                while (writes.Count > 0) await writes.Values.First().Task;
                if (ticket != generation) return;
                var revision = writeRevision;
                var snapshot = bootstrap ? await client.Bootstrap() : null;
                if (ticket != generation) return;
                if (snapshot is not null) autoStopped = false;
                var order = snapshot?.Settings.DefaultSort ?? Order;
                var page = await client.Items(requestedScope, order);
                if (ticket != generation) return;
                if (revision != writeRevision) continue;
                if (snapshot is not null) Apply(snapshot);
                Order = order;
                var refreshed = page.Items.ToList();
                if (SelectedArticle is { } selected && !refreshed.Any(a => a.Id == selected.Id))
                {
                    var index = items.FindIndex(a => a.Id == selected.Id);
                    var after = items.Skip(index + 1).FirstOrDefault(a => refreshed.Any(b => a.Id == b.Id));
                    var before = items.Take(index).LastOrDefault(a => refreshed.Any(b => a.Id == b.Id));
                    var position = after is not null ? refreshed.FindIndex(a => a.Id == after.Id)
                        : before is not null ? refreshed.FindIndex(a => a.Id == before.Id) + 1 : 0;
                    refreshed.Insert(position, selected);
                }
                items = refreshed; listedScope = requestedScope; cursor = page.NextCursor;
                Notify(ReaderChange.Replaced); return;
            }
        }
        catch (Exception error) { if (ticket == generation) LastError = Reason(error); }
        finally { if (ticket == generation) { IsLoading = false; Notify(); } }
    }
    public Task LoadMore()
    {
        if (moreTask is not null) return moreTask;
        if (IsLoading || listedScope != Scope || cursor is null) return Task.CompletedTask;
        // Yield before fetching so even a synchronous client cannot leave a completed task installed.
        moreTask = FetchMore(cursor, generation);
        return moreTask;
    }
    private async Task FetchMore(string next, int ticket)
    {
        await Task.Yield();
        if (ticket != generation) return;
        IsLoadingMore = true; Notify();
        try
        {
            var page = await client.Items(Scope, Order, next);
            if (ticket != generation) return;
            var ids = items.Select(a => a.Id).ToHashSet();
            items.AddRange(page.Items.Where(a => ids.Add(a.Id)));
            cursor = page.NextCursor == next ? null : page.NextCursor;
            LastError = null; Notify(ReaderChange.Appended);
        }
        catch (Exception error) { if (ticket == generation) LastError = Reason(error); }
        finally { if (ticket == generation) { moreTask = null; IsLoadingMore = false; Notify(); } }
    }
    public async Task SelectArticle(int id)
    {
        var index = items.FindIndex(a => a.Id == id);
        if (index < 0) return;
        if (SelectedId != id) judgedSelection = false;
        SelectedId = id; Notify();
        if (index >= items.Count - 5) await LoadMore();
    }
    public async Task SelectNext()
    {
        var ticket = generation; var current = SelectedId;
        var index = items.FindIndex(a => a.Id == current);
        if (index >= 0 && index == items.Count - 1) await LoadMore();
        if (ticket != generation || current != SelectedId) return;
        var next = items.FindIndex(a => a.Id == current) + 1;
        if (next < items.Count) await SelectArticle(items[next].Id);
    }
    public async Task SelectPrevious()
    {
        var index = items.FindIndex(a => a.Id == SelectedId);
        if (index > 0) await SelectArticle(items[index - 1].Id);
    }
    public void ToggleRead()
    {
        if (SelectedArticle is not { } article) return;
        judgedSelection = true; SetRead(article, !article.IsRead);
    }
    public void MarkDisplayed(int id)
    {
        if (SelectedId != id || judgedSelection) return;
        judgedSelection = true;
        if (autoMarkRead && !autoStopped && SelectedArticle is { } article) SetRead(article, true);
    }
    private void Update(int id, int feedId, bool old, bool read)
    {
        if (old == read) return;
        var index = items.FindIndex(a => a.Id == id);
        if (index >= 0) items[index] = items[index] with { IsRead = read };
        UnreadCount = Math.Max(0, UnreadCount + (read ? -1 : 1));
        var feedIndex = feeds.FindIndex(f => f.Id == feedId);
        if (feedIndex >= 0) feeds[feedIndex] = feeds[feedIndex] with
        { UnreadCount = Math.Max(0, feeds[feedIndex].UnreadCount + (read ? -1 : 1)) };
        Notify(ReaderChange.ReadChanged, id); Notify();
    }
    private void SetRead(Article article, bool read)
    {
        deferred.Remove(article.Id);
        if (article.IsRead == read) return;
        if (deferred.Count == 0) WriteError = null;
        writeRevision++; Update(article.Id, article.FeedId, article.IsRead, read);
        if (writes.TryGetValue(article.Id, out var pending)) { pending.Desired = read; return; }
        StartWrite(article.Id, article.FeedId, article.IsRead, read);
    }
    private void StartWrite(int id, int feedId, bool confirmed, bool desired)
    {
        var write = new Write(feedId, confirmed, desired);
        writes[id] = write;
        write.Task = SendRead(id);
    }
    private void RetryDeferred()
    {
        if (deferred.Count == 0) return;
        var pending = deferred.ToArray(); deferred.Clear();
        foreach (var (id, write) in pending)
        {
            var confirmed = items.Find(a => a.Id == id)?.IsRead ?? write.Confirmed;
            if (confirmed == write.Desired) continue;
            writeRevision++; Update(id, write.FeedId, confirmed, write.Desired);
            StartWrite(id, write.FeedId, confirmed, write.Desired);
        }
        WriteError = null; Notify();
    }
    private static KonpeitoException Reason(Exception error) => error as KonpeitoException ?? new(KonpeitoError.Connection);
    private static bool Retryable(KonpeitoException error) => error.Reason == KonpeitoError.Connection ||
        error.Reason == KonpeitoError.HttpStatus && error.StatusCode is >= 500 and <= 599;
    private async Task SendRead(int id)
    {
        await Task.Yield();
        try
        {
            while (writes.TryGetValue(id, out var write) && write.Confirmed != write.Desired)
            {
                var target = write.Desired;
                try
                {
                    try { await client.SetRead(id, target); }
                    catch (Exception error) when (Retryable(Reason(error))) { await client.SetRead(id, target); }
                    write.Confirmed = target; RetryDeferred();
                }
                catch (Exception error)
                {
                    var reason = Reason(error);
                    Update(id, write.FeedId, write.Desired, write.Confirmed);
                    if (write.Confirmed != write.Desired && (Retryable(reason) || reason.Reason == KonpeitoError.RateLimited))
                        deferred[id] = new Write(write.FeedId, write.Confirmed, write.Desired);
                    WriteError = reason;
                    if (reason.Reason == KonpeitoError.Authentication) autoStopped = true;
                    Notify(); return;
                }
            }
        }
        finally { writes.Remove(id); }
    }
}
