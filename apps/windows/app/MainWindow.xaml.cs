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
    internal ReaderView? Reader { get; private set; }
    internal nint Hwnd { get; }
    internal static int DialogCount;
    internal bool HasDialog => DialogCount != 0;
    internal bool ReaderVisible => Reader is not null && !connectionOpen;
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
        Title = AppPaths.Name;
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        double scale = Native.GetDpiForWindow(Hwnd) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(1100 * scale), (int)(760 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(700 * scale);
            presenter.PreferredMinimumHeight = (int)(480 * scale);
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
    private void Update()
    {
        if (connection.Model is { } model && (Reader is null || !ReferenceEquals(Reader.Model, model)))
        {
            if (Reader is { } old) { old.Close(); Root.Children.Remove(old); }
            Reader = new ReaderView(model, this);
            connectionOpen = false;
        }
        if (connection.Model is null && Reader is not null)
        {
            Reader.Close();
            Root.Children.Remove(Reader);
            Reader = null;
            connectionOpen = false;
        }
        if (Reader is not null && !connectionOpen)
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
                DispatcherQueue.TryEnqueue(() => Reader?.FocusSelection());
            });
            if (Reader is not null) Reader.Visibility = Visibility.Collapsed;
            connectionView.CanClose = Reader is not null;
            connectionView.Refresh();
            if (!Root.Children.Contains(connectionView)) Root.Children.Add(connectionView);
            connectionView.Visibility = Visibility.Visible;
        }
    }
    internal void OpenConnection() { connectionOpen = true; Update(); }
#if NOREN_LOCAL
    internal Connection Connection => connection;
    internal void AddCheckBand(UIElement band)
    {
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition());
        foreach (FrameworkElement child in Root.Children) Grid.SetRow(child, 1);
        Root.Children.Add(band);
    }
    internal void AssumeForeground() => hook.AssumeForeground = true;
#endif
}
