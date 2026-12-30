using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Noren.Local;

internal sealed class LocalServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    internal readonly ConcurrentQueue<int> Reads = new();
    internal string PageKind { get; set; } = "plain";
    internal volatile bool RejectReads;
    internal Action<string, bool>? HandComposition { get; set; }
    internal Uri Origin { get; }
    internal LocalServer()
    {
        listener.Start();
        Origin = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        _ = Accept();
    }
    internal Uri Url(string path) => new(Origin, path);
    private async Task Accept()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                _ = Serve(client);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }
    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        using var data = new MemoryStream();
        using (var writer = new Utf8JsonWriter(data)) write(writer);
        return data.ToArray();
    }
    private async Task Serve(TcpClient client)
    {
        using (client)
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
            var first = await reader.ReadLineAsync(stop.Token);
            if (first is null) return;
            var pieces = first.Split(' ');
            if (pieces.Length < 2) return;
            var uri = new Uri(Origin, pieces[1]);
            var length = 0;
            while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } header)
            {
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(header[15..].Trim(), out length);
            }
            if (length > 1024 * 1024) return;
            var body = new char[length];
            if (length > 0) await reader.ReadBlockAsync(body.AsMemory(), stop.Token);
            byte[] output;
            int status = 200;
            string type = "text/html; charset=utf-8";
            var path = uri.AbsolutePath;
            if (path == "/browser-download")
            {
                output = "noren browser check attachment"u8.ToArray();
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=noren-browser-check-{Guid.NewGuid():N}.txt\r\nContent-Length: {output.Length}\r\nConnection: close\r\n\r\n"), stop.Token);
                await stream.WriteAsync(output, stop.Token);
                return;
            }
            else if (path.StartsWith("/browser/"))
            {
                output = Encoding.UTF8.GetBytes("""
                    <!doctype html><meta charset=utf-8><title>Browser check</title>
                    <style>a{display:block;width:250px;height:45px}body{margin:20px}</style>
                    <p id=content>browser article</p><a id=popup href=/browser/child target=_blank rel=opener>child</a>
                    <a id=download href=/browser-download>download</a><a id=scheme href=mailto:noren-check@example.invalid>mail</a>
                    <p id=section>section</p><p id=message></p>
                    <script>
                    window.loadToken=crypto.randomUUID(); window.ticks=0;
                    setInterval(()=>window.ticks++,50);
                    addEventListener('message',e=>{if(e.origin===location.origin && e.data==='child-ready')document.querySelector('#message').textContent=e.data});
                    if(location.pathname==='/browser/child' && opener)opener.postMessage('child-ready',location.origin);
                    if(location.pathname==='/browser/22'){
                      window.open('/browser/unwanted'); alert('ahead alert');
                      Notification.requestPermission().then(v=>window.permission=v);
                      window.quietFinished=true;
                    }
                    </script>
                    """);
            }
            else if (path == "/hand-composition" && PageKind == "hand")
            {
                using var json = JsonDocument.Parse(new string(body));
                var phase = json.RootElement.GetProperty("phase").GetString();
                if (phase is "compositionstart" or "compositionupdate" or "compositionend")
                    HandComposition?.Invoke(phase, json.RootElement.GetProperty("time").GetBoolean());
                output = "{}"u8.ToArray();
                type = "application/json";
            }
            else if (path == "/hand.js" && PageKind == "hand")
            {
                type = "text/javascript; charset=utf-8";
                output = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Local", "hand.js"), stop.Token);
            }
            else if (path == "/api/v1/bootstrap")
            {
                type = "application/json";
                output = Json(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("unread_count", 65);
                    writer.WriteStartObject("settings");
                    writer.WriteString("default_sort", "desc");
                    writer.WriteBoolean("auto_mark_read", true);
                    writer.WriteEndObject();
                    writer.WriteStartArray("feeds");
                    writer.WriteStartObject();
                    writer.WriteNumber("id", 1);
                    writer.WriteString("title", "雨粒の手帖");
                    writer.WriteString("custom_title", "");
                    writer.WriteNumber("unread_count", 65);
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
            }
            else if (path == "/api/v1/items")
            {
                type = "application/json";
                int.TryParse(Query(uri, "cursor"), out int offset);
                output = Json(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteStartArray("items");
                    for (int index = offset; index < Math.Min(65, offset + 50); index++)
                    {
                        int id = index + 1;
                        writer.WriteStartObject();
                        writer.WriteNumber("id", id);
                        writer.WriteNumber("feed_id", 1);
                        writer.WriteString("title", $"いつもの景色を、ゆっくり読む {id}");
                        writer.WriteNumber("published_at", 1798588800 - index * 3600);
                        writer.WriteBoolean("is_read", false);
                        writer.WriteString("url", Url($"/{PageKind}/{id}").AbsoluteUri);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    if (offset + 50 < 65) writer.WriteString("next_cursor", (offset + 50).ToString());
                    else writer.WriteNull("next_cursor");
                    writer.WriteEndObject();
                });
            }
            else if (path == "/api/v1/items/read")
            {
                using var json = JsonDocument.Parse(new string(body));
                if (RejectReads) status = 500;
                else foreach (var id in json.RootElement.GetProperty("ids").EnumerateArray()) Reads.Enqueue(id.GetInt32());
                type = "application/json";
                output = "{}"u8.ToArray();
            }
            else if (path == "/response")
            {
                int.TryParse(Query(uri, "status"), out status);
                output = Encoding.UTF8.GetBytes(Query(uri, "body") == "0" ? "" : "<!doctype html><p>記事です</p>");
            }
            else if (path == "/input") output = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8>" + Query(uri, "html"));
            else if (path == "/login-set") output = Encoding.UTF8.GetBytes("<!doctype html><script>document.cookie='noren_check=present; max-age=86400; path=/'</script><p>保存</p>");
            else if (path == "/login-show") output = Encoding.UTF8.GetBytes("<!doctype html><p id=result></p><script>document.querySelector('#result').textContent=document.cookie.includes('noren_check=present')?'yes':'no'</script>");
            else
            {
                int.TryParse(path.Split('/').LastOrDefault(), out var id);
                var background = id % 2 == 0 ? "#faf9f5" : "#e6eef7";
                var head = $"<!doctype html><html lang=ja><meta charset=utf-8><meta name=viewport content=width=device-width><title>雨粒の手帖</title><style>body{{max-width:42rem;margin:4rem auto;padding:0 2rem;line-height:2.2;color:#355c72;background:{background};font-family:serif}}h1{{border-bottom:2px solid;padding-bottom:1rem}}input{{font:inherit;width:90%;padding:.6rem}}</style>";
                var content = new StringBuilder("<h1>雨粒の手帖</h1><h2>いつもの景色を、ゆっくり読む</h2><input id=target>");
                if (PageKind == "hand")
                {
                    head += "<style>body{font:18px/1.8 sans-serif;margin:1.5rem auto}input{display:block;margin:1.5rem auto 2rem;width:85%}</style>";
                    content = new StringBuilder("<p>1. 下の欄を押し、日本語入力を入れて『じかん』と打ち、変換する。候補の窓が文字のすぐ下に出るかを見て、確定する</p><input id=target aria-label=日本語入力の確認 autocomplete=off><p>2. 日本語入力を入れたまま、この文を 1 回押し、j を押す</p><p>3. 左の一覧の記事を 1 つ押し、j、k と押す</p><script src=/hand.js></script>");
                }
                for (int paragraph = 1; paragraph <= 24; paragraph++) content.Append($"<p>朝の光が机の上に届くころ、いつもの景色にも少し違った表情が見えてきます。今日は急がず、足もとの小さな変化を記しておくことにしました。{paragraph} 枚目の手帖を開き、窓から入る風の音に耳を澄ませます。</p>");
                content.Append("</html>");
                if (path.StartsWith("/slow/")) await Task.Delay(1500, stop.Token);
                if (path.StartsWith("/late/"))
                {
                    head += $"<style>html{{background:{background}}}</style>";
                    var start = Encoding.UTF8.GetBytes(head);
                    var end = Encoding.UTF8.GetBytes(content.ToString());
                    await Header(stream, status, type, start.Length + end.Length);
                    await stream.WriteAsync(start, stop.Token);
                    await stream.FlushAsync(stop.Token);
                    await Task.Delay(300, stop.Token);
                    await stream.WriteAsync(end, stop.Token);
                    return;
                }
                output = Encoding.UTF8.GetBytes(head + content);
            }
            await Header(stream, status, type, output.Length);
            await stream.WriteAsync(output, stop.Token);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or JsonException or ObjectDisposedException) { }
    }
    private async Task Header(NetworkStream stream, int status, string type, int length) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Result\r\nContent-Type: {type}\r\nContent-Length: {length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n"), stop.Token);
    private static string Query(Uri uri, string key)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&'))
        {
            var parts = pair.Split('=', 2);
            if (parts[0] == key) return parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
        }
        return "";
    }
    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
    }
}
