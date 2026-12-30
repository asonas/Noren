using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Noren.Core;

namespace Noren.Core.Tests;

internal sealed class Pump : SynchronizationContext, IDisposable
{
    private readonly SynchronizationContext? previous = Current;
    private readonly Queue<(SendOrPostCallback Callback, object? State)> queue = new();
    private readonly int thread = Environment.CurrentManagedThreadId;
    public Pump() => SetSynchronizationContext(this);
    public override void Post(SendOrPostCallback d, object? state)
    {
        Assert.AreEqual(thread, Environment.CurrentManagedThreadId, "Tests must stay on one thread");
        queue.Enqueue((d, state));
    }
    public void Drain()
    {
        var remaining = 10000;
        while (queue.TryDequeue(out var work))
        {
            Assert.IsTrue(--remaining > 0, "Continuation cycle");
            work.Callback(work.State);
        }
    }
    public void Complete(Task task)
    {
        Drain();
        Assert.IsTrue(task.IsCompleted, "Operation is still waiting for a controlled response");
        task.GetAwaiter().GetResult();
    }
    public void Dispose() => SetSynchronizationContext(previous);
}

internal static class Fixtures
{
    public static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../.."));
    public static JsonDocument Reading() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "rules/reading.json")));
    public static Article Article(int id, bool read = false, string? url = null) => new()
    { Id = id, FeedId = 1, Title = "article", PublishedAt = 1, IsRead = read, RawUrl = url };
    public static ItemPage Page(IEnumerable<int> ids, string? cursor = null) => new()
    { Items = ids.Select(id => Article(id)).ToArray(), NextCursor = cursor };
    public static Bootstrap Snapshot(int unread = 3, bool? auto = true, SortOrder order = SortOrder.Desc) => new()
    { Feeds = [], Tags = [], UnreadCount = unread, Settings = new Settings { DefaultSort = order, AutoMarkRead = auto } };
    public static KonpeitoException? Error(string? name) => name switch
    {
        null or "ok" => null,
        "connection" => new(KonpeitoError.Connection),
        "rateLimited" => new(KonpeitoError.RateLimited),
        "authentication" => new(KonpeitoError.Authentication),
        "http500" => new(KonpeitoError.HttpStatus, 500),
        "http403" => new(KonpeitoError.HttpStatus, 403),
        _ => throw new AssertFailedException("Unknown error " + name)
    };
    public static void ErrorEqual(KonpeitoException? expected, KonpeitoException? actual, string? label = null)
    {
        Assert.AreEqual(expected?.Reason, actual?.Reason, label);
        Assert.AreEqual(expected?.StatusCode, actual?.StatusCode, label);
    }
}

internal sealed class Stub : IKonpeitoClient
{
    public record Call(int Id, bool Read);
    public record ListCall(SortOrder Order, string? Cursor, int Limit, ItemScope Scope = default);
    public List<Call> Writes { get; } = [];
    public List<ListCall> Lists { get; } = [];
    public List<TaskCompletionSource<ItemPage>> Pages { get; } = [];
    public Queue<(Call Call, TaskCompletionSource Completion)> Pending { get; } = [];
    public Bootstrap Snapshot { get; set; } = Fixtures.Snapshot();
    public int[]? ServerIds { get; set; }
    private readonly HashSet<int> confirmed = [];
    public Task<Bootstrap> Bootstrap() => Task.FromResult(ServerIds is null ? Snapshot :
        Snapshot with { UnreadCount = Snapshot.UnreadCount - confirmed.Count });
    public Task<ItemPage> Items(ItemScope scope, SortOrder order = SortOrder.Desc, string? cursor = null, int limit = 50)
    {
        Lists.Add(new(order, cursor, limit, scope));
        if (ServerIds is not null) return Task.FromResult(Fixtures.Page(ServerIds.Where(id => !confirmed.Contains(id))));
        var completion = new TaskCompletionSource<ItemPage>(); Pages.Add(completion); return completion.Task;
    }
    public Task SetRead(int id, bool read)
    {
        var call = new Call(id, read); Writes.Add(call);
        var completion = new TaskCompletionSource(); Pending.Enqueue((call, completion)); return completion.Task;
    }
    public void Finish(KonpeitoException? error = null)
    {
        Assert.IsTrue(Pending.Count > 0, "No pending write");
        var (call, completion) = Pending.Dequeue();
        if (error is not null) completion.SetException(error);
        else
        {
            if (call.Read) confirmed.Add(call.Id); else confirmed.Remove(call.Id);
            completion.SetResult();
        }
    }
}
