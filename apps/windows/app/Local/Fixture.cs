using System.Collections.Concurrent;
using System.Text.Json;

namespace Noren.Local;

internal sealed partial class LocalServer
{
    internal bool Design { get; set; }
    internal bool UnreadOnlyFeeds { get; set; } = true;
    internal int BootstrapDelay { get; set; }
    internal int ItemsDelay { get; set; }
    internal bool RejectItems { get; set; }
    internal bool RejectBootstrap { get; set; }
    internal bool NoUrl { get; set; }
    internal bool? AutoMarkRead { get; set; }
    internal readonly ConcurrentQueue<string> Requests = new();
    internal readonly ConcurrentQueue<string> IconRequests = new();
    private readonly ConcurrentDictionary<int, bool> read = new();
    private sealed record FixtureFeed(int Id, string Name, int Count, int[] Tags);
    private sealed record FixtureArticle(int Feed, string Title, int Day);
    private FixtureFeed[] Feeds => Design ?
    [
        new(1, "Zenn トレンド", 6, [1]), new(2, "はてな開発者ブログ", 2, [1]),
        new(3, "PC Watch", 4, [1]), new(4, "Publickey", 3, [1]), new(5, "DevelopersIO", 3, [1]),
        new(6, "CINRA", 5, [2]), new(7, "AXIS Web", 4, [2]),
        new(8, "京都日和", 3, [3]), new(9, "ことりっぷ", 4, [3]),
        new(10, "BRUTUS.jp", 2, [4]), new(11, "北欧、暮らしの道具店", 4, [4]),
        new(12, "NHK NEWS WEB", 9, [5]), new(13, "日本経済新聞", 6, [5]), new(14, "ROOMIE", 2, [])
    ] :
    [
        new(1, "雨粒の手帖", 33, [1, 2]), new(2, "窓辺の台所", 31, [1]),
        new(3, "夜の散歩", 1, []), new(4, "休んでいるフィード", 0, [2])
    ];
    private static readonly FixtureArticle[] DesignArticles =
    [
        new(8, "夕暮れの東山、八坂の塔を望む坂道を歩く", 29),
        new(1, "SwiftUI でつくる、キーボードだけで操作できる Mac アプリ", 29),
        new(7, "日本の道具を見つめ直す、柳宗理の仕事", 29),
        new(12, "年末年始の新幹線、きょう帰省のピーク", 29),
        new(2, "小さなチームで続ける、はてなブログのパフォーマンス改善", 28),
        new(11, "冬の朝、スープとパンのある食卓", 28),
        new(10, "本好きが通う、東京の独立系書店を訪ねて", 28),
        new(6, "写真家たちが記録した東京の半世紀。東京都写真美術館で企画展が開幕", 27),
        new(9, "金沢の茶屋街で見つけた冬の和菓子", 27),
        new(14, "冬の台所しごと、柚子とりんごの保存食", 27)
    ];
    private int FeedId(int id) => Design ? DesignArticles[id - 1].Feed : id <= 33 ? 1 : id <= 64 ? 2 : 3;
    private bool IsRead(int id) => read.TryGetValue(id, out var value) ? value : Design && id == 1;
    private int Count(FixtureFeed feed) => Math.Max(0, feed.Count - read.Count(pair =>
        FeedId(pair.Key) == feed.Id && pair.Value && !(Design && pair.Key == 1)));
    private void WriteBootstrap(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("unread_count", (Design ? 57 : 65) - read.Count(pair => pair.Value && !(Design && pair.Key == 1)));
        writer.WriteStartObject("settings");
        writer.WriteString("default_sort", "desc");
        writer.WriteBoolean("auto_mark_read", AutoMarkRead ?? !Design);
        writer.WriteBoolean("unread_only_feeds", UnreadOnlyFeeds);
        writer.WriteEndObject();
        writer.WriteStartArray("tags");
        foreach (var (id, name) in Design ? new (int, string)[] { (1, "テクノロジー"), (2, "デザイン"), (3, "旅と街歩き"), (4, "暮らし"), (5, "ニュース") } : [(2, "風景"), (1, "暮らし")])
        {
            writer.WriteStartObject(); writer.WriteNumber("id", id); writer.WriteString("name", name); writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteStartArray("feeds");
        foreach (var feed in Feeds)
        {
            writer.WriteStartObject();
            writer.WriteNumber("id", feed.Id); writer.WriteString("title", feed.Name); writer.WriteString("custom_title", "");
            writer.WriteNumber("unread_count", Count(feed));
            writer.WriteString("site_url", Origin.AbsoluteUri);
            writer.WriteString("icon_url", Url(feed.Id == 1 ? "/icons/1.svg" : feed.Id == 2 ? "/icons/2.png" : "/icons/missing").AbsoluteUri);
            writer.WriteStartArray("tags");
            foreach (var tag in feed.Tags) { writer.WriteStartObject(); writer.WriteNumber("id", tag); writer.WriteEndObject(); }
            writer.WriteEndArray(); writer.WriteEndObject();
        }
        writer.WriteEndArray(); writer.WriteEndObject();
    }
    private void WriteItems(Utf8JsonWriter writer, Uri uri)
    {
        int.TryParse(Query(uri, "cursor"), out int offset);
        if (!int.TryParse(Query(uri, "limit"), out int limit) || limit < 1) limit = 50;
        limit = Math.Min(limit, 100);
        int.TryParse(Query(uri, "feed_id"), out int feed);
        int.TryParse(Query(uri, "tag_id"), out int tag);
        var stream = Query(uri, "stream");
        var ids = Enumerable.Range(1, Design ? DesignArticles.Length : 65)
            .Where(id => (feed == 0 || FeedId(id) == feed) &&
                (tag == 0 || Feeds.First(f => f.Id == FeedId(id)).Tags.Contains(tag)) &&
                (stream != "unread" || !IsRead(id) || Design && id == 1) && stream is not ("bookmarked" or "bookmarks" or "starred"));
        if (Query(uri, "order") == "asc") ids = ids.Reverse();
        var list = ids.ToArray();
        writer.WriteStartObject(); writer.WriteStartArray("items");
        foreach (int id in list.Skip(offset).Take(limit))
        {
            writer.WriteStartObject(); writer.WriteNumber("id", id); writer.WriteNumber("feed_id", FeedId(id));
            writer.WriteString("title", Design ? DesignArticles[id - 1].Title : $"いつもの景色を、ゆっくり読む {id}");
            writer.WriteNumber("published_at", Design ? new DateTimeOffset(2026, 12, DesignArticles[id - 1].Day, 12, 0, 0, TimeSpan.FromHours(9)).ToUnixTimeSeconds() : 1798588800 - (id - 1) * 3600);
            writer.WriteBoolean("is_read", IsRead(id));
            if (NoUrl) writer.WriteNull("url");
            else writer.WriteString("url", Url($"/{(Design ? "design" : PageKind)}/{id}").AbsoluteUri);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        if (offset + limit < list.Length) writer.WriteString("next_cursor", (offset + limit).ToString());
        else writer.WriteNull("next_cursor");
        writer.WriteEndObject();
    }
    private const string Kyoto = """
        <!doctype html><html lang="ja"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>夕暮れの東山、八坂の塔を望む坂道を歩く - 京都日和</title>
        <style>
        *{box-sizing:border-box}body{margin:0;background:#fff;color:#292724;font:15px/1.95 sans-serif}
        header{border-bottom:1px solid #e7e5e2;padding:20px 7%;display:flex;align-items:center;justify-content:space-between;gap:24px}
        .brand{font:bold 23px serif;letter-spacing:.12em;display:flex;align-items:center;gap:12px;white-space:nowrap}.brand img{width:28px;height:28px}
        nav{display:flex;gap:24px;font-size:12px;white-space:nowrap}main{max-width:900px;margin:0 auto;padding:30px 7%}
        .meta{display:flex;align-items:center;gap:14px;font-size:12px;letter-spacing:.08em;color:#85817e}
        .meta b{color:#b9372c;padding-right:14px;border-right:1px solid #dedbd4}
        h1{font:bold 28px/1.6 serif;letter-spacing:.04em;margin:14px 0 22px}.hero{width:100%;display:block}
        p{letter-spacing:.03em;margin:24px 0}
        </style><header><div class="brand"><img src="/ume.svg" alt="">京都日和</div>
        <nav><span>街歩き</span><span>食べる</span><span>文化</span><span>京都日和について</span></nav></header>
        <main><div class="meta"><b>街歩き</b><time>2026.12.29</time></div>
        <h1>夕暮れの東山、八坂の塔を望む坂道を歩く</h1><img class="hero" src="/kyoto.jpg" alt="夕暮れの八坂の塔と坂道">
        <p>冬の京都は、日が暮れるのが早い。午後四時を少し回った頃、清水寺から産寧坂を下り、八坂の塔へ向かいました。石畳の坂道に沿って、軒先の明かりがひとつ、またひとつと灯りはじめます。</p>
        <p>坂の途中で足を止めると、西の空にはまだ茜色が残っていました。町家の屋根の向こうに立つ五重塔。その輪郭が、刻々と色を変える空にくっきりと浮かび上がります。</p></main></html>
        """;
}
