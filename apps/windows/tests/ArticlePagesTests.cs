using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

internal sealed class ManualClock(Pump pump)
{
    private sealed record Wait(long Due, TaskCompletionSource Completion);
    private readonly List<Wait> waits = [];
    public long Now { get; private set; }
    public async Task Delay(TimeSpan duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource();
        waits.Add(new(Now + (long)duration.TotalMilliseconds, completion));
        using var registration = token.Register(() => completion.TrySetCanceled(token));
        await completion.Task;
    }
    public void Advance(int milliseconds)
    {
        var end = Now + milliseconds;
        pump.Drain();
        while (true)
        {
            waits.RemoveAll(w => w.Completion.Task.IsCompleted);
            var next = waits.OrderBy(w => w.Due).FirstOrDefault();
            if (next is null || next.Due > end) break;
            Now = next.Due; waits.Remove(next); next.Completion.SetResult(); pump.Drain();
        }
        Now = end; pump.Drain();
    }
}

internal sealed class FakePage(List<string> log, int number) : IArticlePage
{
    public bool IsLoading { get; set; } = true;
    public bool HasCommitted { get; set; }
    public bool IsShowingArticle { get; set; }
    public bool IsPainted { get; set; }
    public event Action? Changed;
    public Action? CapturedChanged => Changed;
    public int Closes { get; private set; }
    public int Loads { get; private set; }
    public Uri? Url { get; private set; }
    public bool ThrowLoad { get; set; }
    public bool ThrowClose { get; set; }
    public void Load(Uri url)
    { Loads++; Url = url; log.Add($"load {number}"); if (ThrowLoad) throw new InvalidOperationException(); }
    public void Close()
    { Closes++; log.Add($"close {number}"); if (ThrowClose) throw new InvalidOperationException(); }
    public void Change(bool committed = true, bool painted = true, bool readable = true, bool loading = false)
    {
        HasCommitted = committed; IsPainted = painted; IsShowingArticle = readable; IsLoading = loading;
        Changed?.Invoke();
    }
}
internal sealed class FakeStage : IPageStage
{
    public List<FakePage> Pages { get; } = [];
    public List<bool> Ahead { get; } = [];
    public List<string> Log { get; } = [];
    public List<IArticlePage> Placed { get; } = [];
    public bool Covered { get; private set; }
    public TaskCompletionSource? PendingRaise;
    public TaskCompletionSource? PendingCover;
    public bool ThrowCreate { get; set; }
    public bool ResetPaintOnPlace { get; set; }
    public bool ThrowPlace { get; set; }
    public bool ThrowRaise { get; set; }
    public bool ThrowCover { get; set; }
    public bool ThrowLoad { get; set; }
    public bool ThrowClose { get; set; }
    public IArticlePage Create(bool ahead)
    {
        if (ThrowCreate) throw new InvalidOperationException();
        var page = new FakePage(Log, Pages.Count + 1) { ThrowLoad = ThrowLoad, ThrowClose = ThrowClose };
        Pages.Add(page); Ahead.Add(ahead); return page;
    }
    public void Place(IArticlePage page)
    { Placed.Add(page); if (ResetPaintOnPlace) ((FakePage)page).IsPainted = false; if (ThrowPlace) throw new InvalidOperationException(); }
    public async Task Raise(IArticlePage page)
    {
        Log.Add("raise start");
        if (ThrowRaise) throw new InvalidOperationException();
        if (PendingRaise is { } pending) await pending.Task;
        Log.Add("raise end");
    }
    public async Task Cover(bool visible)
    {
        Covered = visible; Log.Add(visible ? "cover" : "uncover");
        if (ThrowCover) throw new InvalidOperationException();
        if (visible && PendingCover is { } pending) await pending.Task;
    }
}

