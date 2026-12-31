using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Noren.Core;

namespace Noren.Local;

internal static partial class Checks
{
    // This runner deliberately does not use Assert: every case must get a result.
    private static async Task<bool> Browser(MainWindow window, TimeSpan budget)
    {
        string[] names = ["popup-open", "popup-keys", "popup-keys-cross", "popup-back", "popup-article-change", "download", "scheme",
            "refused", "ahead-quiet", "dialog", "crash", "crash-ahead", "fragment", "connection-roundtrip"];
        using var deadline = new CancellationTokenSource(budget > TimeSpan.Zero ? budget : TimeSpan.FromMilliseconds(1));
        using var server = new LocalServer { PageKind = "browser" };
        bool all = true;
        Exception? setupError = null;
        try
        {
            window.Connection.UrlText = server.Origin.AbsoluteUri;
            await window.Connection.Connect("local-check-token").WaitAsync(deadline.Token);
            await BrowserWait(() => window.Reader is { Model.IsLoading: false }, deadline.Token);
        }
        catch (Exception error) { setupError = error; }
        if (Environment.GetEnvironmentVariable("NOREN_ONLY") is { Length: > 0 } only) names = only.Split(',');
        foreach (string name in names)
        {
            var values = new Dictionary<string, object?>();
            bool ok = false;
            // A stuck case cannot consume the entire run. All awaited polling and CDP
            // calls observe this token; late WebView events are disposed in finally.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            limit.CancelAfter(name == "crash" ? 5000 : name is "refused" or "fragment" ? 3300 : 2800);
            try
            {
                if (setupError is not null) throw new InvalidOperationException("browser setup failed", setupError);
                limit.Token.ThrowIfCancellationRequested();
                var reader = window.Reader!;
                window.CloseLookConnection();
                reader.ManualPages = true;
                reader.Pages.Close();
                reader.Stage.CloseAll();
                await reader.Model.SelectArticle(1).WaitAsync(limit.Token);
                await BrowserCase(name, window, reader, server, values, limit.Token);
                ok = true;
            }
            catch (Exception error) { values["error"] = error.ToString(); }
            finally
            {
                try
                {
                    if (!ok && window.Reader is { } failedReader)
                    {
                        values["selectedId"] = failedReader.Model.SelectedId;
                        values["shownId"] = failedReader.Pages.ShownId;
                        values["hasDialogAtFailure"] = window.HasDialog;
                        values["webViewsAtFailure"] = failedReader.Stage.Children.OfType<WebView2>().Count();
                        if (failedReader.Stage.Top is { } top)
                        {
                            values["topUrl"] = top.RequestedUrl?.AbsoluteUri;
                            values["topError"] = top.Error;
                            values["topLoading"] = top.IsLoading;
                            values["topInteractive"] = top.Control.IsHitTestVisible;
                            values["topCommitted"] = top.HasCommitted;
                            values["topShowingArticle"] = top.IsShowingArticle;
                        }
                    }
                }
                catch (Exception error) { values["snapshotError"] = error.ToString(); }
                try
                {
                    if (window.Content.XamlRoot is { } root)
                        foreach (var dialog in BrowserDialogs(root)) dialog.Hide();
                    if (window.Reader is { } reader)
                    {
                        reader.ManualPages = true;
                        reader.Pages.Close();
                        reader.Stage.CloseAll();
                    }
                }
                catch (Exception error) { ok = false; values["cleanupError"] = error.ToString(); }
            }
            all &= ok;
            Log(writer =>
            {
                writer.WriteString("event", "check"); writer.WriteString("name", name); writer.WriteBoolean("ok", ok);
                foreach (var (key, value) in values)
                {
                    if (value is bool flag) writer.WriteBoolean(key, flag);
                    else if (value is int number) writer.WriteNumber(key, number);
                    else writer.WriteString(key, value?.ToString());
                }
            });
        }
        return all;
    }

