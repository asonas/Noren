using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Noren.Core;
using Windows.Graphics;

namespace Noren.Local;

internal static partial class Checks
{
    [DllImport("kernel32.dll")] private static extern bool QueryPerformanceCounter(out long value);
    [DllImport("kernel32.dll")] private static extern bool QueryPerformanceFrequency(out long value);
    private static string? Name
    {
        get
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--check");
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
    }
    internal static bool Requested => Name is not null;
    internal static bool HandRequested => Name == "hand";
    internal static bool HandRehearsalRequested => Name == "hand-rehearsal";
    private static string? logPath;
    private static Action<ArticleBrowser>? switching;
    internal static void Navigating(ArticleBrowser page) => switching?.Invoke(page);
    internal static void Placing(ArticleBrowser page) => switching?.Invoke(page);
    internal static void Log(Action<Utf8JsonWriter> write)
    {
        if (logPath is null) throw new InvalidOperationException("NOREN_LOG is required");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        File.AppendAllText(logPath, System.Text.Encoding.UTF8.GetString(stream.ToArray()) + "\n");
    }
    internal static void Assert(bool condition, string name)
    {
        Log(writer =>
        {
            writer.WriteString("event", "check");
            writer.WriteString("name", name);
            writer.WriteBoolean("ok", condition);
        });
        if (!condition) throw new InvalidOperationException("Check failed");
    }
    internal static async Task Until(Func<bool> condition, int timeout = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeout) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
    internal static async Task Run(MainWindow window)
    {
        var duration = Stopwatch.StartNew();
        int exit = 1;
        try
        {
            logPath = Environment.GetEnvironmentVariable("NOREN_LOG") ?? Environment.GetEnvironmentVariable("PROTO_LOG");
            if (logPath is not null)
            {
                logPath = Path.GetFullPath(logPath);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            }
            if (HandRequested || HandRehearsalRequested)
            {
                bool ok = await HandCheck.Run(window, HandRehearsalRequested);
                Log(writer => { writer.WriteString("event", "done"); writer.WriteBoolean("ok", ok); });
                exit = ok ? 0 : 1;
                return;
            }
            double scale = Native.GetDpiForWindow(window.Hwnd) / 96.0;
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(window.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)((Name == "look" ? 1280 : 1000) * scale), area.Width);
            int height = Math.Min((int)((Name == "look" ? 844 : 640) * scale), area.Height);
            window.AppWindow.MoveAndResize(new RectInt32(area.X + area.Width - width, area.Y + area.Height - height, width, height));
            Native.SetWindowPos(window.Hwnd, new nint(1), 0, 0, 0, 0, 0x13);
            await Task.Delay(100);
            window.AssumeForeground();
            if (Name == "browser")
            {
                bool ok = await Browser(window, TimeSpan.FromSeconds(37) - duration.Elapsed);
                Log(writer => { writer.WriteString("event", "done"); writer.WriteBoolean("ok", ok); });
                exit = ok ? 0 : 1;
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Name == "look" ? 49 : 39));
            await (Name == "look" ? Look(window) : RunCase(window)).WaitAsync(timeout.Token);
            Log(writer => { writer.WriteString("event", "done"); writer.WriteBoolean("ok", true); });
            exit = 0;
        }
        catch (Exception error)
        {
            if (logPath is not null) Log(writer => { writer.WriteString("event", "done"); writer.WriteBoolean("ok", false); writer.WriteString("error", error.ToString()); });
        }
        finally
        {
            switching = null;
            try { window.Close(); } catch { }
            Environment.Exit(exit);
        }
    }
    private static async Task RunCase(MainWindow window)
    {
        if (Name == "credentials") { Credentials(); return; }
        if (Name == "no-runtime") { await NoRuntime(window); return; }
        if (Name == "connection") { await ConnectionToken(window); return; }
        using var server = new LocalServer { PageKind = Environment.GetEnvironmentVariable("NOREN_SWITCH_PAGES") == "late" ? "late" : "plain" };
        if (Name == "sidebar") server.AutoMarkRead = false;
        window.Connection.UrlText = server.Origin.AbsoluteUri;
        await window.Connection.Connect("local-check-token");
        await Until(() => window.Reader is not null);
        var reader = window.Reader!;
        reader.ManualPages = Name is "inputs" or "responses" or "login-set" or "login-show";
        switch (Name)
        {
            case "switch": await Switch(reader); break;
            case "keys": await Keys(reader, window, server); break;
            case "sidebar": await Sidebar(reader, window, server); break;
            case "titlebar": await TitleBar(reader, window); break;
            case "inputs": await Inputs(reader, server); break;
            case "responses": await Responses(reader, server); break;
            case "login-set":
                var setter = await Open(reader, server.Url("/login-set"));
                await setter.Core.ExecuteScriptAsync("document.cookie");
                await Task.Delay(500);
                Assert(true, "login-set");
                break;
            case "login-show":
                var shower = await Open(reader, server.Url("/login-show"));
                Assert(await shower.Core.ExecuteScriptAsync("document.querySelector('#result').textContent === 'yes'") == "true", "login-show");
                break;
            default: throw new InvalidOperationException("Unknown check");
        }
    }
    private static async Task NoRuntime(MainWindow window)
    {
        const string variable = "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, Path.Combine(Path.GetTempPath(), "Noren-missing-" + Guid.NewGuid().ToString("N")));
        try
        {
            using var server = new LocalServer();
            window.Connection.UrlText = server.Origin.AbsoluteUri;
            await window.Connection.Connect("local-check-token");
            var reader = window.Reader ?? throw new InvalidOperationException("Reader is missing");
            ArticleBrowser? ahead = null;
            var next = reader.Model.Items.First(article => article.Id == 2).Url;
            switching = page => { if (page.RequestedUrl == next) ahead = page; };
            bool HasBand(Microsoft.UI.Xaml.DependencyObject element)
            {
                if (element is Microsoft.UI.Xaml.Controls.TextBlock { Text: "WebView2 Runtime が見つかりません", Visibility: Visibility.Visible }) return true;
                for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(element); i++)
                    if (HasBand(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(element, i))) return true;
                return false;
            }
            await reader.Model.SelectArticle(1);
            await Until(() => reader.Pages.ShownId == 1 && !reader.Stage.Covered && HasBand(reader));
            Assert(reader.Pages.Shown is ArticleBrowser { Error: "WebView2 Runtime が見つかりません", IsShowingArticle: false }, "no-runtime-cold-error");
            await Until(() => ahead is { IsLoading: false, Error: not null });
            await reader.Model.SelectArticle(2);
            await Until(() => reader.Pages.ShownId == 2 && !reader.Stage.Covered && HasBand(reader));
            Assert(ReferenceEquals(ahead, reader.Pages.Shown), "no-runtime-ahead-placed");
            await Task.Delay(1200);
            Assert(server.Reads.IsEmpty && reader.Model.Items.All(article => !article.IsRead), "no-runtime-never-read");
        }
        finally { switching = null; Environment.SetEnvironmentVariable(variable, previous); }
    }
    private static async Task Switch(ReaderView reader)
    {
        var clock = Stopwatch.StartNew();
        await reader.Model.SelectArticle(1);
        await Until(() => reader.Pages.ShownId == 1 && reader.Pages.Shown?.IsLoading == false);
        for (int kind = 0; kind < 2; kind++)
        {
            reader.Cold = kind == 1;
            if (reader.Cold) await reader.ShowSelection();
            for (int n = 0; n < 10; n++)
            {
                await Task.Delay(500);
                int from = reader.Model.SelectedId!.Value, to = from + 1;
                if (kind == 0)
                    await Until(() => reader.Stage.AheadReady(reader.Model.Items.First(a => a.Id == to).Url!));
                switching = page =>
                {
                    if (page.RequestedUrl != reader.Model.Items.First(a => a.Id == to).Url) return;
                    switching = null;
                    if (!QueryPerformanceCounter(out long qpc) || !QueryPerformanceFrequency(out long frequency))
                        throw new InvalidOperationException("Performance counter unavailable");
                    Log(writer =>
                    {
                        writer.WriteString("event", "switch");
                        writer.WriteString("kind", kind == 0 ? "ahead" : "cold");
                        writer.WriteNumber("n", n);
                        writer.WriteNumber("qpc", qpc);
                        writer.WriteNumber("qpc_frequency", frequency);
                        writer.WriteNumber("from_id", from);
                        writer.WriteNumber("to_id", to);
                    });
                };
                await reader.Model.SelectArticle(to);
                await Until(() => reader.Pages.ShownId == to && reader.Pages.Shown?.IsLoading == false);
                Assert(switching is null, "switch-recorded");
            }
        }
        await Task.Delay(1000);
        Assert(clock.Elapsed < TimeSpan.FromSeconds(40), "switch-duration");
    }
    private static async Task<ArticleBrowser> Open(ReaderView reader, Uri url)
    {
        await reader.Pages.Show(new ArticleTarget(-1, url), []);
        await Until(() => reader.Pages.Shown is ArticleBrowser { IsLoading: false } page &&
            ReferenceEquals(reader.Pages.Shown, reader.Pages.Current) && page.RequestedUrl == url);
        return (ArticleBrowser)reader.Pages.Shown!;
    }
    private static string Rules(string file) => Path.Combine(Environment.GetEnvironmentVariable("NOREN_RULES") ?? throw new InvalidOperationException("NOREN_RULES is required"), file);
    private static async Task Inputs(ReaderView reader, LocalServer server)
    {
        using var rules = JsonDocument.Parse(File.ReadAllText(Rules("input-focus.json")));
        foreach (var rule in rules.RootElement.EnumerateArray())
        {
            var page = await Open(reader, server.Url("/input?html=" + Uri.EscapeDataString(rule.GetProperty("html").GetString()!)));
            await page.Core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
            await page.Core.ExecuteScriptAsync(rule.GetProperty("focus").GetString()!);
            await Task.Delay(100);
            bool editing = rule.GetProperty("editing").GetBoolean();
            await Until(() => page.Editing == editing);
            Assert(page.Editing == editing, rule.GetProperty("name").GetString()!);
            if (rule.TryGetProperty("then", out var then))
            {
                await page.Core.ExecuteScriptAsync(then.GetString()!);
                await Until(() => page.Editing == rule.GetProperty("thenEditing").GetBoolean());
                Assert(true, "input-after");
            }
        }
    }
    private static async Task Responses(ReaderView reader, LocalServer server)
    {
        using var rules = JsonDocument.Parse(File.ReadAllText(Rules("reading.json")));
        int id = 1;
        foreach (var rule in rules.RootElement.GetProperty("responses").EnumerateArray())
        {
            bool readable = rule.GetProperty("readable").GetBoolean();
            int status = rule.GetProperty("status").GetInt32();
            var url = server.Url($"/response?status={status}&body={(rule.GetProperty("hasBody").GetBoolean() ? 1 : 0)}");
            await reader.Model.SelectArticle(id);
            int selected = id++;
            while (server.Reads.TryDequeue(out _)) { }
            await reader.Pages.Show(new ArticleTarget(selected, url), []);
            await Until(() => reader.Pages.ShownId == selected && reader.Pages.Shown?.IsLoading == false);
            await Task.Delay(1200);
            Assert(reader.Pages.Shown!.IsShowingArticle == readable, $"response-{status}");
            Assert(server.Reads.Contains(selected) == readable, $"read-{status}");
        }
        while (server.Reads.TryDequeue(out _)) { }
        reader.ManualPages = false;
        await reader.Model.SelectArticle(40);
        await Until(() => reader.Pages.ShownId == 40 && reader.Pages.Shown?.IsPainted == true);
        await Task.Delay(100);
        await reader.Model.SelectArticle(41);
        await Until(() => reader.Pages.ShownId == 41);
        await Task.Delay(1200);
        Assert(server.Reads.Contains(40), "left-right-after-display");
        Assert(!server.Reads.Contains(42) && !server.Reads.Contains(43), "ahead-never-read");
        await reader.Model.SelectArticle(20);
        await reader.Model.SelectArticle(21);
        await Until(() => reader.Pages.ShownId == 21 && reader.Pages.Shown?.IsPainted == true);
        Assert(!server.Reads.Contains(20) && !reader.Model.Items.First(a => a.Id == 20).IsRead, "skipped-before-display");
        reader.ManualPages = true;
        await reader.Model.SelectArticle(30);
        bool premature = false;
        void Watch()
        {
            if (reader.Pages.Current is { IsPainted: false } && reader.Model.SelectedArticle?.IsRead == true) premature = true;
        }
        reader.Pages.Changed += Watch;
        try
        {
            var white = reader.Pages.Show(new ArticleTarget(30, server.Url("/white-start")), []);
            await Until(() => reader.Pages.ShownId == 30 && reader.Pages.Shown?.HasCommitted == true);
            Assert(reader.Pages.Shown!.IsPainted == false && !server.Reads.Contains(30) && !premature, "white-until-painted");
            await Until(() => reader.Pages.Shown?.IsPainted == true && server.Reads.Contains(30));
            Assert(!premature && reader.Model.SelectedArticle!.IsRead, "read-once-painted");
            await white;
        }
        finally { reader.Pages.Changed -= Watch; reader.ManualPages = false; }
    }
    internal static bool Post(MainWindow window, ushort key, uint? scanOverride = null)
    {
        var target = Native.GetFocus();
        if (target == 0 || target != window.Hwnd && !Native.IsChild(window.Hwnd, target)) return false;
        uint scan = scanOverride ?? Native.MapVirtualKeyW(key, 0);
        return Native.PostMessageW(target, 0x100, key, (nint)(1u | scan << 16)) &&
            Native.PostMessageW(target, 0x101, key, (nint)(0xc0000001u | scan << 16));
    }
    private static async Task Keys(ReaderView reader, MainWindow window, LocalServer server)
    {
        // The list cannot take focus until it has been laid out, which is slow while other checks start.
        await Until(() => reader.List.Focus(FocusState.Programmatic) && Native.GetFocus() != 0);
        Assert(Post(window, 0x4a), "post-list-j");
        await Until(() => reader.Model.SelectedId == 1 && reader.Pages.ShownId == 1);
        var page = (ArticleBrowser)reader.Pages.Shown!;
        await FocusPage(page, reader, window);
        Assert(Post(window, 0x4a), "post-page-j");
        await Until(() => reader.Model.SelectedId == 2);
        Assert(Post(window, 0x4b), "post-k");
        await Until(() => reader.Model.SelectedId == 1);
        reader.FocusSelection();
        bool old = reader.Model.SelectedArticle!.IsRead;
        Assert(Post(window, 0x4d), "post-m");
        await Until(() => reader.Model.SelectedArticle!.IsRead != old);
        Assert(Post(window, 0x52), "post-r");
        await Task.Delay(300);
        Assert(reader.Model.SelectedId == 1, "reload-selection");
        await Until(() => reader.Pages.ShownId == 1);
        page = (ArticleBrowser)reader.Pages.Shown!;
        await page.Core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
        await FocusPage(page, reader, window);
        await page.Core.ExecuteScriptAsync("document.querySelector('input').focus()");
        await Until(() => page.Editing);
        Assert(Post(window, 0x4a), "post-input-j");
        await Task.Delay(100);
        Assert(reader.Model.SelectedId == 1, "input-keeps-selection");
        await page.Core.ExecuteScriptAsync("document.activeElement.blur()");
        await Until(() => !page.Editing);
        reader.FocusSelection();
        await page.Core.ExecuteScriptAsync("document.querySelector('input').focus()");
        await Until(() => page.Editing);
        Assert(Post(window, 0xe5, Native.MapVirtualKeyW(0x4a, 0)), "post-input-ime-j");
        await Task.Delay(100);
        Assert(reader.Model.SelectedId == 1, "input-ime-keeps-selection");
        await page.Core.ExecuteScriptAsync("document.activeElement.blur()");
        await Until(() => !page.Editing);
        Assert(Post(window, 0xe5, Native.MapVirtualKeyW(0x4a, 0)), "post-ime-j");
        await Until(() => reader.Model.SelectedId == 2);
        foreach (var modifier in new[] { true, false })
            Assert(ReaderShortcuts.Resolve(0x4a, modifier, true, false, false, false, false).HasValue == !modifier, "modifier-condition");
        reader.ManualPages = true;
        await reader.Pages.Show(new ArticleTarget(2, server.Url("/slow/2")), []);
        await Until(() => reader.Pages.Current?.IsLoading == true);
        reader.ManualPages = false;
        Assert(Post(window, 0x4a), "post-loading-j");
        await Until(() => reader.Model.SelectedId == 3 && reader.Pages.ShownId == 3);
        for (int i = 0; i < 20; i++) Assert(Post(window, 0x4a), "post-rapid-j");
        await Until(() => reader.Model.SelectedId == 23 && reader.Pages.ShownId == 23);
        Assert(reader.Pages.OpenedId == 23, "rapid-last-page");
    }
    internal static async Task FocusPage(ArticleBrowser page, ReaderView reader, MainWindow window)
    {
        var bridge = new Microsoft.UI.Xaml.Controls.Button { Content = "再読み込み" };
        reader.Children.Add(bridge);
        try
        {
            bridge.Focus(FocusState.Programmatic);
            await Microsoft.UI.Xaml.Input.FocusManager.TryFocusAsync(page.Control, FocusState.Programmatic);
            await Task.Delay(50);
            Assert(window.PageHasNativeFocus, "native-page-focus");
        }
        finally { reader.Children.Remove(bridge); }
    }
    private static void Credentials()
    {
        var store = new CredentialTokenStore("NorenTest:" + Guid.NewGuid().ToString("N") + ":", 1);
        var server = new KonpeitoServer("http://127.0.0.1");
        try
        {
            store.Save(server, "test-one");
            Assert(store.Load(server) == "test-one", "credential-read");
            store.Save(server, "test-two");
            Assert(store.Load(server) == "test-two", "credential-overwrite");
            Assert(store.Has(server), "credential-exists");
            store.Delete(server);
            Assert(!store.Has(server) && store.Load(server) is null, "credential-deleted");
            var setting = new ServerSettingFile();
            Assert(setting.Server is null, "setting-absent");
            setting.Server = server.Origin.AbsoluteUri;
            Assert(new ServerSettingFile().Server == server.Origin.AbsoluteUri, "setting-read");
            setting.Server = null;
            Assert(new ServerSettingFile().Server is null, "setting-deleted");
        }
        finally { store.Delete(server); }
    }
}
