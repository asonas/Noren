using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class SidebarTests
{
    private static Bootstrap Snapshot(bool unreadOnly = true, int unread = 2) => Fixtures.Snapshot(unread + 2) with
    {
        Feeds = [Feed(3, 1), Feed(2, 0, 2), Feed(1, unread, 1, 2), Feed(4, 0), Feed(5, 1, 1)],
        Tags = [new() { Id = 2, Name = "second" }, new() { Id = 1, Name = "first" }, new() { Id = 3, Name = "empty" }],
        Settings = new() { DefaultSort = SortOrder.Desc, UnreadOnlyFeeds = unreadOnly }
    };
    private static Feed Feed(int id, int unread, params int[] tags) => new()
    { Id = id, Title = "feed", UnreadCount = unread, Tags = tags.Select(t => new FeedTag { Id = t }).ToArray() };
    private static void Ids(int[] expected, IEnumerable<Feed> feeds) =>
        CollectionAssert.AreEqual(expected, feeds.Select(f => f.Id).ToArray());
    private static void Tags(int[] expected, ReaderModel model) =>
        CollectionAssert.AreEqual(expected, model.SidebarTags.Select(t => t.Id).ToArray());

    [TestMethod]
    public void SidebarPreservesServerOrderAndFiltersUnread()
    {
        var all = new ReaderModel(new Stub(), Snapshot(false));
        Tags([2, 1, 3], all); Ids([2, 1], all.SectionFeeds(2));
        Ids([1, 5], all.SectionFeeds(1)); Ids([3, 4], all.SectionFeeds(null));
        var unread = new ReaderModel(new Stub(), Snapshot());
        Tags([2, 1], unread); Ids([1], unread.SectionFeeds(2));
        Ids([1, 5], unread.SectionFeeds(1)); Ids([3], unread.SectionFeeds(null));
    }

    [TestMethod]
    public void SidebarKeepsOpenFeedAndTagAtZeroUnread()
    {
        using var pump = new Pump(); var stub = new Stub(); var model = new ReaderModel(stub, Snapshot(unread: 0));
        foreach (var scope in new[] { ItemScope.ForFeed(1), ItemScope.ForTag(2), ItemScope.ForFeed(4), ItemScope.Unread })
        {
            var select = model.Select(scope); stub.Pages[^1].SetResult(Fixtures.Page([])); pump.Complete(select);
            Ids(scope == ItemScope.ForFeed(1) ? [1, 5] : [5], model.SectionFeeds(1));
            Ids(scope == ItemScope.ForFeed(1) ? [1] : [], model.SectionFeeds(2));
            Tags(scope == ItemScope.ForFeed(1) || scope == ItemScope.ForTag(2) ? [2, 1] : [1], model);
            Ids(scope == ItemScope.ForFeed(4) ? [3, 4] : [3], model.SectionFeeds(null));
        }
    }

    [TestMethod]
    public void ReloadAppliesSidebarSettingsAndKeepsOpenFeed()
    {
        using var pump = new Pump(); var stub = new Stub(); var model = new ReaderModel(stub, Snapshot());
        var select = model.Select(ItemScope.ForFeed(1)); stub.Pages[^1].SetResult(Fixtures.Page([])); pump.Complete(select);
        var changes = 0; model.Changed += (_, e) => { if (e.Kind == ReaderChange.StateChanged) changes++; };
        foreach (var snapshot in new[] { Snapshot(false), Snapshot(unread: 0) })
        {
            stub.Snapshot = snapshot;
            var reload = model.Reload(); stub.Pages[^1].SetResult(Fixtures.Page([])); pump.Complete(reload);
            Tags(snapshot.Settings.UnreadOnlyFeeds == true ? [2, 1] : [2, 1, 3], model);
            Ids([1, 5], model.SectionFeeds(1));
        }
        Assert.IsTrue(changes > 0);
        var leave = model.Select(ItemScope.Unread); stub.Pages[^1].SetResult(Fixtures.Page([])); pump.Complete(leave);
        Tags([1], model); Ids([5], model.SectionFeeds(1));
    }

    [TestMethod]
    public void ScopeSwitchClearsImmediatelyAndDiscardsOldListAndPagination()
    {
        using var pump = new Pump(); var stub = new Stub(); var model = new ReaderModel(stub);
        Assert.AreEqual(ItemScope.Unread, model.Scope);
        var old = model.Select(ItemScope.All);
        var current = model.Select(ItemScope.Bookmarked);
        stub.Pages[1].SetResult(Fixtures.Page([20], "next")); pump.Complete(current);
        stub.Pages[0].SetResult(Fixtures.Page([1])); pump.Complete(old);
        var more = model.LoadMore(); pump.Drain();
        var notified = false;
        model.Changed += (_, e) =>
        {
            if (e.Kind == ReaderChange.Replaced && model.Scope == ItemScope.ForTag(1))
                notified = model.Items.Count == 0 && model.SelectedId is null && !model.HasMore;
        };
        var change = model.Select(ItemScope.ForTag(1));
        Assert.IsTrue(notified); pump.Complete(model.LoadMore()); Assert.AreEqual(4, stub.Lists.Count);
        stub.Pages[2].SetResult(Fixtures.Page([21])); pump.Complete(more);
        Assert.AreEqual(0, model.Items.Count); Assert.IsTrue(model.IsLoading);
        stub.Pages[3].SetException(new KonpeitoException(KonpeitoError.Connection)); pump.Complete(change);
        pump.Complete(model.LoadMore()); Assert.AreEqual(4, stub.Lists.Count);
        var retry = model.Select(ItemScope.ForTag(1)); stub.Pages[4].SetResult(Fixtures.Page([30], "tag-next")); pump.Complete(retry);
        more = model.LoadMore(); pump.Drain();
        Assert.AreEqual(ItemScope.ForTag(1), stub.Lists[^1].Scope);
        Assert.AreEqual("tag-next", stub.Lists[^1].Cursor);
        stub.Pages[5].SetResult(Fixtures.Page([31])); pump.Complete(more);
        CollectionAssert.AreEqual(new[] { 30, 31 }, model.Items.Select(a => a.Id).ToArray());
    }

    [TestMethod]
    public void ReadCountsFollowCoalescedTogglesAndClampAtZero()
    {
        using var pump = new Pump(); var stub = new Stub();
        var model = new ReaderModel(stub, Fixtures.Snapshot(1) with { Feeds = [Feed(1, 1)] });
        var load = model.Select(ItemScope.Unread); stub.Pages[0].SetResult(Fixtures.Page([1])); pump.Complete(load);
        pump.Complete(model.SelectArticle(1));
        model.ToggleRead(); pump.Drain(); Assert.AreEqual(0, model.Feeds[0].UnreadCount);
        model.ToggleRead(); Assert.AreEqual(1, model.Feeds[0].UnreadCount);
        stub.Finish(); pump.Drain(); Assert.AreEqual(2, stub.Writes.Count);
        stub.Finish(); pump.Drain(); Assert.AreEqual(1, model.Feeds[0].UnreadCount);
        Assert.AreEqual(1, model.UnreadCount); Assert.IsFalse(model.SelectedArticle!.IsRead);
        var zero = new ReaderModel(stub, Fixtures.Snapshot(0) with { Feeds = [Feed(1, 0)] });
        load = zero.Select(ItemScope.Unread); stub.Pages[^1].SetResult(Fixtures.Page([2])); pump.Complete(load);
        pump.Complete(zero.SelectArticle(2)); zero.ToggleRead(); pump.Drain();
        Assert.AreEqual(0, zero.UnreadCount); Assert.AreEqual(0, zero.Feeds[0].UnreadCount);
        stub.Finish(); pump.Drain();
    }

    [TestMethod]
    public void RollbackAndDeferredRetryKeepFeedIdAfterScopeChange()
    {
        using var pump = new Pump(); var stub = new Stub();
        var model = new ReaderModel(stub, Fixtures.Snapshot() with { Feeds = [Feed(1, 3), Feed(9, 0)] });
        var load = model.Select(ItemScope.Unread); stub.Pages[0].SetResult(Fixtures.Page([1])); pump.Complete(load);
        pump.Complete(model.SelectArticle(1)); model.ToggleRead(); pump.Drain();
        Assert.AreEqual(2, model.Feeds[0].UnreadCount);
        var change = model.Select(ItemScope.ForFeed(9)); Assert.AreEqual(0, model.Items.Count);
        stub.Finish(new KonpeitoException(KonpeitoError.RateLimited)); pump.Drain();
        Assert.AreEqual(3, model.Feeds[0].UnreadCount); Assert.AreEqual(0, model.Feeds[1].UnreadCount);
        stub.Pages[1].SetResult(Fixtures.Page([])); pump.Complete(change);
        var retry = model.Select(ItemScope.All); pump.Drain();
        Assert.AreEqual(2, model.Feeds[0].UnreadCount); Assert.AreEqual(2, model.UnreadCount);
        stub.Finish(); pump.Drain(); stub.Pages[2].SetResult(Fixtures.Page([])); pump.Complete(retry);
        Assert.AreEqual(2, model.Feeds[0].UnreadCount); Assert.IsNull(model.WriteError);
    }
}
