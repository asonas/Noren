namespace Noren.Core;

public interface ITokenStore
{
    void Save(KonpeitoServer server, string token);
    string? Load(KonpeitoServer server);
    bool Has(KonpeitoServer server);
    void Delete(KonpeitoServer server);
}
public interface IServerSetting { string? Server { get; set; } }

// Owned by the UI SynchronizationContext, like ReaderModel.
public sealed class Connection
{
    private readonly ITokenStore tokens;
    private readonly IServerSetting setting;
    private readonly Func<KonpeitoServer, string, IKonpeitoClient> createClient;
    private readonly bool localOnly;
    private sealed class Owned(IKonpeitoClient value) : IKonpeitoClient
    {
        public IKonpeitoClient Value { get; } = value;
        private bool disposed;
        private void Check() => ObjectDisposedException.ThrowIf(disposed, this);
        public async Task<Bootstrap> Bootstrap()
        { Check(); var result = await Value.Bootstrap(); Check(); return result; }
        public async Task<ItemPage> Items(ItemScope scope, SortOrder order = SortOrder.Desc, string? cursor = null, int limit = 50)
        { Check(); var result = await Value.Items(scope, order, cursor, limit); Check(); return result; }
        public async Task SetRead(int id, bool read)
        { Check(); await Value.SetRead(id, read); Check(); }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { (Value as IDisposable)?.Dispose(); } catch { }
        }
    }
    private Owned? client;
    private Owned? pending;
    private int revision;
    private string urlText;
    private Uri? attemptedDestination;
    public Connection(ITokenStore tokens, IServerSetting setting,
        Func<KonpeitoServer, string, IKonpeitoClient> createClient, bool localOnly = false)
    {
        this.tokens = tokens; this.setting = setting; this.createClient = createClient; this.localOnly = localOnly;
        urlText = setting.Server ?? "";
        HasSavedConnection = setting.Server is not null;
        RefreshSavedToken();
    }
    public ReaderModel? Model { get; private set; }
    public string UrlText
    {
        get => urlText;
        set { urlText = value; RefreshSavedToken(); Notify(); }
    }
    public string? Message { get; private set; }
    public bool IsConnecting { get; private set; }
    public bool HasSavedToken { get; private set; }
    public bool HasSavedConnection { get; private set; }
    public event Action? Changed;
    public event Action? TokenDiscarded;
    private bool DiscardToken(Uri destination)
    {
        // IdnHost, because the same host can be typed in Unicode or in Punycode.
        if (attemptedDestination is not { } attempted || (attempted.Scheme, attempted.IdnHost, attempted.Port) ==
            (destination.Scheme, destination.IdnHost, destination.Port)) return false;
        attemptedDestination = null;
        TokenDiscarded?.Invoke();
        return true;
    }
    public void CheckDestination()
    {
        Uri destination;
        try { destination = KonpeitoServer.ReadOrigin(urlText, true); }
        catch { return; }
        DiscardToken(destination);
    }
    private void Notify() => Changed?.Invoke();
    private KonpeitoServer Server(string text)
    {
        var server = new KonpeitoServer(text);
        if (localOnly && server.Origin.Host is not ("localhost" or "127.0.0.1"))
            throw new KonpeitoException(KonpeitoError.UnreadableResponse);
        return server;
    }
    private void RefreshSavedToken()
    {
        try { HasSavedToken = tokens.Has(Server(urlText)); }
        catch { HasSavedToken = false; }
    }
    public Task Restore()
    {
        RefreshSavedToken(); Notify();
        return HasSavedToken ? Connect("") : Task.CompletedTask;
    }
    public async Task Connect(string token)
    {
        if (IsConnecting) return;
        KonpeitoServer server;
        try { server = Server(urlText); }
        catch { Message = "konpeito の URL を確認してください"; Notify(); return; }
        if (DiscardToken(server.Origin)) token = "";
        var enteredToken = token.Trim().Length > 0;
        try { token = token.Trim(); if (token.Length == 0) token = tokens.Load(server) ?? ""; }
        catch { Message = "保存済みのトークンを読み取れません"; Notify(); return; }
        if (token.Length == 0) { Message = "アクセストークンを入力してください"; Notify(); return; }
        if (token.Any(c => c < 0x21 || c > 0x7e))
        { Message = "アクセストークンに使えない文字があります"; Notify(); return; }
        var ticket = ++revision;
        IsConnecting = true; Message = null;
        Notify();
        Owned? candidate = null;
        var retained = false;
        try
        {
            if (ticket != revision) return;
            attemptedDestination = enteredToken ? server.Origin : null;
            candidate = new(createClient(server, token));
            pending = candidate;
            var bootstrap = await candidate.Bootstrap();
            if (ticket != revision) return;
            string? previousToken = null;
            var attemptedSave = false;
            try
            {
                previousToken = tokens.Load(server);
                attemptedSave = true;
                tokens.Save(server, token);
                setting.Server = server.Origin.AbsoluteUri;
            }
            catch
            {
                if (attemptedSave)
                {
                    try
                    {
                        if (previousToken is null) tokens.Delete(server);
                        else tokens.Save(server, previousToken);
                    }
                    catch { /* The store remains unavailable; never expose its exception text. */ }
                }
                Message = "トークンを保存できませんでした"; RefreshSavedToken(); return;
            }
            HasSavedConnection = true; HasSavedToken = true; urlText = server.Origin.AbsoluteUri;
            var reader = new ReaderModel(candidate, bootstrap);
            var previous = client;
            retained = true; client = candidate; pending = null; Model = reader;
            previous?.Dispose(); Notify();
            if (ticket != revision) return;
            await reader.Select(ItemScope.Unread);
            if (ticket == revision) attemptedDestination = null;
        }
        catch (Exception error)
        {
            if (ticket == revision) Message = Messages.Connection(error as KonpeitoException ?? new(KonpeitoError.Connection));
        }
        finally
        {
            if (!retained)
            {
                candidate?.Dispose();
            }
            if (ReferenceEquals(pending, candidate)) pending = null;
            if (ticket == revision) { IsConnecting = false; Notify(); }
        }
    }
    public void Forget()
    {
        revision++; IsConnecting = false;
        attemptedDestination = null;
        client?.Dispose(); client = null; Model = null;
        pending?.Dispose(); pending = null;
        try
        {
            if (setting.Server is { } saved) tokens.Delete(Server(saved));
            setting.Server = null;
            HasSavedConnection = false; HasSavedToken = false; urlText = ""; Message = null;
        }
        catch { Message = "接続を消せませんでした"; }
        Notify();
    }
}
