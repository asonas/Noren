namespace Noren.Core;

public sealed record ArticleTarget(int Id, Uri Url);
public interface IArticlePage
{
    bool IsLoading { get; }
    bool HasCommitted { get; }
    bool IsShowingArticle { get; }
    bool IsPainted { get; }
    event Action? Changed;
    void Load(Uri url);
    void Close();
}
public interface IPageStage
{
    IArticlePage Create(bool ahead);
    void Place(IArticlePage page);
    Task Raise(IArticlePage page);
    Task Cover(bool visible);
}

// All calls and page notifications belong to the UI SynchronizationContext.
public sealed class ArticlePages
{
    public const int AheadCount = 2;
    public static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan DisplayedAfter = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan KeepPreviousAhead = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan KeepPrevious = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan PaintFallback = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan SettleCheck = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan SettleLimit = TimeSpan.FromSeconds(10);
    private readonly IPageStage stage;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly List<Entry> ahead = [];
    private readonly HashSet<Entry> retiring = [];
    private TaskCompletionSource? raiseBusy;
    private CancellationTokenSource selection = new(), show = new();
    private CancellationTokenSource? previousWait;
    private Task opening = Task.CompletedTask;
    private ArticleTarget? target;
    private Entry? current, shown;
    private bool raising, previousExpired;
    private sealed class Entry(ArticleTarget target, IArticlePage page)
    {
        public ArticleTarget Target { get; } = target;
        public IArticlePage Page { get; } = page;
        public CancellationTokenSource Life { get; } = new();
        public CancellationTokenSource? DisplayWait;
        public Action? Handler;
        public bool Closed, Raising, CloseRequested, PaintWait, Fallback, Promoting, Displayed;
    }
    public ArticlePages(IPageStage stage, Func<TimeSpan, CancellationToken, Task>? delay = null)
    { this.stage = stage; this.delay = delay ?? ((duration, token) => Task.Delay(duration, token)); }
    public IArticlePage? Shown => shown?.Page;
    public IArticlePage? Current => current?.Page;
    public int? OpenedId => current?.Target.Id;
    public int? ShownId => shown?.Target.Id;
    public event Action? Changed;
    public event Action<int>? Displayed;
    private void Notify() => Changed?.Invoke();
    private async Task Cover(bool visible) { try { await stage.Cover(visible); } catch { } }
    private static bool Read(Func<bool> value) { try { return value(); } catch { return false; } }
    private static void Cancel(CancellationTokenSource? source) => source?.Cancel();
    private static async Task Wait(Task work, CancellationToken token)
    {
        var canceled = new TaskCompletionSource();
        using var registration = token.Register(() => canceled.TrySetResult());
        await Task.WhenAny(work, canceled.Task);
        token.ThrowIfCancellationRequested();
        await work;
    }

