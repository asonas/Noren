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
        foreach (var order in new[] { SortOrder.Asc, SortOrder.Desc })
        {
            string? cursor = null; var articles = new List<Article>(); var cursors = new HashSet<string>();
            do
            {
                var page = await client.Items(order, cursor, 50);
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
                Assert.IsFalse((await client.Items(limit: 100)).Items.Any(a => a.Id == 1));
            }
            await Authentication(() => wrong.SetRead(1, false));
            Assert.AreEqual(initial.UnreadCount - 1, (await client.Bootstrap()).UnreadCount);
        }
        finally { await client.SetRead(1, false); }
        Assert.AreEqual(initial.UnreadCount, (await client.Bootstrap()).UnreadCount);
        Assert.IsTrue((await client.Items(limit: 100)).Items.Any(a => a.Id == 1));
    }
    private static async Task Authentication(Func<Task> action)
    {
        try { await action(); Assert.Fail("Expected authentication failure"); }
        catch (KonpeitoException error) { Assert.AreEqual(KonpeitoError.Authentication, error.Reason); }
    }
}
