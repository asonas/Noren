using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Noren.Core;
using Windows.UI;

namespace Noren;

internal sealed class ArticleBrowser : IArticlePage
{
    private readonly PageStage stage;
    private readonly HashSet<string> editors = [];
    private readonly string token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    private Task ready;
    private bool placed, crashed, interactive;
    private int navigation;
    private bool heard;
    internal int Navigation => navigation;
    // WebView2 loses the messages of the first page in a window with an opener, so the host asks that page instead.
    internal bool Unheard => Opener is not null && !heard;
#if NOREN_LOCAL
    internal bool PopupTimedOut { get; set; }
#endif
    private ulong navigationId;
    private DateTime lastCrash;
    private int crashCount;
    private Uri? requested;
    private bool hasBody = true, navigationFailed;
    private string? navigationUri;
    private int status;
    internal WebView2 Control { get; private set; }
    internal CoreWebView2 Core => Control.CoreWebView2 ?? throw new InvalidOperationException("ページを準備できませんでした");
    internal ArticleBrowser? Opener { get; set; }
    internal bool Closed { get; private set; }
    internal Uri? RequestedUrl => requested;
    internal bool Editing => editors.Count > 0;
    internal string? Error { get; private set; }
    public bool IsLoading { get; private set; }
    public bool HasCommitted { get; private set; }
    public bool IsShowingArticle { get; private set; }
    public bool IsPainted { get; private set; }
    public event Action? Changed;
    internal ArticleBrowser(PageStage stage, bool ahead)
    {
        this.stage = stage;
        placed = !ahead;
        Control = new WebView2 { Visibility = ahead ? Visibility.Collapsed : Visibility.Visible,
            Opacity = 1, IsHitTestVisible = false };
        ready = Initialize();
    }
    internal Task Ready() => ready;
    private string Script(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scripts", name))
        .Replace("__NOREN_EDITABLE__", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scripts", "editable.js")))
        .Replace("__NOREN_TOKEN__", token);
    private async Task Initialize()
    {
        // EnsureCoreWebView2Async needs the control attached to its XAML tree first.
        await Task.Yield();
        try
        {
            var environment = await stage.EnvironmentAsync();
            if (Closed) return;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.AllowHostInputProcessing = true;
            await Control.EnsureCoreWebView2Async(environment, options);
            if (Closed) { Control.Close(); return; }
            Core.IsMuted = true;
            Core.NavigationStarting += (_, args) =>
            {
                if (!Allowed(args.Uri)) { args.Cancel = true; SetError("この URL は開けません"); return; }
                navigation++;
                navigationId = args.NavigationId;
                editors.Clear();
                navigationUri = WithoutFragment(args.Uri);
                requested = new Uri(args.Uri);
                IsLoading = true;
                HasCommitted = IsPainted = false;
                // Response classification may arrive after commit or paint.
                IsShowingArticle = false; hasBody = true;
                navigationFailed = false;
                status = 0;
                Error = null;
                Notify();
            };
            Core.ContentLoading += (_, _) => { HasCommitted = true; Notify(); };
            Core.NavigationCompleted += Completed;
            Core.WebResourceResponseReceived += Response;
            Core.WebMessageReceived += (_, args) => Message(args, null);
            Core.FrameCreated += (_, args) => RegisterFrame(args.Frame);
            Core.HistoryChanged += (_, _) => stage.Notify();
            Core.SourceChanged += (_, _) => stage.Notify();
            Core.NewWindowRequested += async (_, args) => await stage.OpenWindow(this, args);
            Core.WindowCloseRequested += (_, _) => stage.CloseWindow(this);
            Core.LaunchingExternalUriScheme += (_, args) => { args.Cancel = true; SetError("この URL は開けません"); };
            Core.DownloadStarting += (_, args) => { args.Cancel = true; SetError("このファイルは表示できません"); };
            Core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            Core.ScriptDialogOpening += (sender, args) =>
            {
                if (!interactive) return;
                _ = ShowScriptDialog(args);
            };
            Core.Settings.AreDefaultScriptDialogsEnabled = false;
            Core.ProcessFailed += (_, args) =>
            {
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                    CoreWebView2ProcessFailedKind.RenderProcessExited)
                    ProcessFailed();
            };
            await Core.AddScriptToExecuteOnDocumentCreatedAsync(Script("input-focus.js"));
            await Core.AddScriptToExecuteOnDocumentCreatedAsync(Script("painted.js"));
            if (KeyHook.ScriptMode) await Core.AddScriptToExecuteOnDocumentCreatedAsync(Script("keys.js"));
            Core.IsMuted = !interactive;
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070002))
        { SetError("WebView2 Runtime が見つかりません"); }
        catch { SetError("ページを開けませんでした"); }
    }
    private async Task ShowScriptDialog(CoreWebView2ScriptDialogOpeningEventArgs args)
    {
        var deferral = args.GetDeferral();
        var input = new TextBox { Text = args.DefaultText };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = args.Message, TextWrapping = TextWrapping.Wrap });
        if (args.Kind == CoreWebView2ScriptDialogKind.Prompt) panel.Children.Add(input);
        var dialog = new ContentDialog { XamlRoot = Control.XamlRoot, Title = "ページからのメッセージ",
            Content = panel, PrimaryButtonText = "OK", CloseButtonText = "キャンセル" };
        MainWindow.DialogCount++;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                args.ResultText = input.Text;
                args.Accept();
            }
        }
        catch { }
        finally { MainWindow.DialogCount--; deferral.Complete(); }
    }
    internal static bool Allowed(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" or "about" or "blob" or "data";
    public async void Load(Uri url)
    {
        requested = url;
#if NOREN_LOCAL
        Local.Checks.Navigating(this);
#endif
        IsLoading = true;
        Notify();
        await ready;
        if (Closed) return;
        if (Control.CoreWebView2 is null)
        {
            IsLoading = IsShowingArticle = false;
            SetError(Error ?? "WebView2 Runtime が見つかりません");
            await PaintError();
            return;
        }
        if (!Allowed(url.AbsoluteUri)) { IsLoading = false; SetError("この URL は開けません"); return; }
        try
        {
            Core.Navigate(url.AbsoluteUri);
        }
        catch { IsLoading = false; SetError("ページを開けませんでした"); }
    }
    private static string WithoutFragment(string value) => value.Split('#', 2)[0];
    private void Response(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (Closed || WithoutFragment(args.Request.Uri) != navigationUri) return;
        if (args.Request.Headers.Contains("Sec-Fetch-Dest") && args.Request.Headers.GetHeader("Sec-Fetch-Dest") != "document") return;
        var headers = args.Response.Headers;
        hasBody = !(headers.Contains("Content-Length") &&
            long.TryParse(headers.GetHeader("Content-Length"), out long length) && length == 0);
        status = args.Response.StatusCode;
        Judge();
    }
    private async void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (Closed || args.NavigationId != navigationId) return;
        IsLoading = false;
        status = args.HttpStatusCode;
        navigationFailed = !args.IsSuccess && status < 400;
        Judge();
        if (navigationFailed)
        {
            IsShowingArticle = false;
            if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled && Error is null)
                Error = ErrorMessage(args.WebErrorStatus);
            int ticket = navigation;
            Notify();
            await Task.Delay(100);
            if (Closed || ticket != navigation) return;
            HasCommitted = true;
            if (placed) IsPainted = true;
        }
        Notify();
        if (interactive) await RememberBackground();
    }
    private void Judge()
    {
        IsShowingArticle = !navigationFailed && !(status is >= 500 and <= 599) && hasBody;
        Notify();
    }
    private void RegisterFrame(CoreWebView2Frame frame)
    {
        var ids = new HashSet<string>();
        frame.WebMessageReceived += (_, args) => Message(args, ids);
        frame.FrameCreated += (_, args) => RegisterFrame(args.Frame);
        frame.Destroyed += (_, _) => { foreach (var id in ids) editors.Remove(id); };
        frame.NavigationStarting += (_, _) => { foreach (var id in ids) editors.Remove(id); ids.Clear(); };
    }
    private void Message(CoreWebView2WebMessageReceivedEventArgs args, HashSet<string>? ids)
    {
        if (Closed) return;
        try
        {
            using var outer = JsonDocument.Parse(args.WebMessageAsJson);
            if (outer.RootElement.ValueKind != JsonValueKind.String) return;
            using var json = JsonDocument.Parse(outer.RootElement.GetString()!);
            var value = json.RootElement;
            if (value.GetProperty("token").GetString() != token) return;
            if (ids is null && args.Source != "about:blank") heard = true;
            switch (value.GetProperty("noren").GetString())
            {
                case "focus":
                    var id = value.GetProperty("id").GetString()!;
                    ids?.Add(id);
                    if (value.GetProperty("editing").GetBoolean()) editors.Add(id); else editors.Remove(id);
                    break;
                case "painted" when ids is null && placed && HasCommitted:
                    if (value.GetProperty("via").GetString() is not ("fcp" or "load")) break;
                    IsPainted = true;
                    Notify();
                    break;
                case "key" when KeyHook.ScriptMode && interactive && ReferenceEquals(stage.Top, this):
                    if (value.GetProperty("key").GetString() is { Length: 1 } key) stage.Key(char.ToUpperInvariant(key[0]));
                    break;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException) { }
    }
    internal async Task<bool> ProbePaint()
    {
        try
        {
            return await Core.ExecuteScriptAsync("document.visibilityState==='visible' && performance.getEntriesByType('paint').some(e=>e.name==='first-contentful-paint')") == "true";
        }
        catch { return false; }
    }
    internal void Painted() { IsPainted = true; Notify(); }
    internal async Task<bool> ProbeNonEditable()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            string script = "(()=>{const active=" + Script("editable.js") + ";let e=document.activeElement;while(e?.shadowRoot?.activeElement)e=e.shadowRoot.activeElement;return !e?.matches('iframe,frame') && !active.active()})()";
            string result = await Core.ExecuteScriptAsync(script).AsTask().WaitAsync(TimeSpan.FromMilliseconds(300));
            return started.Elapsed < TimeSpan.FromMilliseconds(300) && result == "true";
        }
        catch { return false; }
    }
    internal void Place()
    {
#if NOREN_LOCAL
        Local.Checks.Placing(this);
#endif
        placed = true;
        IsPainted = false;
        Control.Visibility = Visibility.Visible;
        Control.IsHitTestVisible = false;
        if (crashed && crashCount < 3) Recover();
        else if (!IsLoading && status == 0 && Error is not null) _ = PaintError();
    }
    private async Task PaintError()
    {
        await Task.Delay(100);
        if (!Closed && placed) { HasCommitted = IsPainted = true; Notify(); }
    }
    internal void SetInteractive(bool value)
    {
        interactive = value;
        Control.IsHitTestVisible = value;
        try { if (Control.CoreWebView2 is not null) Core.IsMuted = !value; }
        catch { }
    }
    internal async Task RememberBackground()
    {
        try
        {
            var raw = await Core.ExecuteScriptAsync(Script("background.js")).AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(500));
            using var json = JsonDocument.Parse(raw);
            var color = json.RootElement;
            if (!Closed && ReferenceEquals(stage.Top, this))
                stage.Backdrop = Color.FromArgb(255, color[0].GetByte(), color[1].GetByte(), color[2].GetByte());
        }
        catch { if (ReferenceEquals(stage.Top, this)) stage.Backdrop = Color.FromArgb(255, 255, 255, 255); }
    }
    private void ProcessFailed()
    {
        if (Closed) return;
        crashCount = DateTime.UtcNow - lastCrash < TimeSpan.FromSeconds(10) ? crashCount + 1 : 1;
        lastCrash = DateTime.UtcNow;
        IsShowingArticle = false;
        HasCommitted = IsPainted = false;
        crashed = true;
        if (crashCount >= 3) { IsLoading = false; SetError("ページを開けませんでした。再読み込みしてください"); return; }
        if (interactive) Control.DispatcherQueue.TryEnqueue(Recover);
        Notify();
    }
    private void Recover()
    {
        if (Closed || !crashed || requested is not { } url) return;
        crashed = false;
        var previous = Control;
        Control = new WebView2 { Visibility = previous.Visibility, Opacity = 1, IsHitTestVisible = interactive };
        stage.ReplaceControl(previous, Control);
        try { previous.Close(); } catch { }
        editors.Clear();
        ready = Initialize();
        Load(url);
    }
    internal void Back()
    {
        if (Control.CoreWebView2 is null) return;
        if (Core.CanGoBack) Core.GoBack(); else if (Opener is not null) stage.CloseWindow(this);
    }
    internal void Forward() { if (Control.CoreWebView2?.CanGoForward == true) Core.GoForward(); }
    internal void Reload()
    {
        crashCount = 0;
        if (crashed) Recover();
        else if (requested is { } url) Load(url);
    }
    internal void SetError(string text) { Error = text; Notify(); }
    private void Notify() { if (!Closed) { Changed?.Invoke(); stage.Notify(); } }
    public void Close()
    {
        if (Closed) return;
        Closed = true;
        editors.Clear();
        try { Control.Close(); } catch { }
        stage.Remove(this);
        Changed = null;
    }
    internal static string ErrorMessage(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "サーバーが見つかりません",
        CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ConnectionAborted or
        CoreWebView2WebErrorStatus.ConnectionReset => "サーバーにつながりません",
        CoreWebView2WebErrorStatus.Disconnected => "インターネットにつながっていません",
        CoreWebView2WebErrorStatus.Timeout => "時間内に応答がありませんでした",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired or
            CoreWebView2WebErrorStatus.CertificateIsInvalid or CoreWebView2WebErrorStatus.CertificateRevoked or
            CoreWebView2WebErrorStatus.ClientCertificateContainsErrors => "安全な接続ができませんでした",
        _ => $"ページを開けませんでした (WebView2 {(int)status})"
    };
}
