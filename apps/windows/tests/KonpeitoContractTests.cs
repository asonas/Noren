using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class KonpeitoContractTests
{
    [TestMethod]
    public async Task LocalSeedContract()
    {
        var url = Environment.GetEnvironmentVariable("KONPEITO_URL");
        var token = Environment.GetEnvironmentVariable("KONPEITO_TOKEN");
        if (url is null || token is null) { Assert.Inconclusive("Local konpeito environment is not set"); return; }
        var server = new KonpeitoServer(url);
        if (server.Origin.Host is not ("localhost" or "127.0.0.1"))
        { Assert.Fail("Contract tests require a local server"); return; }
        using var client = new KonpeitoClient(server, token);
        var initial = await client.Bootstrap();
        Assert.AreEqual(65, initial.UnreadCount);
        Assert.AreEqual(true, initial.Settings.UnreadOnlyFeeds);
        CollectionAssert.AreEqual(new[] { 2, 1 }, initial.Tags.Select(t => t.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "風景", "暮らし" }, initial.Tags.Select(t => t.Name).ToArray());
        foreach (var (id, count) in new[] { (1, 55), (2, 7), (3, 3), (4, 0) })
            Assert.AreEqual(count, initial.Feeds.Single(f => f.Id == id).UnreadCount);
        Assert.AreEqual("雨の日の手帖", initial.Feeds.Single(f => f.Id == 1).DisplayName);
        Assert.AreEqual(0, initial.Feeds.Single(f => f.Id == 3).Tags.Length);
        foreach (var (scope, ids) in new[]
        {
            (ItemScope.All, Enumerable.Range(1, 69).ToArray()), (ItemScope.Bookmarked, new[] { 3, 60, 66 }),
            (ItemScope.ForFeed(2), Enumerable.Range(56, 7).ToArray()), (ItemScope.ForTag(1), Enumerable.Range(1, 62).ToArray()),
            (ItemScope.ForTag(2), Enumerable.Range(1, 55).ToArray()), (ItemScope.ForFeed(4), Array.Empty<int>())
        })
        {
            string? cursor = null; var found = new List<int>(); var cursors = new HashSet<string>();
            do
            {
                var page = await client.Items(scope, cursor: cursor);
                found.AddRange(page.Items.Select(a => a.Id)); cursor = page.NextCursor;
                Assert.IsTrue(found.Count <= 70, "Unexpected pagination");
                if (cursor is not null) Assert.IsTrue(cursors.Add(cursor), "Cursor cycle");
            } while (cursor is not null);
            CollectionAssert.AreEquivalent(ids, found.ToArray());
        }
        var recommended = await client.Items(ItemScope.Recommended);
        CollectionAssert.AreEqual(new[] { 10, 57, 64 }, recommended.Items.Select(a => a.Id).ToArray());
        Assert.IsNull(recommended.NextCursor);
        using var icons = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        foreach (var feed in initial.Feeds)
        {
            if (feed.Id is not (1 or 2)) { Assert.IsNull(feed.Icon); continue; }
            var icon = feed.Icon;
            Assert.IsNotNull(icon);
            Assert.AreEqual(server.Origin.GetLeftPart(UriPartial.Authority), icon.GetLeftPart(UriPartial.Authority));
            using var request = new HttpRequestMessage(HttpMethod.Get, icon);
            Assert.IsNull(request.Headers.Authorization);
            using var response = await icons.SendAsync(request);
            Assert.AreEqual(200, (int)response.StatusCode);
            Assert.AreEqual(feed.Id == 1 ? "image/svg+xml" : "image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.IsTrue((await response.Content.ReadAsByteArrayAsync()).Length > 0);
        }
        foreach (var order in new[] { SortOrder.Asc, SortOrder.Desc })
        {
            string? cursor = null; var articles = new List<Article>(); var cursors = new HashSet<string>();
            do
            {
                var page = await client.Items(ItemScope.Unread, order, cursor, 50);
                articles.AddRange(page.Items); cursor = page.NextCursor;
                if (cursor is not null)
                {
                    Assert.IsTrue(cursors.Add(cursor), "Cursor cycle");
                    Assert.IsTrue(cursors.Count <= 5, "Unexpected pagination");
                }
            } while (cursor is not null);
            Assert.AreEqual(65, articles.Count);
            CollectionAssert.AreEquivalent(Enumerable.Range(1, 65).ToArray(), articles.Select(a => a.Id).ToArray());
            Assert.IsNull(articles.Single(a => a.Id == 65).Url);
            var sorted = order == SortOrder.Asc
                ? articles.OrderBy(a => a.PublishedAt).ThenBy(a => a.Id)
                : articles.OrderByDescending(a => a.PublishedAt).ThenByDescending(a => a.Id);
            CollectionAssert.AreEqual(sorted.Select(a => a.Id).ToArray(), articles.Select(a => a.Id).ToArray());
        }
        using var wrong = new KonpeitoClient(server, "wrong-token");
        await Authentication(async () => { _ = await wrong.Bootstrap(); });
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await client.SetRead(1, true);
                Assert.AreEqual(initial.UnreadCount - 1, (await client.Bootstrap()).UnreadCount);
                Assert.AreEqual(54, (await client.Bootstrap()).Feeds.Single(f => f.Id == 1).UnreadCount);
                Assert.IsFalse((await client.Items(ItemScope.ForFeed(1), limit: 100)).Items.Any(a => a.Id == 1));
                Assert.IsFalse((await client.Items(ItemScope.Unread, limit: 100)).Items.Any(a => a.Id == 1));
            }
            await Authentication(() => wrong.SetRead(1, false));
            Assert.AreEqual(initial.UnreadCount - 1, (await client.Bootstrap()).UnreadCount);
            Assert.AreEqual(54, (await client.Bootstrap()).Feeds.Single(f => f.Id == 1).UnreadCount);
        }
        finally { await client.SetRead(1, false); }
        Assert.AreEqual(initial.UnreadCount, (await client.Bootstrap()).UnreadCount);
        CollectionAssert.AreEqual(initial.Feeds.Select(f => f.UnreadCount).ToArray(),
            (await client.Bootstrap()).Feeds.Select(f => f.UnreadCount).ToArray());
        Assert.IsTrue((await client.Items(ItemScope.Unread, limit: 100)).Items.Any(a => a.Id == 1));
    }
    private static async Task Authentication(Func<Task> action)
    {
        try { await action(); Assert.Fail("Expected authentication failure"); }
        catch (KonpeitoException error) { Assert.AreEqual(KonpeitoError.Authentication, error.Reason); }
    }
}
