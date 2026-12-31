using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Noren.Core;
using Windows.Graphics;

namespace Noren;

public sealed partial class MainWindow : Window
{
    private readonly Connection connection;
    private readonly KeyHook hook;
    private ConnectionView? connectionView;
    private bool connectionOpen;
    private bool wasConnecting;
    internal ReaderView? Reader { get; private set; }
    internal nint Hwnd { get; }
    internal static int DialogCount;
    internal bool HasDialog => DialogCount != 0;
    internal bool ReaderVisible => Reader is not null && !connectionOpen && !connection.IsConnecting;
    internal bool ReaderIsKey => ReaderVisible && (Native.GetForegroundWindow() == Hwnd || hook.AssumeForeground);
    internal bool PageHasNativeFocus => Native.IsChild(Hwnd, Native.GetFocus()) &&
        (Native.Class(Native.GetFocus()).StartsWith("Chrome", StringComparison.Ordinal) || Native.Class(Native.GetFocus()).Contains("WebView", StringComparison.Ordinal));
    internal bool NativeInputFocused
    {
        get
        {
            var element = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
            while (element is not null)
            {
                if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }
    }
    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        Title = AppPaths.Name;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Noren.ico"));
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        UpdateTitleBarTheme();
        Root.ActualThemeChanged += (_, _) => UpdateTitleBarTheme();
        double scale = Native.GetDpiForWindow(Hwnd) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(1280 * scale), area.Width);
        int height = Math.Min((int)(844 * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(900 * scale), area.Width);
            presenter.PreferredMinimumHeight = Math.Min((int)(560 * scale), area.Height);
        }
#if NOREN_LOCAL
        connection = new Connection(new Local.MemoryTokens(), new Local.MemorySetting(),
            (server, token) => new KonpeitoClient(server, token), localOnly: true);
#else
        connection = new Connection(new CredentialTokenStore(), new ServerSettingFile(),
            (server, token) => new KonpeitoClient(server, token));
#endif
        connection.Changed += Update;
        hook = new KeyHook(this);
        Closed += (_, _) => { hook.Dispose(); Reader?.Close(); };
        Update();
        Root.Loaded += async (_, _) =>
        {
#if NOREN_LOCAL
            if (Local.Checks.Requested) return;
            var url = Environment.GetEnvironmentVariable("KONPEITO_URL");
            var token = Environment.GetEnvironmentVariable("KONPEITO_TOKEN");
            if (url is not null && token is not null)
            {
                connection.UrlText = url;
                await connection.Connect(token);
                return;
            }
#endif
            await connection.Restore();
        };
    }
    private void UpdateTitleBarTheme()
    {
        AppWindow.TitleBar.PreferredTheme = Root.ActualTheme == ElementTheme.Dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
    }
    internal void UpdateTitleStrip() => TitleStrip.Margin = new Thickness(ReaderVisible ? Reader!.PageLeft : 0, 0, 0, 0);
    private void Update()
    {
        if (connection.IsConnecting && !wasConnecting) connectionOpen = true;
        wasConnecting = connection.IsConnecting;
        if (connection.Model is { } model && (Reader is null || !ReferenceEquals(Reader.Model, model)))
        {
            if (Reader is { } old) { old.Close(); Root.Children.Remove(old); }
            Reader = new ReaderView(model, this);
            Reader.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (ReaderVisible) Reader?.FocusSidebar();
            });
            connectionOpen = false;
        }
        if (connection.Model is null && Reader is not null)
        {
            Reader.Close();
            Root.Children.Remove(Reader);
            Reader = null;
            connectionOpen = false;
        }
        if (Reader is not null && !connectionOpen && !connection.IsConnecting)
        {
            if (!Root.Children.Contains(Reader)) Root.Children.Insert(0, Reader);
            Reader.Visibility = Visibility.Visible;
            if (connectionView is not null) connectionView.Visibility = Visibility.Collapsed;
        }
        else
        {
            connectionView ??= new ConnectionView(connection, () =>
            {
                connectionOpen = false; Update();
                DispatcherQueue.TryEnqueue(() =>
                {
                    Reader?.FocusSidebar();
                    Reader?.FocusSelection();
                });
            });
            if (Reader is not null) Reader.Visibility = Visibility.Collapsed;
            connectionView.CanClose = Reader is not null && !connection.IsConnecting;
            connectionView.Refresh();
            bool opening = !Root.Children.Contains(connectionView) || connectionView.Visibility != Visibility.Visible;
            if (!Root.Children.Contains(connectionView)) Root.Children.Add(connectionView);
            connectionView.Visibility = Visibility.Visible;
            if (opening) DispatcherQueue.TryEnqueue(() =>
            {
                if (connectionView is { Visibility: Visibility.Visible } view) view.FocusUrl();
            });
        }
        UpdateTitleStrip();
    }
    internal void OpenConnection() { connectionOpen = true; Update(); }
#if NOREN_LOCAL
    internal Connection Connection => connection;
    internal void AddCheckBand(FrameworkElement band)
    {
        Root.RowDefinitions.Add(new RowDefinition());
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(band, 1);
        Root.Children.Add(band);
    }
    internal void AssumeForeground() => hook.AssumeForeground = true;
#endif
}
