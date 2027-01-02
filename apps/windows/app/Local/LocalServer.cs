using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Noren.Local;

internal sealed partial class LocalServer : IDisposable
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
            if (path.StartsWith("/icons/", StringComparison.Ordinal)) IconRequests.Enqueue(path);
            if (path == "/icons/1.svg")
            {
                type = "image/svg+xml";
                output = "<svg xmlns='http://www.w3.org/2000/svg' width='32' height='32'><rect width='32' height='32' rx='6' fill='#356c80'/><circle cx='16' cy='16' r='8' fill='white'/></svg>"u8.ToArray();
            }
            else if (path == "/icons/2.png")
            {
                type = "image/png";
                output = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Noren.png"), stop.Token);
            }
            else if (path == "/icons/missing") { status = 404; output = []; }
            else if (Design && path is "/kyoto.jpg" or "/ume.svg")
            {
                type = path.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/svg+xml";
                output = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Local", path[1..]), stop.Token);
            }
            else if (Design && path == "/design/1") output = Encoding.UTF8.GetBytes(Kyoto);
            else if (path == "/browser-download")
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
                if (BootstrapDelay > 0) await Task.Delay(BootstrapDelay, stop.Token);
                if (RejectBootstrap) return;
                output = Json(WriteBootstrap);
            }
            else if (path is "/api/v1/items" or "/api/v1/recommendations")
            {
                type = "application/json";
                Requests.Enqueue(uri.PathAndQuery);
                if (ItemsDelay > 0) await Task.Delay(ItemsDelay, stop.Token);
                if (RejectItems) return;
                output = Json(writer => WriteItems(writer, uri));
            }
            else if (path == "/api/v1/items/read")
            {
                using var json = JsonDocument.Parse(new string(body));
                if (RejectReads) status = 500;
                else foreach (var id in json.RootElement.GetProperty("ids").EnumerateArray())
                {
                    int value = id.GetInt32();
                    Reads.Enqueue(value);
                    read[value] = json.RootElement.GetProperty("read").GetBoolean();
                }
                type = "application/json";
                output = "{}"u8.ToArray();
            }
            else if (path == "/white-start")
                output = "<!doctype html><p>Before redirect</p><script>location.replace('/white-target')</script>"u8.ToArray();
            else if (path == "/white-target")
            {
                await Task.Delay(500, stop.Token);
                output = "<!doctype html><link rel=stylesheet href=/white.css><p>Painted article</p>"u8.ToArray();
            }
            else if (path == "/white.css")
            {
                await Task.Delay(2000, stop.Token);
                type = "text/css"; output = "body{color:#355c72}"u8.ToArray();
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
                    head += "<style>body{font:18px/1.8 sans-serif;margin:1rem auto;padding:0 1rem}p{margin:.75rem 0}input{display:block;box-sizing:border-box;margin:1rem auto;width:90%}</style>";
                    content = new StringBuilder("<p>1. 下の欄を押し、日本語入力を入れて『じかん』と打ち、変換する。候補の窓が文字のすぐ下に出るかを見て、確定する</p><input id=target aria-label=日本語入力の確認 autocomplete=off><p>2. 日本語入力を入れたまま、この文を 1 回押し、j を押す</p><p>3. 日本語入力を入れたまま、真ん中の一覧の記事を 1 つ押し、j、k と押す</p><p>4. 日本語入力を入れたまま、左の列の「すべての記事」を押し、j を押す</p><script src=/hand.js></script>");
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