    private static async Task BrowserWait(Func<bool> condition, CancellationToken token)
    {
        while (!condition()) await Task.Delay(20, token);
        token.ThrowIfCancellationRequested();
    }
    private static Task<string> BrowserScript(ArticleBrowser page, string script, CancellationToken token) =>
        page.Core.ExecuteScriptAsync(script).AsTask().WaitAsync(token);
    private static async Task BrowserScriptWait(ArticleBrowser page, string script, CancellationToken token)
    {
        while (await BrowserScript(page, script, token) != "true") await Task.Delay(20, token);
    }
    private static void BrowserRequire(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
    private static async Task<ArticleBrowser> BrowserOpen(ReaderView reader, Uri url, CancellationToken token, int id = 1,
        ArticleTarget[]? next = null)
    {
        await reader.Pages.Show(new ArticleTarget(id, url), next ?? []).WaitAsync(token);
        await BrowserWait(() => reader.Pages.ShownId == id && reader.Stage.Top is { IsLoading: false } page &&
            page.RequestedUrl == url && page.Control.IsHitTestVisible, token);
        return reader.Stage.Top!;
    }
    private static async Task BrowserClick(ArticleBrowser page, string id, CancellationToken token)
    {
        string point = await BrowserScript(page,
            $"(()=>{{const r=document.getElementById('{id}').getBoundingClientRect();return {{x:r.x+r.width/2,y:r.y+r.height/2}}}})()", token);
        using var position = JsonDocument.Parse(point);
        double x = position.RootElement.GetProperty("x").GetDouble(), y = position.RootElement.GetProperty("y").GetDouble();
        foreach (string type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            string args = FormattableString.Invariant($"{{\"type\":\"{type}\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"clickCount\":1}}");
            await page.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", args).AsTask().WaitAsync(token);
        }
    }
    private static async Task<ArticleBrowser> BrowserPopup(ReaderView reader, ArticleBrowser parent, CancellationToken token)
    {
        await BrowserScript(parent, "document.querySelector('#message').textContent=''", token);
        var opening = System.Diagnostics.Stopwatch.StartNew();
        await BrowserClick(parent, "popup", token);
        await BrowserWait(() => reader.Stage.Top is { } top && top != parent && top.Opener == parent && !top.IsLoading, token);
        Log(writer => { writer.WriteString("event", "popup"); writer.WriteNumber("ms", opening.ElapsedMilliseconds); writer.WriteBoolean("painted", reader.Stage.Top!.IsPainted); });
        return reader.Stage.Top!;
    }
    private static ContentDialog[] BrowserDialogs(XamlRoot root)
    {
        var found = new List<ContentDialog>();
        void Visit(DependencyObject node)
        {
            if (node is ContentDialog dialog && !found.Contains(dialog)) found.Add(dialog);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Visit(VisualTreeHelper.GetChild(node, i));
        }
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
            if (popup.Child is { } child) Visit(child);
        return found.ToArray();
    }
    private static void BrowserJ(MainWindow window, ReaderView reader)
    {
        reader.FocusSelection();
        BrowserRequire(Post(window, 0x4a), "could not post j");
    }
    private static async Task BrowserCrash(ArticleBrowser page, CancellationToken token)
    {
        var core = page.Core;
        var failed = new TaskCompletionSource();
        void Failed(object? sender, CoreWebView2ProcessFailedEventArgs args)
        {
            if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or
                CoreWebView2ProcessFailedKind.BrowserProcessExited) failed.TrySetResult();
        }
        // Page.crash may never answer the CDP command. Observe its error separately,
        // and synchronize on the actual process failure instead.
        static async Task Observe(Task command) { try { await command; } catch { } }
        core.ProcessFailed += Failed;
        try
        {
            _ = Observe(core.CallDevToolsProtocolMethodAsync("Page.crash", "{}").AsTask());
            await failed.Task.WaitAsync(token);
        }
        finally { core.ProcessFailed -= Failed; }
    }
    private static async Task BrowserCase(string name, MainWindow window, ReaderView reader, LocalServer server,
        Dictionary<string, object?> values, CancellationToken token)
    {
        Uri url = server.Url("/browser/1");
        if (name is "ahead-quiet" or "crash-ahead")
        {
            int id = name == "ahead-quiet" ? 21 : 23;
            await reader.Model.SelectArticle(id).WaitAsync(token);
            ArticleBrowser? ahead = null;
            switching = page => { if (page.RequestedUrl == server.Url($"/browser/{id + 1}")) ahead = page; };
            try
            {
                var parent = await BrowserOpen(reader, server.Url($"/browser/{id}"), token, id,
                    [new ArticleTarget(id + 1, server.Url($"/browser/{id + 1}"))]);
                await BrowserWait(() => ahead is { IsLoading: false, HasCommitted: true }, token);
                string before = await BrowserScript(ahead!, "window.loadToken", token);
                if (name == "ahead-quiet")
                {
                    await BrowserScriptWait(ahead!, "window.quietFinished===true && window.permission==='denied'", token);
                    values["muted"] = ahead!.Core.IsMuted;
                    values["dialogs"] = BrowserDialogs(window.Content.XamlRoot).Length;
                    values["topIsParent"] = reader.Stage.Top == parent;
                    values["webViews"] = reader.Stage.Children.OfType<WebView2>().Count();
                    BrowserRequire(ahead.Core.IsMuted && !window.HasDialog && (int)values["dialogs"]! == 0 &&
                        reader.Stage.Top == parent && (int)values["webViews"]! == 2, "ahead was not quiet");
                }
                else
                {
                    var control = ahead!.Control;
                    await BrowserCrash(ahead, token);
                    await Task.Delay(100, token);
                    values["aheadControlUnchanged"] = ahead.Control == control;
                    BrowserRequire(ahead.Control == control, "ahead recovered before promotion");
                }
                reader.ManualPages = false;
                BrowserJ(window, reader);
                await BrowserWait(() => reader.Pages.ShownId == id + 1 && reader.Stage.Top == ahead &&
                    !ahead!.IsLoading && ahead.Control.IsHitTestVisible, token);
                await BrowserScriptWait(ahead!, "window.ticks>1 && document.querySelector('#content')!==null", token);
                values["mutedAfter"] = ahead!.Core.IsMuted;
                values["loadTokenChanged"] = before != await BrowserScript(ahead, "window.loadToken", token);
                BrowserRequire(!ahead.Core.IsMuted && (name != "crash-ahead" || (bool)values["loadTokenChanged"]!), "ahead did not resume/recover");
            }
            finally { switching = null; }
            return;
        }
        if (name == "refused")
        {
            using (var closed = new LocalServer()) url = closed.Origin;
        }
        if (name == "fragment") url = server.Url("/browser/31#section");
        int articleId = name == "fragment" ? 31 : name == "refused" ? 30 : 1;
        await reader.Model.SelectArticle(articleId).WaitAsync(token);
        while (server.Reads.TryDequeue(out _)) { }
        var page = await BrowserOpen(reader, url, token, articleId);
        switch (name)
        {
            case "popup-open":
            case "popup-keys":
            case "popup-keys-cross":
            case "popup-back":
            case "popup-article-change":
            {
                using var other = name == "popup-keys-cross" ? new LocalServer() : null;
                if (other is not null)
                    await BrowserScript(page, $"document.getElementById('popup').href='{other.Url("/browser/child").AbsoluteUri}'", token);
                var child = await BrowserPopup(reader, page, token);
                values["childInteractive"] = child.Control.IsHitTestVisible;
                values["parentInteractive"] = page.Control.IsHitTestVisible;
                values["sameParent"] = VisualTreeHelper.GetParent(child.Control) == reader.Stage;
                values["aboveParent"] = Canvas.GetZIndex(child.Control) > Canvas.GetZIndex(page.Control);
                if (name == "popup-open")
                {
                    values["painted"] = child.IsPainted;
                    values["timedOut"] = child.PopupTimedOut;
                    BrowserRequire(child.IsPainted && !child.PopupTimedOut, "popup used paint timeout");
                    await BrowserScriptWait(page, "document.querySelector('#message').textContent==='child-ready'", token);
                    values["openerMessage"] = await BrowserScript(page, "document.querySelector('#message').textContent", token);
                    BrowserRequire(child.Control.IsHitTestVisible && !page.Control.IsHitTestVisible &&
                        (bool)values["sameParent"]! && (bool)values["aboveParent"]!, "popup placement failed");
                }
                else if (name is "popup-keys" or "popup-keys-cross")
                {
                    await BrowserScript(child, "document.getElementById('content').innerHTML='<input id=target><button id=body>body</button>'", token);
                    await child.Core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}").AsTask().WaitAsync(token);
                    foreach (ushort key in new ushort[] { 0x4a, 0x4b })
                    {
                        await FocusPage(child, reader, window).WaitAsync(token);
                        await BrowserClick(child, "target", token);
                        BrowserRequire(window.PageHasNativeFocus && Post(window, key), "could not post input key");
                        await Task.Delay(350, token);
                        values[$"selected{key}"] = reader.Model.SelectedId;
                        values[$"value{key}"] = await BrowserScript(child, "document.getElementById('target').value", token);
                        BrowserRequire(reader.Model.SelectedId == articleId &&
                            (string?)values[$"value{key}"] == (key == 0x4a ? "\"j\"" : "\"jk\""), "popup input changed selection or lost text");
                    }
                    await FocusPage(child, reader, window).WaitAsync(token);
                    await BrowserClick(child, "body", token);
                    BrowserRequire(window.PageHasNativeFocus && Post(window, 0x4a), "could not post body j");
                    await BrowserWait(() => reader.Model.SelectedId == 2, token);
                    values["bodyMoved"] = true;
                }
                else if (name == "popup-back")
                {
                    child.Back();
                    await BrowserWait(() => child.Closed && reader.Stage.Top == page && page.Control.IsHitTestVisible, token);
                    values["backRestored"] = true;
                    child = await BrowserPopup(reader, page, token);
                    await BrowserScript(child, "window.close()", token);
                    await BrowserWait(() => child.Closed && reader.Stage.Top == page && page.Control.IsHitTestVisible, token);
                    values["closeRestored"] = true;
                }
                else
                {
                    reader.ManualPages = false;
                    BrowserJ(window, reader);
                    await BrowserWait(() => reader.Model.SelectedId == 2 && reader.Pages.ShownId == 2 && child.Closed, token);
                    values["childClosed"] = child.Closed;
                    values["childRemoved"] = !reader.Stage.Children.Contains(child.Control);
                    BrowserRequire((bool)values["childRemoved"]!, "popup remained after article change");
                }
                break;
            }
            case "download":
            {
                CoreWebView2DownloadOperation? operation = null;
                bool cancelled = false;
                string? file = null;
                void Download(object? sender, CoreWebView2DownloadStartingEventArgs args)
                {
                    cancelled = args.Cancel;
                    file = args.ResultFilePath;
                    operation = args.DownloadOperation;
                }
                page.Core.DownloadStarting += Download;
                try
                {
                    await BrowserClick(page, "download", token);
                    await BrowserWait(() => operation is not null && page.Error is not null && !page.IsLoading, token);
                    await Task.Delay(200, token);
                    values["cancelled"] = cancelled;
                    values["saved"] = File.Exists(file);
                    values["path"] = file;
                    values["downloadState"] = operation!.State.ToString();
                    values["message"] = page.Error;
                    BrowserRequire(cancelled && !File.Exists(file) &&
                        page.Error == "このファイルは表示できません", "attachment was saved or error changed");
                }
                finally { page.Core.DownloadStarting -= Download; }
                break;
            }
            case "scheme":
            {
                bool launched = false;
                void External(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args) { launched |= !args.Cancel; }
                page.Core.LaunchingExternalUriScheme += External;
                try
                {
                    await BrowserClick(page, "scheme", token);
                    await BrowserWait(() => page.Error is not null, token);
                    await Task.Delay(100, token);
                    values["externalNotCancelled"] = launched; values["message"] = page.Error;
                    BrowserRequire(!launched && page.Error == "この URL は開けません", "external scheme not blocked");
                }
                finally { page.Core.LaunchingExternalUriScheme -= External; }
                break;
            }
            case "refused":
            case "fragment":
                await Task.Delay(1200, token);
                values["read"] = server.Reads.Contains(articleId); values["message"] = page.Error;
                values["showingArticle"] = page.IsShowingArticle;
                BrowserRequire(name == "fragment" ? server.Reads.Contains(articleId) :
                    !server.Reads.Contains(articleId) && !page.IsShowingArticle && !string.IsNullOrEmpty(page.Error), "read/error state incorrect");
                break;
            case "dialog":
            {
                var script = BrowserScript(page, "alert('visible alert'); window.alertFinished=true", token);
                // ExecuteScript completion waits for the dialog; do not await it before Hide.
                await BrowserWait(() => window.HasDialog && BrowserDialogs(window.Content.XamlRoot).Length > 0, token);
                var dialogs = BrowserDialogs(window.Content.XamlRoot);
                values["dialogs"] = dialogs.Length; values["hasDialog"] = window.HasDialog;
                BrowserJ(window, reader);
                await Task.Delay(100, token);
                values["selectedDuring"] = reader.Model.SelectedId;
                foreach (var dialog in dialogs) dialog.Hide();
                await script;
                await BrowserScriptWait(page, "window.alertFinished===true", token);
                await BrowserWait(() => !window.HasDialog, token);
                BrowserRequire(dialogs.Length == 1 && (int?)values["selectedDuring"] == articleId, "dialog did not block j");
                break;
            }
            case "crash":
                for (int i = 1; i <= 3; i++)
                {
                    string previous = await BrowserScript(page, "window.loadToken", token);
                    var control = page.Control;
                    await BrowserCrash(page, token);
                    if (i < 3)
                    {
                        await BrowserWait(() => page.Control != control && !page.IsLoading, token);
                        await BrowserScriptWait(page, "document.querySelector('#content')!==null", token);
                        values[$"recovered{i}"] = previous != await BrowserScript(page, "window.loadToken", token) && page.RequestedUrl == url;
                        BrowserRequire((bool)values[$"recovered{i}"]!, "crash recovery did not reload same URL");
                    }
                    else
                    {
                        await BrowserWait(() => page.Error is not null, token);
                        values["message"] = page.Error; values["stopped"] = !page.IsLoading && page.Control == control;
                        BrowserRequire(page.Error == "ページを開けませんでした。再読み込みしてください" && (bool)values["stopped"]!, "crash loop did not stop");
                        page.Reload();
                        await BrowserWait(() => page.Control != control && !page.IsLoading, token);
                        await BrowserScriptWait(page, "document.querySelector('#content')!==null", token);
                        values["reloadRecovered"] = page.Error is null && page.RequestedUrl == url;
                        BrowserRequire((bool)values["reloadRecovered"]!, "Reload failed");
                    }
                }
                break;
            case "connection-roundtrip":
                await BrowserScript(page, "window.roundtrip='kept'", token);
                window.OpenConnection();
                values["connectionVisible"] = !window.ReaderVisible;
                window.CloseLookConnection();
                values["variable"] = await BrowserScript(page, "window.roundtrip", token);
                BrowserRequire((bool)values["connectionVisible"]! && window.ReaderVisible &&
                    (string?)values["variable"] == "\"kept\"", "connection roundtrip lost document");
                reader.ManualPages = false;
                BrowserJ(window, reader);
                await BrowserWait(() => reader.Model.SelectedId == 2 && reader.Pages.ShownId == 2, token);
                values["jResumed"] = true;
                break;
        }
    }
}
