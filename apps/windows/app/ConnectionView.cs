using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Noren.Core;
using Windows.System;

namespace Noren;

internal sealed partial class ConnectionView : Grid
{
    private readonly Connection connection;
    private readonly TextBox url = new();
    private readonly PasswordBox token = new();
    private readonly TextBlock saved = new() { Text = "保存済み" };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button connect = new() { Content = "つなぐ" };
    private readonly Button forget = new() { Content = "接続を消す" };
    private readonly Button close = new() { Content = "閉じる" };
    private readonly ProgressRing progress = new() { Width = 20, Height = 20 };
    private bool updating;
    internal bool CanClose { set => close.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
#if NOREN_LOCAL
    internal TextBox UrlField => url;
    internal PasswordBox TokenField => token;
    internal Button ConnectButton => connect;
#endif
    internal ConnectionView(Connection connection, Action onClose)
    {
        this.connection = connection;
        Style = (Style)Application.Current.Resources["ConnectionSurface"];
        var panel = new StackPanel { Width = 460, Padding = new Thickness(16), Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (name, input) in new (string, FrameworkElement)[] { ("konpeito の URL", url), ("アクセストークン", token) })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var label = new TextBlock { Text = name, Width = 108, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            input.Width = 312;
            AutomationProperties.SetLabeledBy(input, label);
            row.Children.Add(label);
            row.Children.Add(input);
            panel.Children.Add(row);
        }
        var buttons = new Grid { Width = 312, HorizontalAlignment = HorizontalAlignment.Right };
        var start = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in new UIElement[] { connect, progress, close }) start.Children.Add(child);
        buttons.Children.Add(start);
        forget.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(forget);
        foreach (var child in new FrameworkElement[] { saved, error, buttons })
        {
            child.Width = 312;
            child.HorizontalAlignment = HorizontalAlignment.Right;
            panel.Children.Add(child);
        }
        Children.Add(panel);
        Loaded += (_, _) => FocusUrl();
        saved.Style = (Style)Application.Current.Resources["SecondaryText"];
        error.Style = (Style)Application.Current.Resources["ErrorText"];
        url.TextChanged += (_, _) => { if (!updating) SyncUrl(); };
        url.LostFocus += (_, _) => { SyncUrl(); connection.CheckDestination(); };
        connection.TokenDiscarded += () => token.Password = "";
        url.KeyDown += async (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; await Connect(); } };
        token.KeyDown += async (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; await Connect(); } };
        connect.Click += async (_, _) => await Connect();
        close.Click += (_, _) => onClose();
        forget.Click += async (_, _) =>
        {
            var dialog = ForgetDialog();
            MainWindow.DialogCount++;
            try { if (await dialog.ShowAsync() == ContentDialogResult.Primary) { connection.Forget(); token.Password = ""; } }
            finally { MainWindow.DialogCount--; }
        };
    }
    internal ContentDialog ForgetDialog()
    {
        const string title = "konpeito への接続を消しますか?";
        var heading = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch };
        heading.Children.Add(new Image { Width = 58, Height = 58, HorizontalAlignment = HorizontalAlignment.Center,
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Noren.png"))) });
        heading.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        heading.Children.Add(new TextBlock { Text = "保存したアクセストークンをこの PC から消します。もう一度つなぐには、トークンの入力が要ります。",
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        var destructive = (Style)XamlReader.Load("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
                <Setter Property="Foreground" Value="{ThemeResource SystemFillColorCriticalBrush}" />
            </Style>
            """);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Content = heading,
            PrimaryButtonText = "消す", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = destructive };
        AutomationProperties.SetName(dialog, title);
        return dialog;
    }
    private void SyncUrl()
    {
        if (connection.UrlText != url.Text) connection.UrlText = url.Text;
    }
    private async Task Connect()
    {
        if (connection.IsConnecting) return;
        SyncUrl();
        await connection.Connect(token.Password);
        if (connection.Model is not null && connection.Message is null) token.Password = "";
    }
    internal void FocusUrl()
    {
        if (Visibility != Visibility.Visible || XamlRoot is not { } root) return;
        var focused = FocusManager.GetFocusedElement(root) as DependencyObject;
        while (focused is not null)
        {
            if (ReferenceEquals(focused, this)) return;
            focused = VisualTreeHelper.GetParent(focused);
        }
        url.Focus(FocusState.Programmatic);
    }
    internal void Refresh()
    {
        updating = true;
        url.Text = connection.UrlText;
        updating = false;
        saved.Visibility = connection.HasSavedToken ? Visibility.Visible : Visibility.Collapsed;
        error.Text = connection.Message ?? "";
        error.Visibility = string.IsNullOrEmpty(connection.Message) ? Visibility.Collapsed : Visibility.Visible;
        connect.IsEnabled = !connection.IsConnecting;
        forget.IsEnabled = !connection.IsConnecting && connection.HasSavedConnection;
        progress.IsActive = connection.IsConnecting;
        progress.Visibility = connection.IsConnecting ? Visibility.Visible : Visibility.Collapsed;
    }
}
