using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Noren.Core;

public enum KonpeitoError { Authentication, RateLimited, Connection, HttpStatus, UnreadableResponse }

public sealed class KonpeitoException(KonpeitoError reason, int? statusCode = null)
    : Exception(reason == KonpeitoError.HttpStatus ? $"HTTP {statusCode}" : reason.ToString())
{
    public KonpeitoError Reason { get; } = reason;
    public int? StatusCode { get; } = statusCode;
}

public sealed record KonpeitoServer
{
    public Uri Origin { get; }
    public KonpeitoServer(string input)
    {
        Origin = ReadOrigin(input, false);
    }
    internal static Uri ReadOrigin(string input, bool allowPath)
    {
        var text = input.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        var authorityEnd = text.IndexOfAny(['/', '?', '#'], text.IndexOf("://", StringComparison.Ordinal) + 3);
        var authority = authorityEnd < 0 ? text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..]
            : text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..authorityEnd];
        var tail = authorityEnd < 0 ? "" : text[authorityEnd..];
        if (authority.Contains('@') || authority.Contains('%') || authority.Contains('\\') ||
            (!allowPath && tail != "" && tail != "/") || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.Port is < 1 or > 65535 ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.Host is "localhost" or "127.0.0.1"))
            throw new KonpeitoException(KonpeitoError.UnreadableResponse);
        return new UriBuilder(uri) { Path = "", Query = "", Fragment = "", Port = uri.IsDefaultPort ? -1 : uri.Port }.Uri;
    }
}

[JsonConverter(typeof(SortOrderConverter))]
public enum SortOrder { Asc, Desc }
public enum ItemScopeKind { All, Unread, Bookmarked, Recommended, Feed, Tag }
public readonly record struct ItemScope(ItemScopeKind Kind, int Id = 0)
{
    public static ItemScope All => new(ItemScopeKind.All);
    public static ItemScope Unread => new(ItemScopeKind.Unread);
    public static ItemScope Bookmarked => new(ItemScopeKind.Bookmarked);
    public static ItemScope Recommended => new(ItemScopeKind.Recommended);
    public static ItemScope ForFeed(int id) => new(ItemScopeKind.Feed, id);
    public static ItemScope ForTag(int id) => new(ItemScopeKind.Tag, id);
}
public sealed class SortOrderConverter : JsonConverter<SortOrder>
{
    public override SortOrder Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() switch
        { "asc" => SortOrder.Asc, "desc" => SortOrder.Desc, _ => throw new JsonException() } : throw new JsonException();
    public override void Write(Utf8JsonWriter writer, SortOrder value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == SortOrder.Asc ? "asc" : "desc");
}
public sealed class ReadFlagConverter : JsonConverter<bool>
{
    public override bool HandleNull => true;
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        { JsonTokenType.Null or JsonTokenType.False => false, JsonTokenType.True => true, _ => throw new JsonException() };
    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}
public sealed record Settings
{
    public required SortOrder DefaultSort { get; init; }
    public bool? AutoMarkRead { get; init; }
    public bool? UnreadOnlyFeeds { get; init; }
}
public sealed record FeedTag { public required int Id { get; init; } }
public sealed record Tag
{
    public required int Id { get; init; }
    public required string Name { get; init; }
}
public sealed record Feed
{
    public required int Id { get; init; }
    public required string Title { get; init; }
    public string? CustomTitle { get; init; }
    public string? SiteUrl { get; init; }
    public required int UnreadCount { get; init; }
    public required FeedTag[] Tags { get; init; }
    [JsonPropertyName("icon_url")] public string? RawIconUrl { get; init; }
    [JsonIgnore] public Uri? Icon => Uri.TryCreate(RawIconUrl, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri : null;
    [JsonIgnore] public string DisplayName => string.IsNullOrEmpty(CustomTitle) ? Title : CustomTitle;
}
public sealed record Bootstrap
{
    public required Feed[] Feeds { get; init; }
    public required Tag[] Tags { get; init; }
    public required int UnreadCount { get; init; }
    public required Settings Settings { get; init; }
}
public sealed record Article
{
    public required int Id { get; init; }
    public required int FeedId { get; init; }
    public required string Title { get; init; }
    public required double PublishedAt { get; init; }
    [JsonConverter(typeof(ReadFlagConverter))] public bool IsRead { get; init; }
    [JsonPropertyName("url")] public string? RawUrl { get; init; }
    [JsonIgnore] public Uri? Url => Uri.TryCreate(RawUrl, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri : null;
}
public sealed record ItemPage
{
    public required Article[] Items { get; init; }
    public string? NextCursor { get; init; }
}
internal sealed record ReadRequest(int[] Ids, bool Read);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(Bootstrap))]
[JsonSerializable(typeof(ItemPage))]
[JsonSerializable(typeof(ReadRequest))]
internal partial class KonpeitoJson : JsonSerializerContext { }