[TestClass]
public sealed class ArticlePagesTests
{
    private static ArticleTarget Target(int id) => new(id, new Uri($"https://example.invalid/{id}"));
    [TestMethod]
    public void DisplayIsSynchronousAndFastSelectionsCountOnlyShownPages()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); var seen = new List<int>(); pages.Displayed += seen.Add;
        _ = pages.Show(Target(1), [Target(2), Target(3)]); clock.Advance(200);
        stage.Pages[0].Change(); CollectionAssert.AreEqual(new[] { 1 }, seen);
        clock.Advance(500); stage.Pages[1].Change(); clock.Advance(500); stage.Pages[2].Change();
        _ = pages.Show(Target(2), [Target(3)]); CollectionAssert.AreEqual(new[] { 1, 2 }, seen);
        _ = pages.Show(Target(3), []); CollectionAssert.AreEqual(new[] { 1, 2, 3 }, seen);
        _ = pages.Show(Target(4), []); _ = pages.Show(Target(5), []); clock.Advance(200);
        var stale = stage.Pages[^1]; var late = stale.CapturedChanged;
        _ = pages.Show(Target(6), []); stale.Change(); late?.Invoke();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, seen); pages.Close();
    }
    [TestMethod]
    public void WhiteFallbackWaitsForPaintOrStaysUnreadWhenLeft()
    {
        foreach (var leave in new[] { false, true })
        {
            using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
            var pages = new ArticlePages(stage, clock.Delay); int count = 0; pages.Displayed += _ => count++;
            _ = pages.Show(Target(1), []); clock.Advance(200); var page = stage.Pages[0];
            page.Change(painted: false); clock.Advance(1000);
            Assert.AreSame(page, pages.Shown); Assert.IsFalse(stage.Covered); Assert.AreEqual(0, count);
            if (leave) _ = pages.Show(Target(2), []);
            page.Change(); Assert.AreEqual(leave ? 0 : 1, count); pages.Close();
        }
    }
    [TestMethod]
    public void NavigationDuringRaiseWaitsForNewDocumentAndSuccessfulRetry()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); int count = 0; pages.Displayed += _ => count++;
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.PendingRaise = new();
        var page = stage.Pages[0]; page.Change(); page.Change(committed: false, painted: false, readable: false);
        stage.PendingRaise.SetResult(); pump.Drain(); Assert.AreEqual(0, count);
        page.Change(readable: false); Assert.AreEqual(0, count);
        page.Change(committed: false, painted: false); Assert.AreEqual(0, count);
        page.Change(painted: false); Assert.AreEqual(0, count);
        page.Change(); Assert.AreEqual(1, count);
        page.Change(readable: false); page.Change(committed: false, painted: false); page.Change();
        Assert.AreEqual(1, count); pages.Close();
    }
    [TestMethod]
    public void LeavingPendingRaiseNeverDisplaysStalePage()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); int count = 0; pages.Displayed += _ => count++;
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.PendingRaise = new(); stage.Pages[0].Change();
        _ = pages.Show(Target(2), []); stage.PendingRaise.SetResult(); pump.Drain();
        Assert.AreEqual(0, count); pages.Close();
    }
    [TestMethod]
    public void ReentrantDisplayKeepsPrefetchSerial()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); int count = 0;
        pages.Displayed += id => { count++; _ = pages.Show(Target(1), [Target(3), Target(4)]); };
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        _ = pages.Show(Target(4), []); clock.Advance(100);
        _ = pages.Show(Target(1), [Target(2), Target(3)]);
        Assert.AreEqual(2, count); Assert.AreSame(stage.Pages[0], pages.Shown);
        clock.Advance(500); Assert.AreEqual(2, stage.Pages.Count); Assert.AreEqual(Target(3).Url, stage.Pages[1].Url);
        clock.Advance(1000); Assert.AreEqual(2, stage.Pages.Count);
        stage.Pages[1].Change(); clock.Advance(500); Assert.AreEqual(3, stage.Pages.Count); Assert.AreEqual(Target(4).Url, stage.Pages[2].Url);
        stage.Pages[2].Change(); clock.Advance(1000); Assert.AreEqual(3, stage.Pages.Count); pages.Close();
    }
    [TestMethod]
    public void SubscriberFailureDoesNotCloseDisplayedPage()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); int count = 0;
        pages.Displayed += _ => { count++; throw new InvalidOperationException(); };
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        Assert.AreEqual(1, count); Assert.AreSame(stage.Pages[0], pages.Shown); Assert.AreEqual(0, stage.Pages[0].Closes);
        stage.Pages[0].Change(); Assert.AreEqual(1, count); pages.Close();
    }
    [TestMethod]
    public void PreviousDeadlineWaitsForCoverPresentation()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        stage.PendingCover = new();
        _ = pages.Show(Target(2), []); clock.Advance(500);
        Assert.IsNull(pages.Shown); Assert.IsTrue(stage.Covered);
        Assert.AreEqual(0, stage.Pages[0].Closes);
        stage.PendingCover.SetResult(); pump.Drain();
        Assert.AreEqual(1, stage.Pages[0].Closes);
        pages.Close(); Assert.IsTrue(stage.Pages.All(page => page.Closes == 1));
    }
    [TestMethod]
    public void NextPageCanRaiseWhilePreviousWaitsForCover()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        stage.PendingCover = new();
        _ = pages.Show(Target(2), []); clock.Advance(500);
        stage.PendingRaise = new(); stage.Pages[1].Change();
        Assert.IsTrue(stage.Covered); Assert.AreEqual(0, stage.Pages[0].Closes);
        stage.PendingRaise.SetResult(); pump.Drain();
        Assert.AreSame(stage.Pages[1], pages.Shown); Assert.IsFalse(stage.Covered);
        Assert.AreEqual(0, stage.Pages[0].Closes);
        Assert.IsTrue(stage.Log.LastIndexOf("uncover") > stage.Log.LastIndexOf("raise end"));
        stage.PendingCover.SetResult(); pump.Drain();
        Assert.AreEqual(1, stage.Pages[0].Closes); Assert.IsFalse(stage.Covered);
        pages.Close(); Assert.IsTrue(stage.Pages.All(page => page.Closes == 1));
    }
    [TestMethod]
    public void CloseReleasesRetiringPagesBeforeCoverCompletes()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        stage.PendingCover = new();
        _ = pages.Show(Target(2), []); clock.Advance(500);
        pages.Close(); Assert.IsTrue(stage.Pages.All(page => page.Closes == 1));
        stage.PendingCover.SetResult(); pump.Drain();
        Assert.IsTrue(stage.Pages.All(page => page.Closes == 1)); Assert.IsFalse(stage.Covered);
    }
    [TestMethod]
    public void NullSelectionKeepsCoverAndWaitsBeforeClosingPrevious()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        stage.PendingCover = new();
        var clearing = pages.Show(null, []);
        Assert.IsNull(pages.Shown); Assert.IsNull(pages.Current); Assert.IsTrue(stage.Covered);
        Assert.IsFalse(clearing.IsCompleted); Assert.AreEqual(0, stage.Pages[0].Closes);
        stage.PendingCover.SetResult(); pump.Complete(clearing);
        Assert.AreEqual(1, stage.Pages[0].Closes); Assert.IsTrue(stage.Covered);
        pages.Close(); Assert.AreEqual(1, stage.Pages[0].Closes);
    }
    [TestMethod]
    public void FailedCoverStillReleasesRetiringPageOnce()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        stage.PendingCover = new();
        _ = pages.Show(Target(2), []); clock.Advance(500);
        stage.PendingCover.SetException(new InvalidOperationException()); pump.Drain();
        Assert.AreEqual(1, stage.Pages[0].Closes);
        pages.Close(); Assert.IsTrue(stage.Pages.All(page => page.Closes == 1));
    }
    [TestMethod]
    public void FailedPromotionWaitsForCoverBeforeClosingShownPage()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        stage.PendingCover = new(); stage.ThrowRaise = true;
        _ = pages.Show(Target(2), []); clock.Advance(200); stage.Pages[1].Change();
        Assert.IsNull(pages.Shown); Assert.IsNull(pages.Current); Assert.IsTrue(stage.Covered);
        Assert.AreEqual(0, stage.Pages[0].Closes); Assert.AreEqual(1, stage.Pages[1].Closes);
        stage.PendingCover.SetResult(); pump.Drain();
        Assert.AreEqual(1, stage.Pages[0].Closes);
        pages.Close(); Assert.IsTrue(stage.Pages.All(page => page.Closes == 1));
    }
    [TestMethod]
    [DataRow(100)]
    [DataRow(250)]
    public void ReturningToShownReusesPageRestartsDisplayedAndContinuesAhead(int away)
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        var displayed = new List<int>(); pages.Displayed += displayed.Add;
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        CollectionAssert.AreEqual(new[] { 1 }, displayed);
        var original = stage.Pages[0];
        _ = pages.Show(Target(2), []); clock.Advance(away);
        int count = stage.Pages.Count, logCount = stage.Log.Count;
        var back = pages.Show(Target(1), [Target(3), Target(4)]);
        CollectionAssert.AreEqual(new[] { 1, 1 }, displayed);
        Assert.AreSame(original, pages.Current); Assert.AreSame(original, pages.Shown);
        Assert.AreEqual(count, stage.Pages.Count); Assert.AreEqual(1, original.Loads);
        Assert.AreEqual(0, stage.Placed.Count);
        Assert.IsFalse(stage.Log.Skip(logCount).Any(line => line is "raise start" or "cover"));
        clock.Advance(499);
        Assert.AreSame(original, pages.Shown); Assert.AreEqual(0, original.Closes);
        Assert.IsFalse(stage.Covered);
        clock.Advance(1);
        Assert.AreEqual(Target(3).Url, stage.Pages[^1].Url);
        stage.Pages[^1].Change();
        clock.Advance(499); Assert.AreEqual(2, displayed.Count);
        clock.Advance(1); CollectionAssert.AreEqual(new[] { 1, 1 }, displayed);
        Assert.AreEqual(Target(4).Url, stage.Pages[^1].Url); pump.Complete(back);
        clock.Advance(10000);
        Assert.AreSame(original, pages.Shown); Assert.AreEqual(0, original.Closes);
        Assert.AreEqual(1, original.Loads); pages.Close();
    }
    [TestMethod]
    public void ReturningDuringRaiseUsesNormalOpeningPath()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        _ = pages.Show(Target(2), []); clock.Advance(200);
        var pending = new TaskCompletionSource(); stage.PendingRaise = pending;
        stage.Pages[1].Change();
        _ = pages.Show(Target(1), []);
        Assert.IsNull(pages.Current);
        clock.Advance(199); Assert.AreEqual(2, stage.Pages.Count);
        clock.Advance(1); Assert.AreEqual(3, stage.Pages.Count);
        Assert.AreSame(stage.Pages[2], pages.Current);
        stage.PendingRaise = null; pending.SetResult(); pump.Drain();
        stage.Pages[2].Change();
        Assert.AreSame(stage.Pages[2], pages.Shown);
        Assert.AreEqual(1, stage.Pages[0].Closes); Assert.AreEqual(1, stage.Pages[1].Closes);
        pages.Close();
    }
    [TestMethod]
    public void SharedTimingAndResponseContract()
    {
        using var document = Fixtures.Reading();
        var rules = document.RootElement;
        Assert.AreEqual(ArticlePages.AheadCount, rules.GetProperty("aheadCount").GetInt32());
        Assert.AreEqual((double)rules.GetProperty("openDelayMs").GetInt32(), ArticlePages.OpenDelay.TotalMilliseconds);
        Assert.AreEqual((double)rules.GetProperty("displayedMs").GetInt32(), ArticlePages.DisplayedAfter.TotalMilliseconds);
        foreach (var response in rules.GetProperty("responses").EnumerateArray())
        {
            using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
            var pages = new ArticlePages(stage, clock.Delay); var displayed = new List<int>(); pages.Displayed += displayed.Add;
            var show = pages.Show(Target(1), []); clock.Advance(200); pump.Complete(show);
            // The native page owns response classification; core must respect its result.
            stage.Pages[0].Change(readable: response.GetProperty("readable").GetBoolean());
            Assert.AreEqual(response.GetProperty("readable").GetBoolean() ? 1 : 0, displayed.Count);
            clock.Advance(5000);
            Assert.AreEqual(response.GetProperty("readable").GetBoolean() ? 1 : 0, displayed.Count);
            pages.Close();
        }
    }
    [TestMethod]
    public void RaiseKeepsOldPageUntilPresentationReturns()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        _ = pages.Show(Target(2), []); clock.Advance(199);
        Assert.AreSame(stage.Pages[0], pages.Shown); Assert.AreEqual(1, stage.Pages.Count);
        clock.Advance(1); stage.PendingRaise = new(); stage.Pages[1].Change();
        clock.Advance(500); Assert.AreEqual(0, stage.Pages[0].Closes); Assert.IsFalse(stage.Covered);
        stage.PendingRaise.SetResult(); pump.Drain();
        Assert.AreEqual(1, stage.Pages[0].Closes); Assert.AreSame(stage.Pages[1], pages.Shown);
        Assert.IsTrue(stage.Log.IndexOf("close 1") > stage.Log.LastIndexOf("raise end"));
        Assert.IsFalse(stage.Covered); pages.Close();
    }
    [TestMethod]
    public void RepeatedSelectionsDoNotExtendPreviousDeadlineAndLateCommitRecovers()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        var first = pages.Show(Target(2), []); clock.Advance(200);
        _ = pages.Show(Target(3), []); clock.Advance(200);
        Assert.AreEqual(1, stage.Pages[1].Closes);
        _ = pages.Show(Target(4), []); clock.Advance(99);
        Assert.AreEqual(0, stage.Pages[0].Closes);
        clock.Advance(1); Assert.IsTrue(stage.Covered); Assert.IsNull(pages.Shown);
        Assert.IsTrue(stage.Log.IndexOf("cover") < stage.Log.IndexOf("close 1"));
        clock.Advance(100); var last = stage.Pages[^1];
        last.Change(committed: false, painted: false, readable: false);
        clock.Advance(5000); Assert.IsTrue(stage.Covered); Assert.IsNull(pages.Shown);
        last.Change(painted: false); clock.Advance(999); Assert.IsNull(pages.Shown);
        clock.Advance(1); Assert.AreSame(last, pages.Shown); Assert.IsFalse(stage.Covered);
        Assert.IsTrue(stage.Pages.Take(stage.Pages.Count - 1).All(p => p.Closes == 1));
        pump.Complete(first); pages.Close(); Assert.IsTrue(stage.Pages.All(p => p.Closes == 1));
    }
    [TestMethod]
    public void FastKeysCancelUnopenedPagesAndOnlyLastSurvives()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); var tasks = new List<Task>();
        for (var id = 1; id <= 30; id++)
        {
            tasks.Add(pages.Show(Target(id), [])); clock.Advance(id % 2 == 0 ? 210 : 50);
        }
        clock.Advance(200); stage.Pages[^1].Change();
        foreach (var task in tasks) pump.Complete(task);
        Assert.AreEqual(30, pages.ShownId);
        Assert.IsTrue(stage.Pages.Take(stage.Pages.Count - 1).All(p => p.Closes == 1));
        Assert.AreEqual(0, stage.Pages[^1].Closes);
        var late = stage.Pages[^1].CapturedChanged;
        pages.Close(); pages.Close(); Assert.IsTrue(stage.Pages.All(p => p.Closes == 1));
        var changed = 0; pages.Changed += () => changed++;
        late?.Invoke(); stage.Pages[^1].Change(); Assert.IsNull(pages.Current); Assert.AreEqual(0, changed);
    }
    [TestMethod]
    public void SameTargetPreservesOpeningAndDisplayedClock()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); var displayed = new List<int>(); pages.Displayed += displayed.Add;
        _ = pages.Show(Target(1), []); clock.Advance(100); _ = pages.Show(Target(1), [Target(2)]);
        clock.Advance(100); Assert.AreEqual(1, stage.Pages.Count); stage.Pages[0].Change();
        clock.Advance(600); _ = pages.Show(Target(1), []);
        clock.Advance(399); Assert.AreEqual(1, displayed.Count);
        clock.Advance(1); CollectionAssert.AreEqual(new[] { 1 }, displayed);
        stage.Pages[0].Change(); clock.Advance(2000); Assert.AreEqual(1, displayed.Count);
        _ = pages.Show(Target(2), []); clock.Advance(200); stage.Pages[^1].Change();
        clock.Advance(999); _ = pages.Show(Target(3), []); clock.Advance(1);
        Assert.AreEqual(2, displayed.Count); pages.Close();
    }
    [TestMethod]
    public void AheadLoadsSeriallyAndReusesUncommittedPageWithoutDelay()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        var show = pages.Show(Target(1), [Target(2), Target(3), Target(4)]);
        clock.Advance(699); Assert.AreEqual(1, stage.Pages.Count);
        stage.Pages[0].Change(); clock.Advance(1); Assert.AreEqual(2, stage.Pages.Count);
        clock.Advance(500); Assert.AreEqual(2, stage.Pages.Count);
        stage.Pages[1].Change(committed: false, painted: false, loading: false);
        clock.Advance(500); Assert.AreEqual(3, stage.Pages.Count); pump.Complete(show);
        CollectionAssert.AreEqual(new[] { false, true, true }, stage.Ahead);
        var reused = stage.Pages[1]; _ = pages.Show(Target(2), [Target(3)]);
        Assert.AreSame(reused, pages.Current); Assert.AreSame(reused, stage.Placed.Single());
        Assert.AreEqual(1, reused.Loads); Assert.AreEqual(3, stage.Pages.Count);
        clock.Advance(499); Assert.AreEqual(0, stage.Pages[0].Closes);
        clock.Advance(1); Assert.AreEqual(1, stage.Pages[0].Closes); Assert.IsTrue(stage.Covered);
        reused.Change(); Assert.AreSame(reused, pages.Shown); Assert.IsFalse(stage.Covered);
        _ = pages.Show(Target(2), []); Assert.AreEqual(1, stage.Pages[2].Closes); pages.Close();
    }
    [TestMethod]
    public void CommittedAheadGetsShortDeadlineAndFallbackStartsAfterPlacement()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), [Target(2)]); clock.Advance(200); stage.Pages[0].Change();
        clock.Advance(500); stage.Pages[1].Change(painted: false); clock.Advance(2000);
        _ = pages.Show(Target(2), []); Assert.AreSame(stage.Pages[1], pages.Current);
        clock.Advance(299); Assert.AreEqual(0, stage.Pages[0].Closes);
        clock.Advance(1); Assert.IsTrue(stage.Covered); Assert.AreEqual(1, stage.Pages[0].Closes);
        clock.Advance(699); Assert.IsNull(pages.Shown);
        clock.Advance(1); Assert.AreSame(stage.Pages[1], pages.Shown); pages.Close();
    }
    [TestMethod]
    public void SettleGivesUpAtTenSecondsForEachPage()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        var show = pages.Show(Target(1), [Target(2), Target(3)]);
        clock.Advance(10199); Assert.AreEqual(1, stage.Pages.Count);
        clock.Advance(1); Assert.AreEqual(2, stage.Pages.Count);
        clock.Advance(9999); Assert.AreEqual(2, stage.Pages.Count);
        clock.Advance(1); Assert.AreEqual(3, stage.Pages.Count); pump.Complete(show); pages.Close();
    }
    [TestMethod]
    public void CancelDuringRaiseClosesStalePageAfterRaiseAndNullClosesEverything()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change();
        _ = pages.Show(Target(2), []); clock.Advance(200);
        stage.PendingRaise = new(); stage.Pages[1].Change();
        _ = pages.Show(Target(3), []); clock.Advance(200); stage.Pages[2].Change();
        Assert.AreEqual(0, stage.Pages[1].Closes);
        var pending = stage.PendingRaise!; stage.PendingRaise = null; pending.SetResult(); pump.Drain();
        Assert.AreEqual(3, pages.ShownId); Assert.AreEqual(1, stage.Pages[1].Closes);
        pump.Complete(pages.Show(null, [Target(4)])); clock.Advance(20000);
        Assert.IsNull(pages.Shown); Assert.IsNull(pages.Current); Assert.IsTrue(stage.Covered);
        Assert.IsTrue(stage.Pages.All(p => p.Closes == 1));
    }
    [TestMethod]
    public void APageWithoutCommitStaysCoveredUntilLaterCommit()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        _ = pages.Show(Target(1), []); clock.Advance(200);
        stage.Pages[0].Change(committed: false, painted: true, readable: false);
        clock.Advance(2000); Assert.IsNull(pages.Shown); Assert.IsTrue(stage.Covered);
        stage.Pages[0].Change(); Assert.AreEqual(1, pages.ShownId); Assert.IsFalse(stage.Covered); pages.Close();
    }
    [TestMethod]
    public void ReadabilityLossCancelsDisplayedUntilItIsReadableAgain()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay); var count = 0; pages.Displayed += _ => count++;
        _ = pages.Show(Target(1), []); clock.Advance(200); stage.Pages[0].Change(readable: false);
        clock.Advance(900); stage.Pages[0].Change(readable: false); clock.Advance(200);
        Assert.AreEqual(0, count); stage.Pages[0].Change(); Assert.AreEqual(1, count); clock.Advance(999); Assert.AreEqual(1, count);
        clock.Advance(1); Assert.AreEqual(1, count); stage.Pages[0].Change(readable: false);
        stage.Pages[0].Change(); clock.Advance(2000); Assert.AreEqual(1, count); pages.Close();
    }
    [TestMethod]
    public void UpdatingNextRetainsLoadingAheadAndResumesSerially()
    {
        using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
        var pages = new ArticlePages(stage, clock.Delay);
        var old = pages.Show(Target(1), [Target(2), Target(3)]);
        clock.Advance(200); stage.Pages[0].Change(); clock.Advance(500);
        var retained = stage.Pages[1]; var resumed = pages.Show(Target(1), [Target(2), Target(4)]);
        pump.Complete(old); clock.Advance(1000); Assert.AreEqual(2, stage.Pages.Count);
        retained.Change(); clock.Advance(1000); pump.Complete(resumed);
        Assert.AreEqual(3, stage.Pages.Count); Assert.AreEqual(Target(4).Url, stage.Pages[2].Url);
        Assert.AreEqual(1, retained.Loads); Assert.AreEqual(0, retained.Closes);
        _ = pages.Show(Target(2), []); Assert.AreSame(retained, pages.Current); Assert.AreSame(retained, pages.Shown);
        Assert.AreEqual(1, retained.Loads); pages.Close();
    }
    [TestMethod]
    public void StageFailuresDoNotEscapeOrKeepOldPagesForever()
    {
        foreach (var failure in new[] { "create", "load", "place", "raise", "cover", "close" })
        {
            using var pump = new Pump(); var clock = new ManualClock(pump); var stage = new FakeStage();
            var pages = new ArticlePages(stage, clock.Delay);
            _ = pages.Show(Target(1), [Target(2)]); clock.Advance(200); stage.Pages[0].Change(); clock.Advance(500);
            stage.ThrowCreate = failure == "create"; stage.ThrowLoad = failure == "load";
            stage.ThrowPlace = failure == "place"; stage.ThrowRaise = failure == "raise";
            stage.ThrowCover = failure == "cover"; stage.Pages[0].ThrowClose = failure == "close";
            var show = pages.Show(Target(failure == "place" ? 2 : 3), []);
            clock.Advance(200); stage.Pages[^1].Change(); clock.Advance(2000); pump.Complete(show);
            Assert.AreEqual(1, stage.Pages[0].Closes, failure);
            pages.Close(); Assert.IsTrue(stage.Pages.All(p => p.Closes == 1), failure);
        }
    }
}