    public Task Show(ArticleTarget? target, IReadOnlyList<ArticleTarget> next)
    {
        Cancel(show); show = new();
        if (target is null)
        {
            Cancel(selection); selection = new();
            Cancel(previousWait); previousWait = null; previousExpired = false;
            this.target = null;
            var old = shown; shown = null;
            var covered = Retire(old);
            if (current != old) Release(current);
            foreach (var entry in ahead) Release(entry);
            ahead.Clear(); current = null;
            Notify();
            return covered;
        }
        var wanted = next.Where(t => t != target).Distinct().Take(AheadCount).ToArray();
        foreach (var entry in ahead.ToArray())
            if (entry.Target != target && !wanted.Contains(entry.Target)) { ahead.Remove(entry); Release(entry); }
        if (this.target != target)
        {
            Cancel(selection); selection = new();
            Cancel(current?.DisplayWait);
            if (current != shown) Release(current);
            current = null; this.target = target;
            if (!raising && shown is { } visible && visible.Target == target)
            {
                Cancel(previousWait); previousWait = null; previousExpired = false;
                current = visible;
                Cancel(visible.DisplayWait); visible.DisplayWait = null;
                visible.Displayed = false;
                opening = Task.CompletedTask;
                CheckDisplayed(visible);
                Notify();
                return Prefetch(opening, wanted, show.Token);
            }
            if (shown is null) _ = Cover(true);
            var cached = ahead.FirstOrDefault(e => e.Target == target);
            if (cached is not null) ahead.Remove(cached);
            // This deadline belongs to the first departure from Shown, not to each key press.
            if (shown is not null && previousWait is null)
            {
                previousWait = new();
                _ = ExpirePrevious(shown, cached is not null && Read(() => cached.Page.HasCommitted)
                    ? KeepPreviousAhead : KeepPrevious, previousWait.Token);
            }
            opening = Open(target, cached, selection.Token);
            Notify();
        }
        return Prefetch(opening, wanted, show.Token);
    }
    private Entry? Create(ArticleTarget value, bool isAhead)
    {
        Entry? entry = null;
        try
        {
            var created = new Entry(value, stage.Create(isAhead));
            entry = created;
            created.Handler = () => PageChanged(created);
            created.Page.Changed += created.Handler;
            return created;
        }
        catch { Release(entry); return null; }
    }
    private async Task Open(ArticleTarget value, Entry? cached, CancellationToken token)
    {
        Entry? entry = cached;
        try
        {
            if (entry is null)
            {
                await delay(OpenDelay, token); token.ThrowIfCancellationRequested();
                entry = Create(value, false);
                if (entry is null) return;
                current = entry;
                entry.Page.Load(value.Url);
            }
            else
            {
                current = entry;
                stage.Place(entry.Page);
            }
            token.ThrowIfCancellationRequested();
            PageChanged(entry); Notify();
        }
        catch
        {
            Release(entry);
            if (entry is not null && ReferenceEquals(shown, entry)) { shown = null; _ = Cover(true); }
            if (ReferenceEquals(current, entry)) { current = null; Notify(); }
        }
    }
    private void PageChanged(Entry entry)
    {
        if (entry.Closed || entry.CloseRequested) return;
        if (entry == current)
        {
            if (!entry.PaintWait && Read(() => entry.Page.HasCommitted))
            { entry.PaintWait = true; _ = Fallback(entry); }
            if (entry != shown && !entry.Promoting && Read(() => entry.Page.HasCommitted) &&
                (entry.Fallback || Read(() => entry.Page.IsPainted)))
            { entry.Promoting = true; _ = Promote(entry, selection.Token); }
            CheckDisplayed(entry);
        }
        Notify();
    }
    private async Task Fallback(Entry entry)
    {
        try
        {
            await delay(PaintFallback, entry.Life.Token);
            if (entry.Closed) return;
            entry.Fallback = true; PageChanged(entry);
        }
        catch { }
    }
    private async Task Promote(Entry entry, CancellationToken token)
    {
        TaskCompletionSource? gate = null;
        try
        {
            while (raiseBusy is { } busy) await Wait(busy.Task, token);
            token.ThrowIfCancellationRequested();
            if (entry != current || entry.Closed) return;
            gate = new(); raiseBusy = gate;
            raising = true; entry.Raising = true;
            await stage.Raise(entry.Page);
            if (token.IsCancellationRequested || entry != current || entry.CloseRequested) return;
            var old = shown;
            shown = entry;
            Cancel(previousWait); previousWait = null; previousExpired = false;
            if (old != entry) Release(old);
            _ = Cover(false); CheckDisplayed(entry); Notify();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            if (entry == current)
            {
                var old = shown; shown = null;
                _ = Retire(old);
                if (entry != old) Release(entry);
                current = null; Notify();
            }
        }
        finally
        {
            if (gate is not null)
            {
                raising = false; entry.Raising = false;
                if (entry.CloseRequested) Release(entry);
                if (previousExpired) HidePrevious();
                raiseBusy = null; gate.SetResult();
            }
        }
    }
    private async Task ExpirePrevious(Entry old, TimeSpan wait, CancellationToken token)
    {
        try
        {
            await delay(wait, token);
            if (token.IsCancellationRequested || shown != old) return;
            previousExpired = true;
            if (!raising) HidePrevious();
        }
        catch { if (!token.IsCancellationRequested) { previousExpired = true; if (!raising) HidePrevious(); } }
    }
    private void HidePrevious()
    {
        var old = shown; shown = null;
        _ = Retire(old); Notify();
    }
    private async Task Retire(Entry? entry)
    {
        if (entry is not null) retiring.Add(entry);
        try { await Cover(true); }
        finally
        {
            Release(entry);
            if (entry is not null) retiring.Remove(entry);
        }
    }
    private void CheckDisplayed(Entry entry)
    {
        if (entry != current || entry != shown || !Read(() => entry.Page.IsShowingArticle))
        { Cancel(entry.DisplayWait); entry.DisplayWait = null; return; }
        if (entry.Displayed || entry.DisplayWait is not null) return;
        entry.DisplayWait = CancellationTokenSource.CreateLinkedTokenSource(entry.Life.Token, selection.Token);
        _ = CountDisplayed(entry, entry.DisplayWait.Token);
    }
    private async Task CountDisplayed(Entry entry, CancellationToken token)
    {
        try
        {
            await delay(DisplayedAfter, token);
            if (token.IsCancellationRequested || entry != current || entry != shown || entry.Displayed ||
                !Read(() => entry.Page.IsShowingArticle)) return;
            entry.Displayed = true; Displayed?.Invoke(entry.Target.Id);
        }
        catch { }
    }
    private async Task Prefetch(Task open, ArticleTarget[] wanted, CancellationToken token)
    {
        try
        {
            await Wait(open, token);
            foreach (var value in wanted)
            {
                for (var elapsed = TimeSpan.Zero; ; elapsed += SettleCheck)
                {
                    await delay(SettleCheck, token); token.ThrowIfCancellationRequested();
                    if (!(current is { } c && Read(() => c.Page.IsLoading) || ahead.Any(e => Read(() => e.Page.IsLoading))) ||
                        elapsed + SettleCheck >= SettleLimit) break;
                }
                if (ahead.Any(e => e.Target == value)) continue;
                var entry = Create(value, true);
                if (entry is null) continue;
                ahead.Add(entry);
                try { entry.Page.Load(value.Url); }
                catch { ahead.Remove(entry); Release(entry); }
            }
        }
        catch { }
    }
    private void Release(Entry? entry)
    {
        if (entry is null || entry.Closed) return;
        entry.CloseRequested = true;
        Cancel(entry.Life); Cancel(entry.DisplayWait);
        if (entry.Raising) return; // A native presentation still owns this page until Raise returns.
        entry.Closed = true;
        try { entry.Page.Changed -= entry.Handler; } catch { }
        try { entry.Page.Close(); } catch { }
    }
    public void Close()
    {
        Cancel(show); Cancel(selection); Cancel(previousWait); previousWait = null; previousExpired = false;
        target = null;
        Release(current); Release(shown);
        foreach (var entry in retiring.ToArray()) Release(entry);
        retiring.Clear();
        foreach (var entry in ahead) Release(entry);
        ahead.Clear(); current = null; shown = null;
        _ = Cover(false); Notify();
    }
}