public interface IKonpeitoClient
{
    Task<Bootstrap> Bootstrap();
    Task<ItemPage> Items(ItemScope scope, SortOrder order = SortOrder.Desc, string? cursor = null, int limit = 50);
    Task SetRead(int id, bool read);
}

public sealed class KonpeitoClient : IKonpeitoClient, IDisposable
{
    private readonly HttpClient http;
    private readonly string token;
    public KonpeitoClient(KonpeitoServer server, string token, HttpMessageHandler? handler = null)
    {
        this.token = token;
        http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = server.Origin };
    }
    public Task<Bootstrap> Bootstrap() => Get("/api/v1/bootstrap", KonpeitoJson.Default.Bootstrap);
    public Task<ItemPage> Items(ItemScope scope, SortOrder order = SortOrder.Desc, string? cursor = null, int limit = 50)
    {
        if (scope == ItemScope.Recommended)
            return Get($"/api/v1/recommendations?limit={limit}", KonpeitoJson.Default.ItemPage);
        var stream = scope.Kind switch { ItemScopeKind.All => "all", ItemScopeKind.Bookmarked => "bookmarked", _ => "unread" };
        var filter = scope.Kind switch
        { ItemScopeKind.Feed => $"&feed_id={scope.Id}", ItemScopeKind.Tag => $"&tag_id={scope.Id}", _ => "" };
        return Get($"/api/v1/items?stream={stream}&order={order.ToString().ToLowerInvariant()}&limit={limit}" + filter +
            (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), KonpeitoJson.Default.ItemPage);
    }
    private async Task<T> Get<T>(string path, JsonTypeInfo<T> type)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await Send(request, CancellationToken.None);
        try
        {
            var data = await response.Content.ReadAsByteArrayAsync();
            var value = JsonSerializer.Deserialize(data, type);
            if (value is null || value is Bootstrap b && (b.Settings is null || b.Feeds is null || b.Tags is null ||
                b.Tags.Any(t => t is null || t.Name is null) ||
                b.Feeds.Any(f => f is null || f.Title is null || f.Tags is null || f.Tags.Any(t => t is null))) ||
                value is ItemPage p && (p.Items is null || p.Items.Any(a => a is null || a.Title is null)))
                throw new KonpeitoException(KonpeitoError.UnreadableResponse);
            return value;
        }
        catch (JsonException) { throw new KonpeitoException(KonpeitoError.UnreadableResponse); }
        catch (HttpRequestException) { throw new KonpeitoException(KonpeitoError.Connection); }
        catch (OperationCanceledException) { throw new KonpeitoException(KonpeitoError.Connection); }
    }
    public async Task SetRead(int id, bool read)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/items/read");
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new ReadRequest([id], read), KonpeitoJson.Default.ReadRequest));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await Send(request, timeout.Token);
    }
    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken cancellation)
    {
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            var response = await http.SendAsync(request, cancellation);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300) return response;
            response.Dispose();
            throw status switch
            {
                401 => new KonpeitoException(KonpeitoError.Authentication),
                429 => new KonpeitoException(KonpeitoError.RateLimited),
                _ => new KonpeitoException(KonpeitoError.HttpStatus, status)
            };
        }
        catch (HttpRequestException) { throw new KonpeitoException(KonpeitoError.Connection); }
        catch (OperationCanceledException) { throw new KonpeitoException(KonpeitoError.Connection); }
        catch (FormatException) { throw new KonpeitoException(KonpeitoError.Connection); }
    }
    public void Dispose() => http.Dispose();
}
