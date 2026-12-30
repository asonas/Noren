using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class KonpeitoTests
{
    [TestMethod]
    public async Task ScopePathsMatchSwift()
    {
        foreach (var (scope, path) in new[]
        {
            (ItemScope.All, "/api/v1/items?stream=all&order=asc&limit=50&cursor=a%2Bb"),
            (ItemScope.Unread, "/api/v1/items?stream=unread&order=asc&limit=50&cursor=a%2Bb"),
            (ItemScope.Bookmarked, "/api/v1/items?stream=bookmarked&order=asc&limit=50&cursor=a%2Bb"),
            (ItemScope.ForFeed(2), "/api/v1/items?stream=unread&order=asc&limit=50&feed_id=2&cursor=a%2Bb"),
            (ItemScope.ForTag(3), "/api/v1/items?stream=unread&order=asc&limit=50&tag_id=3&cursor=a%2Bb"),
            (ItemScope.Recommended, "/api/v1/recommendations?limit=50")
        })
        {
            using var client = Client(new Handler((request, _) =>
            {
                Assert.AreEqual(path, request.RequestUri!.PathAndQuery);
                return Task.FromResult(Response(200, """{"items":[]}"""));
            }));
            _ = await client.Items(scope, SortOrder.Asc, "a+b");
        }
    }

    [TestMethod]
    public async Task SidebarRequiredFieldsAndNullsMatchDecodable()
    {
        const string valid = """{"feeds":[{"id":1,"title":"t","unread_count":2,"tags":[{"id":3}]}],"tags":[{"id":3,"name":"tag"}],"unread_count":2,"settings":{"default_sort":"desc"}}""";
        using (var client = Client(new Handler((_, _) => Task.FromResult(Response(200, valid)))))
        {
            var snapshot = await client.Bootstrap();
            Assert.IsNull(snapshot.Settings.UnreadOnlyFeeds);
            Assert.IsNull(snapshot.Feeds[0].SiteUrl); Assert.IsNull(snapshot.Feeds[0].Icon);
        }
        foreach (var path in new string[][]
        {
            new[] { "feeds" }, ["tags"], ["unread_count"], ["settings"],
            ["settings", "default_sort"], ["feeds", "id"], ["feeds", "title"],
            ["feeds", "unread_count"], ["feeds", "tags"], ["tags", "id"], ["tags", "name"]
        })
        {
            foreach (var missing in new[] { false, true })
            {
                var root = System.Text.Json.Nodes.JsonNode.Parse(valid)!.AsObject();
                var target = path.Length == 1 ? root : path[0] == "settings"
                    ? root["settings"]!.AsObject() : root[path[0]]![0]!.AsObject();
                if (missing) target.Remove(path[^1]); else target[path[^1]] = null;
                using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, root.ToJsonString()))));
                Assert.AreEqual(KonpeitoError.UnreadableResponse,
                    (await Failure(async () => { _ = await client.Bootstrap(); })).Reason, string.Join("/", path));
            }
        }
        foreach (var replacement in new[] { "[null]", "[{\"id\":1,\"title\":\"t\",\"unread_count\":2,\"tags\":[null]}]",
            "[{\"id\":1,\"title\":\"t\",\"unread_count\":2,\"tags\":[{}]}]" })
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(valid)!;
            root["feeds"] = System.Text.Json.Nodes.JsonNode.Parse(replacement);
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, root.ToJsonString()))));
            Assert.AreEqual(KonpeitoError.UnreadableResponse, (await Failure(async () => { _ = await client.Bootstrap(); })).Reason);
        }
    }

    [TestMethod]
    public async Task FeedIconUrlsAllowOnlyWebUrlsWithHosts()
    {
        foreach (var raw in new string?[] { null, "", "relative", "javascript:alert(1)", "file:///tmp/icon", "http://[",
            "https://example.invalid/icon.svg", "http://example.invalid/icon.png", "HTTPS://example.invalid/icon" })
        {
            var text = "{\"feeds\":[{\"id\":1,\"title\":\"t\",\"unread_count\":0,\"tags\":[],\"icon_url\":" +
                JsonSerializer.Serialize(raw) + "}],\"tags\":[],\"unread_count\":0,\"settings\":{\"default_sort\":\"desc\",\"unread_only_feeds\":true}}";
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, text))));
            var snapshot = await client.Bootstrap();
            Assert.AreEqual(true, snapshot.Settings.UnreadOnlyFeeds);
            Assert.AreEqual(raw?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true && raw != "http://[",
                snapshot.Feeds[0].Icon is not null);
        }
    }

    [TestMethod]
    public async Task FeedNamesDecodeUsingSwiftDisplayNameRule()
    {
        using var client = Client(new Handler((_, _) => Task.FromResult(Response(200,
            """{"tags":[],"unread_count":7,"settings":{"default_sort":"desc"},"feeds":[{"id":1,"title":"Original","custom_title":"Custom","unread_count":3,"tags":[]},{"id":2,"title":"Empty","custom_title":"","unread_count":2,"tags":[]},{"id":3,"title":"Null","custom_title":null,"unread_count":1,"tags":[]},{"id":4,"title":"Space","custom_title":" ","unread_count":1,"tags":[]}]}"""))));
        var bootstrap = await client.Bootstrap();
        CollectionAssert.AreEqual(new[] { "Custom", "Empty", "Null", " " }, bootstrap.Feeds.Select(f => f.DisplayName).ToArray());
        Assert.AreEqual(3, bootstrap.Feeds[0].UnreadCount);
        var model = new ReaderModel(new Stub(), bootstrap);
        Assert.AreEqual("Custom", model.FeedName(1)); Assert.AreEqual("Empty", model.FeedName(2));
        Assert.AreEqual("Null", model.FeedName(3)); Assert.AreEqual(" ", model.FeedName(4));
        Assert.AreEqual("", model.FeedName(999));
    }

    private const string Snapshot = """{"unread_count":3,"tags":[],"feeds":[],"settings":{"default_sort":"desc"}}""";
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
    private static HttpResponseMessage Response(int status, string text) => new((HttpStatusCode)status) { Content = new StringContent(text) };
    private static KonpeitoClient Client(HttpMessageHandler handler) => new(new KonpeitoServer("https://example.invalid"), "private-token", handler);
    private static async Task<KonpeitoException> Failure(Func<Task> action)
    {
        try { await action(); }
        catch (KonpeitoException error) { return error; }
        throw new AssertFailedException("Expected KonpeitoException");
    }

    [TestMethod]
    public void Servers()
    {
        foreach (var input in new[] { "example.invalid", "https://example.invalid/", "http://localhost:5199", "http://127.0.0.1:5199" })
            _ = new KonpeitoServer(input);
        foreach (var input in new[] { "", "http://example.invalid", "https://user:pass@example.invalid", "https://@example.invalid",
            "https://example.invalid/a", "https://example.invalid?x", "https://example.invalid#x", "https://example.invalid?",
            "https://example.invalid#", "ftp://localhost", "http://localhost.evil.invalid", "http://[::1]", "https://example.invalid:0",
            "https://example.invalid:65536", "https://example.invalid/a/..", "https://exa%6dple.invalid" })
        {
            try { _ = new KonpeitoServer(input); Assert.Fail("Accepted " + input); }
            catch (KonpeitoException error) { Assert.AreEqual(KonpeitoError.UnreadableResponse, error.Reason); }
        }
        Assert.AreEqual(new KonpeitoServer("example.invalid"), new KonpeitoServer("  EXAMPLE.invalid:443/\n"));
        Assert.AreEqual(new KonpeitoServer("http://localhost"), new KonpeitoServer("http://LOCALHOST:80/"));
        Assert.AreNotEqual(new KonpeitoServer("example.invalid"), new KonpeitoServer("example.invalid:8443"));
    }

    [TestMethod]
    public async Task RequestHeadersPathsAndBody()
    {
        var calls = 0;
        using var client = Client(new Handler(async (request, cancellation) =>
        {
            Assert.AreEqual("Bearer private-token", request.Headers.Authorization?.ToString());
            Assert.IsTrue(request.Headers.CacheControl?.NoCache == true);
            Assert.IsTrue(request.Headers.CacheControl?.NoStore == true);
            Assert.IsFalse(request.Headers.Contains("Cookie"));
            var uri = request.RequestUri!;
            switch (calls++)
            {
                case 0:
                    Assert.AreEqual(HttpMethod.Get, request.Method);
                    Assert.AreEqual("/api/v1/bootstrap", uri.PathAndQuery);
                    return Response(200, Snapshot);
                case 1:
                    Assert.AreEqual("/api/v1/items?stream=unread&order=asc&limit=17&cursor=a%2Bb%2F%3D", uri.PathAndQuery);
                    return Response(200, """{"items":[],"next_cursor":"next"}""");
                default:
                    Assert.AreEqual(HttpMethod.Post, request.Method);
                    Assert.AreEqual("/api/v1/items/read", uri.PathAndQuery);
                    Assert.AreEqual("application/json", request.Content!.Headers.ContentType?.MediaType);
                    Assert.IsTrue(cancellation.CanBeCanceled);
                    using (var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellation)))
                    {
                        CollectionAssert.AreEqual(new[] { 7 }, body.RootElement.GetProperty("ids").EnumerateArray().Select(v => v.GetInt32()).ToArray());
                        Assert.AreEqual(calls == 3, body.RootElement.GetProperty("read").GetBoolean());
                    }
                    return Response(200, "not JSON");
            }
        }));
        var snapshot = await client.Bootstrap();
        Assert.AreEqual(SortOrder.Desc, snapshot.Settings.DefaultSort);
        Assert.IsNull(snapshot.Settings.AutoMarkRead);
        Assert.AreEqual("next", (await client.Items(ItemScope.Unread, SortOrder.Asc, "a+b/=", 17)).NextCursor);
        await client.SetRead(7, true); await client.SetRead(7, false);
        Assert.AreEqual(4, calls);
    }

    [TestMethod]
    public async Task StatusErrorsAndPrivacy()
    {
        foreach (var status in new[] { 200, 302, 401, 403, 429, 500, 503 })
        {
            var count = 0;
            using var client = Client(new Handler((_, _) =>
            {
                count++;
                var response = Response(status, "private-token");
                response.Headers.Location = new Uri("https://other.invalid/?private-token");
                return Task.FromResult(response);
            }));
            var error = await Failure(async () => { _ = await client.Bootstrap(); });
            Assert.AreEqual(status switch { 200 => KonpeitoError.UnreadableResponse, 401 => KonpeitoError.Authentication,
                429 => KonpeitoError.RateLimited, _ => KonpeitoError.HttpStatus }, error.Reason);
            Assert.AreEqual(status is 200 or 401 or 429 ? (int?)null : status, error.StatusCode);
            Assert.IsFalse(error.ToString().Contains("private-token", StringComparison.Ordinal));
            Assert.IsNull(error.InnerException);
            Assert.AreEqual(1, count);
            if (status != 200)
            {
                var write = await Failure(() => client.SetRead(1, true));
                Fixtures.ErrorEqual(error, write);
            }
        }
        foreach (var failure in new Exception[] { new HttpRequestException("private-token"), new TaskCanceledException("private-token") })
        {
            using var client = Client(new Handler((_, _) => Task.FromException<HttpResponseMessage>(failure)));
            var error = await Failure(async () => { _ = await client.Items(ItemScope.Unread); });
            Assert.AreEqual(KonpeitoError.Connection, error.Reason);
            Assert.IsFalse(error.ToString().Contains("private-token", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task RequiredFieldsAndUnsafeUrls()
    {
        foreach (var text in new[] { "{}", "null", "{", """{"tags":[],"unread_count":1,"feeds":[]}""", """{"tags":[],"feeds":[],"settings":{"default_sort":"desc"}}""",
            """{"tags":[],"unread_count":1,"feeds":[],"settings":{}}""", """{"tags":[],"unread_count":1,"feeds":[],"settings":null}""",
            """{"tags":[],"unread_count":1,"feeds":[],"settings":{"default_sort":"future"}}""",
            """{"tags":[],"unread_count":1,"feeds":[],"settings":{"default_sort":0}}""",
            """{"tags":[],"unread_count":1,"feeds":[],"settings":{"default_sort":"DESC"}}""" })
        {
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, text))));
            Assert.AreEqual(KonpeitoError.UnreadableResponse, (await Failure(async () => { _ = await client.Bootstrap(); })).Reason);
        }
        foreach (var text in new[] { "{}", "null", """{"items":null}""", """{"items":[null]}""",
            """{"items":[{"id":1,"feed_id":1,"title":null,"published_at":1}]}""" })
        {
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, text))));
            Assert.AreEqual(KonpeitoError.UnreadableResponse, (await Failure(async () => { _ = await client.Items(ItemScope.Unread); })).Reason);
        }
        foreach (var field in new[] { "id", "feed_id", "title", "published_at" })
        {
            var fields = new Dictionary<string, object> { ["id"] = 1, ["feed_id"] = 1, ["title"] = "t", ["published_at"] = 1 };
            fields.Remove(field);
            var text = "{\"items\":[" + JsonSerializer.Serialize(fields) + "]}";
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, text))));
            Assert.AreEqual(KonpeitoError.UnreadableResponse, (await Failure(async () => { _ = await client.Items(ItemScope.Unread); })).Reason);
        }
        foreach (var raw in new string?[] { null, "javascript:alert(1)", "relative", "http://[", "file:///tmp/a", "https://example.invalid/a", "http://example.invalid/a" })
        {
            var text = "{\"items\":[{\"id\":1,\"feed_id\":1,\"title\":\"t\",\"published_at\":1,\"url\":" + JsonSerializer.Serialize(raw) + "}]}";
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, text))));
            var page = await client.Items(ItemScope.Unread);
            Assert.AreEqual(raw?.StartsWith("http", StringComparison.Ordinal) == true && raw != "http://[", page.Items[0].Url is not null);
            Assert.IsFalse(page.Items[0].IsRead);
            Assert.IsNull(page.NextCursor);
        }
        foreach (var read in new[] { false, true })
        {
            var text = "{\"items\":[{\"id\":1,\"feed_id\":1,\"title\":\"t\",\"published_at\":1,\"is_read\":" + (read ? "true" : "false") + "}]}";
            using var client = Client(new Handler((_, _) => Task.FromResult(Response(200, text))));
            Assert.AreEqual(read, (await client.Items(ItemScope.Unread)).Items[0].IsRead);
        }
        using var nullRead = Client(new Handler((_, _) => Task.FromResult(Response(200,
            """{"items":[{"id":1,"feed_id":1,"title":"t","published_at":1,"is_read":null}]}"""))));
        Assert.IsFalse((await nullRead.Items(ItemScope.Unread)).Items[0].IsRead);
    }

    [TestMethod]
    public async Task DefaultTransportDoesNotRedirectOrStoreCookies()
    {
        using var source = new TcpListener(IPAddress.Loopback, 0);
        using var destination = new TcpListener(IPAddress.Loopback, 0);
        source.Start(); destination.Start();
        var sourcePort = ((IPEndPoint)source.LocalEndpoint).Port;
        var destinationPort = ((IPEndPoint)destination.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new KonpeitoClient(new KonpeitoServer($"http://127.0.0.1:{sourcePort}"), "private-token");
        async Task<string> Exchange(int status, string extra)
        {
            using var connection = await source.AcceptTcpClientAsync(deadline.Token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            var headers = new List<string>();
            while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line) headers.Add(line);
            var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\n{extra}Content-Length: {Snapshot.Length}\r\nConnection: close\r\n\r\n{Snapshot}");
            await stream.WriteAsync(bytes, deadline.Token);
            return string.Join("\n", headers);
        }
        var redirect = Exchange(302, $"Location: http://127.0.0.1:{destinationPort}/stolen\r\n");
        var error = await Failure(async () => { _ = await client.Bootstrap(); }).WaitAsync(deadline.Token);
        Assert.AreEqual(302, error.StatusCode);
        Assert.IsTrue((await redirect).Contains("Bearer private-token", StringComparison.Ordinal));
        Assert.IsFalse(destination.Pending());
        var cookie = Exchange(200, "Set-Cookie: session=secret; Path=/\r\n");
        _ = await client.Bootstrap(); _ = await cookie;
        var second = Exchange(200, "");
        _ = await client.Bootstrap();
        Assert.IsFalse((await second).Contains("Cookie:", StringComparison.OrdinalIgnoreCase));
    }
}
