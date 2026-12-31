using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class TokenDestinationTests
{
    private sealed class Tokens : ITokenStore
    {
        public Dictionary<KonpeitoServer, string> Values { get; } = [];
        public void Save(KonpeitoServer server, string token) => Values[server] = token;
        public string? Load(KonpeitoServer server) => Values.GetValueOrDefault(server);
        public bool Has(KonpeitoServer server) => Values.ContainsKey(server);
        public void Delete(KonpeitoServer server) => Values.Remove(server);
    }
    private sealed class Setting : IServerSetting { public string? Server { get; set; } }
    private sealed class Client(bool succeeds) : IKonpeitoClient
    {
        public Task<Bootstrap> Bootstrap() => succeeds ? Task.FromResult(Fixtures.Snapshot()) :
            Task.FromException<Bootstrap>(new KonpeitoException(KonpeitoError.Authentication));
        public Task<ItemPage> Items(ItemScope scope, SortOrder order = SortOrder.Desc, string? cursor = null, int limit = 50) =>
            Task.FromResult(Fixtures.Page([]));
        public Task SetRead(int id, bool read) => Task.CompletedTask;
    }
    private sealed class Setup
    {
        public Tokens Tokens { get; } = new();
        public List<(Uri Destination, string Credential)> Calls { get; } = [];
        public bool Succeeds { get; set; }
        public Connection Connection() => new(Tokens, new Setting(), (server, token) =>
        { Calls.Add((server.Origin, token)); return new Client(Succeeds); });
    }
    [TestMethod]
    public async Task ChangedDestinationCannotReuseFailedToken()
    {
        foreach (var (first, second) in new[] {
            ("http://localhost", "https://localhost"),
            ("https://first.invalid", "https://second.invalid"),
            ("https://localhost:4001", "https://localhost:4002") })
        {
            var setup = new Setup(); var connection = setup.Connection();
            connection.UrlText = first; await connection.Connect("disposable-a");
            Assert.IsTrue(setup.Calls.Count == 1, "initial transport");
            connection.UrlText = second; await connection.Connect("disposable-a");
            Assert.IsTrue(setup.Calls.Count == 1, "changed destination blocks transport");
            Assert.IsTrue(connection.Message == "アクセストークンを入力してください", "token required");
        }
    }
    [TestMethod]
    public async Task EquivalentDestinationAndPathKeepToken()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        connection.UrlText = "example.invalid"; await connection.Connect("disposable-a");
        foreach (var url in new[] { "https://example.invalid/", "https://EXAMPLE.invalid", "https://example.invalid:443" })
        {
            connection.UrlText = url; connection.CheckDestination(); await connection.Connect("disposable-a");
        }
        Assert.IsTrue(setup.Calls.Count == 4 && setup.Calls.All(c => c.Credential == "disposable-a"), "same token reused");
        foreach (var tail in new[] { "/path", "?query=yes", "/path?query=yes#part" })
        {
            connection.UrlText = "https://example.invalid" + tail;
            connection.CheckDestination(); await connection.Connect("disposable-a");
            Assert.IsTrue(setup.Calls.Count == 4, "path rejected before transport");
        }
        Assert.IsTrue(discarded == 0, "equivalent destination retained");
        connection.UrlText = "example.invalid"; await connection.Connect("disposable-a");
        Assert.IsTrue(setup.Calls.Count == 5 && setup.Calls[^1].Credential == "disposable-a", "path removal retains token");
    }
    [TestMethod]
    public async Task SameHostInUnicodeAndPunycodeKeepsToken()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        connection.UrlText = "https://münchen.invalid"; await connection.Connect("disposable-a");
        connection.UrlText = "https://xn--mnchen-3ya.invalid"; connection.CheckDestination(); await connection.Connect("disposable-a");
        Assert.IsTrue(discarded == 0 && setup.Calls.Count == 2, "same host retained");
    }
    [TestMethod]
    public async Task DiscardAllowsNewlyEnteredTokenAndOnlyHappensOnce()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        connection.UrlText = "first.invalid"; await connection.Connect("disposable-a");
        connection.UrlText = "second.invalid"; connection.CheckDestination();
        connection.UrlText = "third.invalid"; connection.CheckDestination();
        Assert.IsTrue(discarded == 1, "discard only once before next transport");
        await connection.Connect("disposable-b");
        Assert.IsTrue(setup.Calls.Count == 2 && setup.Calls[^1].Credential == "disposable-b" &&
            setup.Calls[^1].Destination == new KonpeitoServer("third.invalid").Origin, "new token reaches new destination");
    }
    [TestMethod]
    public async Task ChangedDestinationUsesItsSavedToken()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        var destination = new KonpeitoServer("second.invalid");
        setup.Tokens.Values[destination] = "disposable-saved";
        connection.UrlText = "first.invalid"; await connection.Connect("disposable-a");
        connection.UrlText = "second.invalid"; await connection.Connect("disposable-a");
        Assert.IsTrue(discarded == 1 && setup.Calls.Count == 2, "changed destination discards entered token");
        Assert.IsTrue(setup.Calls[^1].Destination == destination.Origin &&
            setup.Calls[^1].Credential == "disposable-saved", "destination saved token used");
    }
    [TestMethod]
    public async Task NoAttemptSuccessAndForgetDoNotDiscard()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        connection.UrlText = "first.invalid"; connection.CheckDestination();
        await connection.Connect("");
        connection.UrlText = "second.invalid"; connection.CheckDestination();
        Assert.IsTrue(discarded == 0, "no transport remembers nothing");
        setup.Succeeds = true; await connection.Connect("disposable-a");
        Assert.IsTrue(connection.Model is not null, "connected");
        connection.UrlText = "third.invalid"; connection.CheckDestination();
        Assert.IsTrue(discarded == 0, "success forgets destination");
        setup.Succeeds = false; await connection.Connect("disposable-b");
        connection.Forget(); connection.UrlText = "fourth.invalid"; connection.CheckDestination();
        Assert.IsTrue(discarded == 0, "forget clears destination");
    }
    [TestMethod]
    public async Task SavedTokenAttemptDoesNotRememberDestination()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        setup.Tokens.Values[new KonpeitoServer("first.invalid")] = "disposable-saved";
        connection.UrlText = "first.invalid"; await connection.Connect("");
        connection.UrlText = "second.invalid"; connection.CheckDestination();
        Assert.IsTrue(setup.Calls.Count == 1 && discarded == 0, "saved attempt remembers nothing");
    }
    [TestMethod]
    public async Task IncompleteUrlDoesNotDiscardOrForgetDestination()
    {
        var setup = new Setup(); var connection = setup.Connection(); int discarded = 0;
        connection.TokenDiscarded += () => discarded++;
        connection.UrlText = "first.invalid"; await connection.Connect("disposable-a");
        foreach (var url in new[] { "", "https://", "https://[", "https://second.invalid:99999" })
        { connection.UrlText = url; connection.CheckDestination(); }
        Assert.IsTrue(discarded == 0, "incomplete input retained");
        connection.UrlText = "second.invalid"; connection.CheckDestination();
        Assert.IsTrue(discarded == 1, "complete destination discards");
    }
}
