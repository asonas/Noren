using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Markup;
using Microsoft.Web.WebView2.Core;
using Noren.Core;
using Windows.UI;

namespace Noren;

internal sealed partial class PageStage : Grid, IPageStage
{
    private readonly List<ArticleBrowser> pages = [];
    private readonly Border cover;
    private readonly TextBlock message;
    private readonly ProgressRing progress;
    private readonly StackPanel guidance;
    private readonly Border key;
    private readonly Microsoft.UI.Xaml.Shapes.Path unlinked;
    private Task<CoreWebView2Environment>? environment;
    private int z;
    internal ArticleBrowser? Top { get; private set; }
    internal Color Backdrop { get; set; } = Color.FromArgb(255, 255, 255, 255);
    internal event Action? Changed;
    internal event Action<int>? ScriptKey;
    internal bool Covered => cover.Visibility == Visibility.Visible;
    internal PageStage()
    {
        message = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        progress = new ProgressRing { Width = 16, Height = 16, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        guidance = new StackPanel { Spacing = 8, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        key = new Border { Width = 23, Height = 23, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Style = (Style)Application.Current.Resources["ReaderBand"],
            Child = new TextBlock { Text = "j", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        unlinked = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load("""
            <Path xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                Width="24" Height="24" Stroke="{ThemeResource TextFillColorSecondaryBrush}"
                StrokeThickness="1.8" StrokeStartLineCap="Round" StrokeEndLineCap="Round"
                Data="M11 6l2-2a5 5 0 0 1 7 7l-2 2 M6 11l-2 2a5 5 0 0 0 7 7l2-2 M8 2v3 M2 8h3 M16 19v3 M19 16h3" />
            """);
        guidance.Children.Add(key);
        guidance.Children.Add(unlinked);
        guidance.Children.Add(progress);
        guidance.Children.Add(message);
        AutomationProperties.SetAccessibilityView(key, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(unlinked, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        cover = new Border { Child = guidance, Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(cover, 1_000_000); // The largest value that WinUI accepts.
        Children.Add(cover);
    }
    internal Task<CoreWebView2Environment> EnvironmentAsync() => environment ??= MakeEnvironment();
    private static async Task<CoreWebView2Environment> MakeEnvironment()
    {
        var options = new CoreWebView2EnvironmentOptions
        { Language = Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault() ?? "ja" };
        return await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(AppPaths.Data, "WebView2"), options);
    }
    public IArticlePage Create(bool ahead)
    {
        var page = new ArticleBrowser(this, ahead);
        pages.Add(page);
        Children.Add(page.Control);
        Canvas.SetZIndex(page.Control, Top is null ? 0 : Canvas.GetZIndex(Top.Control) - 1);
        return page;
    }
    public void Place(IArticlePage page)
    {
        var browser = (ArticleBrowser)page;
        Canvas.SetZIndex(browser.Control, Top is null ? 0 : Canvas.GetZIndex(Top.Control) - 1);
        browser.Place();
    }
    public async Task Raise(IArticlePage page)
    {
        var browser = (ArticleBrowser)page;
        await RenderTwice();
        if (browser.Closed) return;
        Top?.SetInteractive(false);
        Top = browser;
        Canvas.SetZIndex(browser.Control, ++z);
        browser.SetInteractive(true);
        _ = browser.RememberBackground();
        await RenderTwice();
        Notify();
    }
    private static async Task RenderTwice()
    {
        for (var frame = 0; frame < 2; frame++)
        {
            var rendered = new TaskCompletionSource();
            EventHandler<object> handler = (_, _) => rendered.TrySetResult();
            CompositionTarget.Rendering += handler;
            try { await rendered.Task.WaitAsync(TimeSpan.FromMilliseconds(500)); }
            catch (TimeoutException) { }
            finally { CompositionTarget.Rendering -= handler; }
        }
    }
    public async Task Cover(bool visible)
    {
        var changed = Covered != visible;
        cover.Background = new SolidColorBrush(Backdrop);
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        double brightness = 0.2126 * Linear(Backdrop.R) + 0.7152 * Linear(Backdrop.G) + 0.0722 * Linear(Backdrop.B);
        message.Foreground = new SolidColorBrush(brightness < 0.179
            ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0));
        progress.Foreground = message.Foreground;
        message.Text = "ページを開きます";
        guidance.Orientation = Orientation.Horizontal;
        key.Visibility = unlinked.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(guidance, "ページを開きます");
        AutomationProperties.SetName(message, "ページを開きます");
        progress.Visibility = Visibility.Visible;
        cover.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (changed) await RenderTwice();
        // A drawn frame can reach the screen later than the removal of the page below, which the caller does next.
        if (changed && visible) await Task.Delay(100);
    }
    internal void Hint(string? text)
    {
        if (text is null) { _ = Cover(false); return; }
        cover.ClearValue(Border.BackgroundProperty);
        cover.Style = (Style)Application.Current.Resources["HintCover"];
        message.ClearValue(TextBlock.ForegroundProperty);
        message.Style = (Style)Application.Current.Resources["SecondaryText"];
        bool unselected = text == "j で最初の記事を開く";
        message.Text = unselected ? "で最初の記事を開く" : text;
        guidance.Orientation = unselected ? Orientation.Horizontal : Orientation.Vertical;
        key.Visibility = unselected ? Visibility.Visible : Visibility.Collapsed;
        unlinked.Visibility = unselected ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(guidance, text);
        AutomationProperties.SetName(message, text);
        progress.Visibility = Visibility.Collapsed;
        cover.Visibility = Visibility.Visible;
    }
    internal void Remove(ArticleBrowser browser)
    {
        foreach (var child in pages.Where(page => ReferenceEquals(page.Opener, browser)).ToArray()) child.Close();
        pages.Remove(browser);
        Children.Remove(browser.Control);
        if (ReferenceEquals(Top, browser)) Top = null;
        Notify();
    }
    internal void Notify() => Changed?.Invoke();
    internal void Key(int key) => ScriptKey?.Invoke(key);
    internal async Task OpenWindow(ArticleBrowser opener, CoreWebView2NewWindowRequestedEventArgs args)
    {
        var completion = args.GetDeferral();
        bool completed = false;
        args.Handled = true;
        try
        {
            if (!ReferenceEquals(Top, opener)) return;
            if (!ArticleBrowser.Allowed(args.Uri)) { opener.SetError("この URL は開けません"); return; }
            var child = (ArticleBrowser)Create(false);
            child.Opener = opener;
            try
            {
                await child.Ready();
                if (opener.Closed || child.Closed) { child.Close(); return; }
                args.NewWindow = child.Core;
                completion.Complete();
                completed = true;
                var started = System.Diagnostics.Stopwatch.StartNew();
                TimeSpan? committed = null;
                Task<bool>? probing = null;
                int probeNavigation = 0;
                while (!child.Closed && !child.IsPainted && started.Elapsed < TimeSpan.FromSeconds(10))
                {
                    if (child.HasCommitted) committed ??= started.Elapsed;
                    if (committed is { } at && started.Elapsed - at >= TimeSpan.FromSeconds(1)) break;
                    if (probing is { IsCompleted: true } && probeNavigation == child.Navigation && child.Unheard && await probing)
                    { child.Painted(); break; }
                    if (child.HasCommitted && child.Unheard && (probing is null || probing.IsCompleted))
                    {
                        probeNavigation = child.Navigation;
                        probing = child.ProbePaint();
                    }
                    await Task.Delay(20);
                }
#if NOREN_LOCAL
                child.PopupTimedOut = !child.IsPainted;
#endif
                if (opener.Closed || child.Closed || !ReferenceEquals(Top, opener)) { child.Close(); return; }
                await Raise(child);
            }
            catch { child.Close(); opener.SetError("ページを開けませんでした"); }
        }
        finally { if (!completed) completion.Complete(); }
    }
    internal async void CloseWindow(ArticleBrowser browser)
    {
        var opener = browser.Opener;
        if (opener is null) return;
        try { if (!opener.Closed) await Raise(opener); }
        catch { opener.SetError("ページを開けませんでした"); }
        finally { browser.Close(); }
    }
    internal void ReplaceControl(WebView2 previous, WebView2 replacement)
    {
        Canvas.SetZIndex(replacement, Canvas.GetZIndex(previous));
        Children.Remove(previous);
        Children.Add(replacement);
    }
    internal void CloseAll()
    {
        foreach (var page in pages.ToArray()) page.Close();
    }
#if NOREN_LOCAL
    internal bool AheadReady(Uri url) => pages.Any(page => page.RequestedUrl == url && page.HasCommitted && !page.IsLoading);
#endif
}
