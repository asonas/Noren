using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class ConnectionTests
{
    private sealed class Tokens : ITokenStore
    {
        public Dictionary<KonpeitoServer, string> Values { get; } = [];
        public int Saves { get; private set; }
        public bool FailSave { get; set; }
        public bool FailLoad { get; set; }
        public bool FailDelete { get; set; }
        public void Save(KonpeitoServer server, string token)
        { if (FailSave) throw new Exception(token); Values[server] = token; Saves++; }
        public string? Load(KonpeitoServer server)
        { if (FailLoad) throw new Exception("private-token"); return Values.GetValueOrDefault(server); }
        public bool Has(KonpeitoServer server) => Values.ContainsKey(server);
        public void Delete(KonpeitoServer server)
        { if (FailDelete) throw new Exception("private-token"); Values.Remove(server); }
    }
    private sealed class Setting : IServerSetting
    {
        private string? server;
        public bool Fail { get; set; }
        public string? Server
        { get => server; set { if (Fail) throw new Exception("private-token"); server = value; } }
    }
    private sealed class Client : IKonpeitoClient, IDisposable
    {
        public TaskCompletionSource<Bootstrap> Snapshot { get; } = new();
        public TaskCompletionSource<ItemPage> Page { get; set; } = new();
        public TaskCompletionSource? Write { get; set; }
        public int Writes { get; private set; }
        public int Disposes { get; private set; }
        public int Lists { get; private set; }
        public Task<Bootstrap> Bootstrap() => Snapshot.Task;
        public Task<ItemPage> Items(ItemScope scope, SortOrder order = SortOrder.Desc, string? cursor = null, int limit = 50)
        { Lists++; return Page.Task; }
        public Task SetRead(int id, bool read) { Writes++; return Write?.Task ?? Task.CompletedTask; }
        public void Dispose() => Disposes++;
        public void Succeed()
        { Snapshot.SetResult(Fixtures.Snapshot()); Page.SetResult(Fixtures.Page([1, 2])); }
    }
    private sealed class Setup
    {
        public Tokens Tokens { get; } = new();
        public Setting Setting { get; } = new();
        public List<Client> Clients { get; } = [];
        public Connection Connection(bool localOnly = false) => new(Tokens, Setting, (_, _) =>
        { var client = new Client(); Clients.Add(client); return client; }, localOnly);
    }
    [TestMethod]
    public void ValidationMatchesSwiftAndNeverStartsTransport()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection();
        foreach (var url in new[] { "", "http://remote.invalid", "https://example.invalid/path", "https://user:password@example.invalid" })
        {
            connection.UrlText = url; pump.Complete(connection.Connect("private-token"));
            Assert.AreEqual("konpeito の URL を確認してください", connection.Message);
        }
        connection.UrlText = "example.invalid"; pump.Complete(connection.Connect("  \n"));
        Assert.AreEqual("アクセストークンを入力してください", connection.Message);
        foreach (var token in new[] { "bad token", "x\ny", "日本語", "a\u007fb", "a\0b" })
        {
            pump.Complete(connection.Connect(token));
            Assert.AreEqual("アクセストークンに使えない文字があります", connection.Message);
        }
        Assert.AreEqual(0, setup.Clients.Count); Assert.AreEqual(0, setup.Tokens.Saves);
        Assert.IsFalse(connection.IsConnecting); Assert.IsNull(connection.Model);
    }
    [TestMethod]
    public void AuthenticationFailureAndUnknownExceptionsDoNotExposeOrSaveToken()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection(); connection.UrlText = "example.invalid";
        var connect = connection.Connect("private-token");
        setup.Clients[0].Snapshot.SetException(new KonpeitoException(KonpeitoError.Authentication)); pump.Complete(connect);
        Assert.AreEqual("アクセストークンが正しくありません", connection.Message);
        Assert.AreEqual(0, setup.Tokens.Saves); Assert.IsFalse(connection.HasSavedConnection); Assert.IsFalse(connection.HasSavedToken);
        Assert.IsNull(connection.Model); Assert.AreEqual(1, setup.Clients[0].Disposes);
        connect = connection.Connect("private-token"); setup.Clients[1].Snapshot.SetException(new Exception("private-token")); pump.Complete(connect);
        Assert.AreEqual("konpeito につながりません", connection.Message);
        Assert.IsFalse(connection.ToString()!.Contains("private-token", StringComparison.Ordinal));
        Assert.IsFalse(typeof(Connection).GetProperties().Any(p => p.Name == "Token" || p.Name == "TokenText"));
    }
    [TestMethod]
    public void FactoryFailureCannotExposeToken()
    {
        using var pump = new Pump(); var tokens = new Tokens(); var setting = new Setting();
        var connection = new Connection(tokens, setting, (_, token) => throw new Exception(token));
        connection.UrlText = "example.invalid"; pump.Complete(connection.Connect("private-token"));
        Assert.AreEqual("konpeito につながりません", connection.Message); Assert.IsFalse(connection.IsConnecting);
        Assert.IsNull(connection.Model); Assert.AreEqual(0, tokens.Saves);
    }
    [TestMethod]
    public void SuccessWaitsForModelLoadThenRestoresAndDisposesOnReconnectAndForget()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection(); connection.UrlText = "example.invalid";
        var connect = connection.Connect(" private-token \n"); Assert.IsTrue(connection.IsConnecting);
        var duplicate = connection.Connect("another"); pump.Complete(duplicate); Assert.AreEqual(1, setup.Clients.Count);
        setup.Clients[0].Snapshot.SetResult(Fixtures.Snapshot()); pump.Drain();
        Assert.IsNotNull(connection.Model); Assert.IsFalse(connect.IsCompleted); Assert.IsTrue(connection.IsConnecting);
        setup.Clients[0].Page.SetResult(Fixtures.Page([1])); pump.Complete(connect);
        Assert.AreEqual(1, connection.Model.Items.Count); Assert.IsNull(connection.Message);
        Assert.IsTrue(connection.HasSavedConnection); Assert.IsTrue(connection.HasSavedToken); Assert.IsFalse(connection.IsConnecting);
        Assert.AreEqual("https://example.invalid/", setup.Setting.Server);
        Assert.AreEqual("private-token", setup.Tokens.Values.Single().Value);
        connection.UrlText = "other.invalid"; Assert.IsFalse(connection.HasSavedToken);
        connection.UrlText = "example.invalid"; Assert.IsTrue(connection.HasSavedToken);
        var previous = connection.Model;
        connect = connection.Connect(""); Assert.AreEqual(0, setup.Clients[0].Disposes);
        Assert.AreSame(previous, connection.Model);
        setup.Clients[1].Succeed(); pump.Complete(connect);
        Assert.AreEqual(1, setup.Clients[0].Disposes);
        var restored = setup.Connection(); var restore = restored.Restore();
        setup.Clients[2].Succeed(); pump.Complete(restore); Assert.IsNotNull(restored.Model);
        restored.Forget(); Assert.AreEqual(1, setup.Clients[2].Disposes);
        Assert.IsNull(restored.Model); Assert.IsNull(setup.Setting.Server); Assert.AreEqual("", restored.UrlText);
        Assert.IsFalse(restored.HasSavedToken); Assert.IsFalse(restored.HasSavedConnection); Assert.IsNull(restored.Message);
        pump.Complete(restored.Restore()); Assert.AreEqual(3, setup.Clients.Count);
        connection.Forget();
        Assert.AreEqual(1, setup.Clients[0].Disposes);
    }
    [TestMethod]
    public void FailedReconnectKeepsModelAndClientUsable()
    {
        foreach (var failure in new[] { "bootstrap", "token", "setting" })
        {
            using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection();
            connection.UrlText = "example.invalid";
            var connect = connection.Connect("old-token"); setup.Clients[0].Succeed(); pump.Complete(connect);
            var model = connection.Model!; pump.Complete(model.SelectArticle(1));
            connect = connection.Connect("new-token");
            Assert.AreSame(model, connection.Model); Assert.AreEqual(0, setup.Clients[0].Disposes);
            setup.Tokens.FailSave = failure == "token"; setup.Setting.Fail = failure == "setting";
            if (failure == "bootstrap") setup.Clients[1].Snapshot.SetException(new KonpeitoException(KonpeitoError.Connection));
            else setup.Clients[1].Snapshot.SetResult(Fixtures.Snapshot());
            pump.Complete(connect);
            Assert.AreSame(model, connection.Model); Assert.AreEqual(1, model.SelectedId);
            Assert.AreEqual(0, setup.Clients[0].Disposes); Assert.AreEqual(1, setup.Clients[1].Disposes);
            Assert.AreEqual(failure == "bootstrap" ? "konpeito につながりません" : "トークンを保存できませんでした", connection.Message);
            pump.Complete(model.Select(ItemScope.Unread)); model.ToggleRead(); pump.Drain();
            Assert.AreEqual(2, setup.Clients[0].Lists); Assert.AreEqual(1, setup.Clients[0].Writes);
            setup.Setting.Fail = false; setup.Tokens.FailSave = false; connection.Forget();
        }
    }
    [TestMethod]
    public void ForgetDuringReconnectDisposesBothClientsOnce()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection();
        connection.UrlText = "example.invalid";
        var connect = connection.Connect("old-token"); setup.Clients[0].Succeed(); pump.Complete(connect);
        connect = connection.Connect("new-token"); connection.Forget();
        Assert.IsNull(connection.Model); Assert.IsFalse(connection.IsConnecting);
        Assert.IsTrue(setup.Clients.All(client => client.Disposes == 1));
        setup.Clients[1].Snapshot.SetResult(Fixtures.Snapshot()); pump.Complete(connect);
        Assert.IsNull(connection.Model); Assert.IsNull(setup.Setting.Server);
        Assert.IsTrue(setup.Clients.All(client => client.Disposes == 1));
        Assert.AreEqual(0, setup.Clients[1].Lists);
    }
    [TestMethod]
    public void RetiredModelCannotContinueReadsOrWritesIntoNewConnection()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection();
        connection.UrlText = "example.invalid";
        var connect = connection.Connect("old-token"); setup.Clients[0].Succeed(); pump.Complete(connect);
        var old = connection.Model!; pump.Complete(old.SelectArticle(1));
        setup.Clients[0].Page = new();
        var loading = old.Select(ItemScope.Unread);
        var writing = new TaskCompletionSource();
        setup.Clients[0].Write = writing; old.ToggleRead(); pump.Drain();
        old.ToggleRead();
        connect = connection.Connect("new-token"); setup.Clients[1].Succeed(); pump.Complete(connect);
        var current = connection.Model!;
        setup.Clients[0].Page.SetResult(Fixtures.Page([99]));
        writing.SetResult(); pump.Complete(loading);
        pump.Complete(old.Select(ItemScope.Unread)); old.ToggleRead(); pump.Drain();
        Assert.AreSame(current, connection.Model); Assert.IsNull(current.LastError); Assert.IsNull(current.WriteError);
        Assert.AreEqual(1, current.Items[0].Id); Assert.IsFalse(current.Items[0].IsRead);
        Assert.AreEqual(2, setup.Clients[0].Lists); Assert.AreEqual(1, setup.Clients[0].Writes);
        Assert.AreEqual(1, setup.Clients[0].Disposes); connection.Forget();
    }
    [TestMethod]
    public void ForgetDiscardsPendingBootstrapAndDoesNotResetNewAttempt()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection(); connection.UrlText = "example.invalid";
        var old = connection.Connect("private-token"); connection.Forget();
        Assert.AreEqual(1, setup.Clients[0].Disposes); Assert.IsFalse(connection.IsConnecting);
        connection.UrlText = "new.invalid"; var current = connection.Connect("new-token");
        setup.Clients[0].Snapshot.SetResult(Fixtures.Snapshot()); pump.Complete(old);
        Assert.IsTrue(connection.IsConnecting); Assert.IsNull(connection.Model); Assert.AreEqual(0, setup.Tokens.Saves);
        Assert.AreEqual(0, setup.Clients[0].Lists); Assert.AreEqual(1, setup.Clients[0].Disposes);
        setup.Clients[1].Succeed(); pump.Complete(current); Assert.IsNotNull(connection.Model); connection.Forget();
    }
    [TestMethod]
    public void ForgetDuringModelLoadDoesNotRestoreModel()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection(); connection.UrlText = "example.invalid";
        var connect = connection.Connect("private-token"); setup.Clients[0].Snapshot.SetResult(Fixtures.Snapshot()); pump.Drain();
        Assert.IsNotNull(connection.Model); connection.Forget(); setup.Clients[0].Page.SetResult(Fixtures.Page([1])); pump.Complete(connect);
        Assert.IsNull(connection.Model); Assert.IsFalse(connection.IsConnecting); Assert.IsFalse(connection.HasSavedConnection);
        Assert.AreEqual(1, setup.Clients[0].Disposes);
    }
    [TestMethod]
    public void StorageFailuresUseFixedMessagesAndDoNotConnect()
    {
        foreach (var failure in new[] { "token", "setting" })
        {
            using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection(); connection.UrlText = "example.invalid";
            setup.Tokens.FailSave = failure == "token"; setup.Setting.Fail = failure == "setting";
            var connect = connection.Connect("private-token"); setup.Clients[0].Snapshot.SetResult(Fixtures.Snapshot()); pump.Complete(connect);
            Assert.AreEqual("トークンを保存できませんでした", connection.Message); Assert.IsNull(connection.Model);
            Assert.IsFalse(connection.IsConnecting); Assert.IsFalse(connection.HasSavedConnection); Assert.AreEqual(1, setup.Clients[0].Disposes);
            Assert.IsFalse(connection.HasSavedToken); Assert.AreEqual(0, setup.Tokens.Values.Count);
            Assert.AreEqual(0, setup.Clients[0].Lists);
        }
        var other = new Setup(); var c = other.Connection(); c.UrlText = "example.invalid"; other.Tokens.FailLoad = true;
        c.Connect("").GetAwaiter().GetResult(); Assert.AreEqual("保存済みのトークンを読み取れません", c.Message);
        other.Setting.Server = "https://example.invalid/"; other.Tokens.FailDelete = true; c.Forget();
        Assert.AreEqual("接続を消せませんでした", c.Message);
    }
    [TestMethod]
    public void SettingFailureRestoresExistingToken()
    {
        using var pump = new Pump(); var setup = new Setup();
        var server = new KonpeitoServer("example.invalid"); setup.Tokens.Values[server] = "old-token";
        setup.Setting.Server = server.Origin.AbsoluteUri; var connection = setup.Connection(); setup.Setting.Fail = true;
        var connect = connection.Connect("private-token"); setup.Clients[0].Snapshot.SetResult(Fixtures.Snapshot()); pump.Complete(connect);
        Assert.AreEqual("old-token", setup.Tokens.Values[server]); Assert.IsNull(connection.Model);
        Assert.AreEqual("トークンを保存できませんでした", connection.Message);
    }
    [TestMethod]
    public void LocalOnlyRejectsRemoteWithoutTransportAndAcceptsBothLoopbacks()
    {
        using var pump = new Pump(); var setup = new Setup(); var connection = setup.Connection(localOnly: true);
        foreach (var url in new[] { "https://example.invalid", "https://localhost.example.invalid", "http://[::1]" })
        {
            connection.UrlText = url; pump.Complete(connection.Connect("private-token"));
            Assert.AreEqual("konpeito の URL を確認してください", connection.Message);
        }
        Assert.AreEqual(0, setup.Clients.Count);
        foreach (var host in new[] { "localhost", "127.0.0.1" })
        {
            connection.UrlText = $"http://{host}:3000"; var connect = connection.Connect("private-token");
            setup.Clients[^1].Succeed(); pump.Complete(connect); Assert.IsNotNull(connection.Model); connection.Forget();
        }
    }
}
