using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class ReaderModelTests
{
    [TestMethod]
    public void ReloadRefreshesFeedNames()
    {
        using var pump = new Pump(); var stub = new Stub { ServerIds = [1] };
        stub.Snapshot = Fixtures.Snapshot() with { Feeds = [new Feed { Id = 1, Title = "First", Tags = [], UnreadCount = 3 }] };
        var model = new ReaderModel(stub, stub.Snapshot);
        pump.Complete(model.Select(ItemScope.Unread)); pump.Complete(model.SelectArticle(1)); model.ToggleRead(); pump.Drain();
        Assert.AreEqual("First", model.FeedName(1)); stub.Finish(); pump.Drain();
        stub.Snapshot = Fixtures.Snapshot() with { Feeds = [new Feed { Id = 1, Title = "First", CustomTitle = "Renamed", Tags = [], UnreadCount = 0 }] };
        pump.Complete(model.Reload()); Assert.AreEqual("Renamed", model.FeedName(1));
    }

    [TestMethod]
    public void NextArticlesSkipMissingUrlsAndFollowSelection()
    {
        using var pump = new Pump();
        var stub = new Stub(); var model = new ReaderModel(stub);
        var load = model.Select(ItemScope.Unread);
        stub.Pages[0].SetResult(new ItemPage { Items = new[] { 3, 1, 2, 4, 5 }.Select(id =>
            Fixtures.Article(id, url: id is 3 or 2 or 5 ? $"https://example.invalid/{id}" : null)).ToArray() });
        pump.Complete(load);
        Assert.AreEqual(0, model.NextArticles(3).Length);
        pump.Complete(model.SelectArticle(3));
        CollectionAssert.AreEqual(new[] { 2, 5 }, model.NextArticles(3).Select(a => a.Id).ToArray());
        CollectionAssert.AreEqual(new[] { 2 }, model.NextArticles(1).Select(a => a.Id).ToArray());
        Assert.AreEqual(0, model.NextArticles(0).Length);
        pump.Complete(model.SelectArticle(5));
        Assert.AreEqual(0, model.NextArticles(3).Length);
    }

    [TestMethod]
    public void SelectionPaginationReloadAndFailure()
    {
        using var pump = new Pump();
        var stub = new Stub { Snapshot = Fixtures.Snapshot(60, order: SortOrder.Asc) };
        var model = new ReaderModel(stub);
        var events = new List<ReaderChangedEventArgs>(); model.Changed += (_, e) => events.Add(e);
        var reload = model.Reload();
        Assert.IsTrue(model.IsLoading); Assert.IsFalse(model.IsLoadingMore);
        Assert.AreEqual(new Stub.ListCall(SortOrder.Asc, null, 50, ItemScope.Unread), stub.Lists[0]);
        stub.Pages[0].SetResult(Fixtures.Page(Enumerable.Range(1, 50), "next")); pump.Complete(reload);
        Assert.IsTrue(events.Any(e => e.Kind == ReaderChange.Replaced));
        pump.Complete(model.SelectPrevious()); Assert.IsNull(model.SelectedId);
        pump.Complete(model.SelectNext()); Assert.AreEqual(1, model.SelectedId);
        pump.Complete(model.SelectPrevious()); Assert.AreEqual(1, model.SelectedId);
        pump.Complete(model.SelectArticle(45)); Assert.AreEqual(1, stub.Lists.Count);
        var select = model.SelectArticle(46); pump.Drain();
        Assert.IsTrue(model.IsLoadingMore); Assert.IsFalse(model.IsLoading);
        var duplicate = model.LoadMore();
        Assert.AreEqual(2, stub.Lists.Count);
        Assert.AreEqual("next", stub.Lists[1].Cursor);
        stub.Pages[1].SetResult(Fixtures.Page(Enumerable.Range(50, 11))); pump.Complete(select); pump.Complete(duplicate);
        Assert.AreEqual(60, model.Items.Count); Assert.AreEqual(46, model.SelectedId);
        Assert.IsTrue(events.Any(e => e.Kind == ReaderChange.Appended));
        Assert.IsFalse(model.HasMore); Assert.IsFalse(model.IsLoadingMore);
        pump.Complete(model.SelectArticle(60)); pump.Complete(model.SelectNext()); Assert.AreEqual(60, model.SelectedId);
        var refresh = model.Reload(); stub.Pages[2].SetResult(Fixtures.Page([60, 59])); pump.Complete(refresh);
        var failure = model.Reload(); stub.Pages[3].SetException(new KonpeitoException(KonpeitoError.Connection)); pump.Complete(failure);
        CollectionAssert.AreEqual(new[] { 60, 59 }, model.Items.Select(a => a.Id).ToArray());
        Assert.AreEqual(KonpeitoError.Connection, model.LastError?.Reason); Assert.IsFalse(model.IsLoading);
    }

    [TestMethod]
    public void LateReloadAndPaginationResponsesAreIgnored()
    {
        using var pump = new Pump();
        var stub = new Stub(); var model = new ReaderModel(stub);
        var old = model.Reload(); var current = model.Reload();
        stub.Pages[1].SetResult(Fixtures.Page([20], "next")); pump.Complete(current);
        stub.Pages[0].SetResult(Fixtures.Page([1])); pump.Complete(old);
        CollectionAssert.AreEqual(new[] { 20 }, model.Items.Select(a => a.Id).ToArray());
        var more = model.LoadMore(); pump.Drain();
        var next = model.Reload();
        Assert.IsTrue(model.IsLoading); Assert.IsFalse(model.IsLoadingMore);
        stub.Pages[3].SetResult(Fixtures.Page([30])); pump.Complete(next);
        stub.Pages[2].SetResult(Fixtures.Page([21])); pump.Complete(more);
        CollectionAssert.AreEqual(new[] { 30 }, model.Items.Select(a => a.Id).ToArray());
        Assert.IsFalse(model.IsLoadingMore);
    }

    [TestMethod]
    public void NextAtLastItemRetriesPaginationAndWaitsForPrefetch()
    {
        using var pump = new Pump();
        var stub = new Stub(); var model = new ReaderModel(stub);
        var load = model.Select(ItemScope.Unread); stub.Pages[0].SetResult(Fixtures.Page([1], "more")); pump.Complete(load);
        var first = model.SelectNext(); pump.Drain();
        stub.Pages[1].SetException(new KonpeitoException(KonpeitoError.RateLimited)); pump.Complete(first);
        Assert.AreEqual(1, model.SelectedId); Assert.IsTrue(model.HasMore);
        var prefetch = model.SelectArticle(1); pump.Drain(); var next = model.SelectNext();
        Assert.AreEqual(3, stub.Lists.Count);
        stub.Pages[2].SetResult(Fixtures.Page([1, 2], "more")); pump.Complete(prefetch); pump.Complete(next);
        CollectionAssert.AreEqual(new[] { 1, 2 }, model.Items.Select(a => a.Id).ToArray());
        Assert.AreEqual(2, model.SelectedId); Assert.IsNull(model.LastError);
        Assert.IsFalse(model.HasMore);
    }

    [TestMethod]
    public void ReloadRetainsSelectionBetweenSurvivingNeighbors()
    {
        using var pump = new Pump();
        var stub = new Stub(); var model = new ReaderModel(stub);
        var load = model.Select(ItemScope.Unread); stub.Pages[0].SetResult(Fixtures.Page([1, 2, 3])); pump.Complete(load);
        pump.Complete(model.SelectArticle(2));
        var reload = model.Reload(); stub.Pages[1].SetResult(Fixtures.Page([1, 3])); pump.Complete(reload);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, model.Items.Select(a => a.Id).ToArray());
        pump.Complete(model.SelectNext()); Assert.AreEqual(3, model.SelectedId);
        reload = model.Reload(); stub.Pages[2].SetResult(Fixtures.Page([1, 3])); pump.Complete(reload);
        CollectionAssert.AreEqual(new[] { 1, 3 }, model.Items.Select(a => a.Id).ToArray());
        reload = model.Reload(); stub.Pages[3].SetResult(Fixtures.Page([1])); pump.Complete(reload);
        CollectionAssert.AreEqual(new[] { 1, 3 }, model.Items.Select(a => a.Id).ToArray());
        reload = model.Reload(); stub.Pages[4].SetResult(Fixtures.Page([9])); pump.Complete(reload);
        CollectionAssert.AreEqual(new[] { 3, 9 }, model.Items.Select(a => a.Id).ToArray());
    }

    [TestMethod]
    public void ReloadWaitsForWritesAndRetriesStaleSnapshot()
    {
        using var pump = new Pump();
        var stub = new Stub(); var model = new ReaderModel(stub, stub.Snapshot);
        var load = model.Select(ItemScope.Unread); stub.Pages[0].SetResult(Fixtures.Page([1, 2, 3])); pump.Complete(load);
        pump.Complete(model.SelectArticle(2));
        var reload = model.Reload(); model.ToggleRead(); pump.Drain();
        stub.Pages[1].SetResult(Fixtures.Page([1, 2, 3])); pump.Drain();
        Assert.AreEqual(2, stub.Lists.Count); Assert.AreEqual(2, model.UnreadCount);
        stub.Snapshot = Fixtures.Snapshot(2); stub.Finish(); pump.Drain();
        Assert.AreEqual(3, stub.Lists.Count);
        stub.Pages[2].SetResult(Fixtures.Page([1, 3])); pump.Complete(reload);
        Assert.IsTrue(model.SelectedArticle!.IsRead); Assert.AreEqual(2, model.UnreadCount);
        model.ToggleRead(); pump.Drain(); model.ToggleRead(); model.ToggleRead();
        reload = model.Reload(); pump.Drain(); Assert.AreEqual(3, stub.Lists.Count);
        stub.Finish(); pump.Drain(); Assert.AreEqual(2, stub.Writes.Count);
        stub.Snapshot = Fixtures.Snapshot(3);
        stub.Pages[3].SetResult(Fixtures.Page([1, 2, 3])); pump.Complete(reload);
        Assert.IsFalse(model.SelectedArticle!.IsRead);
    }

    [TestMethod]
    public void ReadEventsExposeOptimisticChangeAndRollback()
    {
        using var pump = new Pump();
        var stub = new Stub { ServerIds = [1, 2, 3] }; var model = new ReaderModel(stub, stub.Snapshot);
        pump.Complete(model.Select(ItemScope.Unread)); pump.Complete(model.SelectArticle(2));
        var events = new List<ReaderChangedEventArgs>(); model.Changed += (_, e) => events.Add(e);
        model.ToggleRead(); pump.Drain();
        Assert.AreEqual(2, model.UnreadCount);
        Assert.IsTrue(events.Any(e => e.Kind == ReaderChange.ReadChanged && e.ArticleId == 2));
        stub.Finish(new KonpeitoException(KonpeitoError.RateLimited)); pump.Drain();
        Assert.AreEqual(3, model.UnreadCount); Assert.IsFalse(model.SelectedArticle!.IsRead);
        Assert.AreEqual(2, events.Count(e => e.Kind == ReaderChange.ReadChanged));
        Assert.IsFalse(events.Any(e => e.Kind is ReaderChange.Replaced or ReaderChange.Appended));
    }
}
