using Noren.Core;

namespace Noren.Local;

internal sealed class MemoryTokens : ITokenStore
{
    private readonly Dictionary<Uri, string> tokens = [];
    public void Save(KonpeitoServer server, string token) => tokens[server.Origin] = token;
    public string? Load(KonpeitoServer server) => tokens.GetValueOrDefault(server.Origin);
    public bool Has(KonpeitoServer server) => tokens.ContainsKey(server.Origin);
    public void Delete(KonpeitoServer server) => tokens.Remove(server.Origin);
}
internal sealed class MemorySetting : IServerSetting
{
    public string? Server { get; set; }
}
