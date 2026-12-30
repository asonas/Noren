using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Noren.Core;
using Windows.System;

namespace Noren;

internal sealed partial class ConnectionView : Grid
{
    private readonly Connection connection;
    private readonly TextBox url = new() { Header = "konpeito の URL" };
    private readonly PasswordBox token = new() { Header = "アクセストークン" };
    private readonly TextBlock saved = new() { Text = "保存済み" };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button connect = new() { Content = "つなぐ" };
    private readonly Button forget = new() { Content = "接続を消す" };
    private readonly Button close = new() { Content = "閉じる" };
    private readonly ProgressRing progress = new() { Width = 20, Height = 20 };
    private bool updating;
    internal bool CanClose { set => close.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
    internal ConnectionView(Connection connection, Action onClose)
    {
        this.connection = connection;
        Style = (Style)Application.Current.Resources["ConnectionSurface"];
        var panel = new StackPanel { Width = 460, Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var child in new UIElement[] { connect, progress, forget, close }) buttons.Children.Add(child);
        foreach (var child in new UIElement[] { url, token, saved, error, buttons }) panel.Children.Add(child);
        Children.Add(panel);
        saved.Style = (Style)Application.Current.Resources["SecondaryText"];
        error.Style = (Style)Application.Current.Resources["ErrorText"];
        url.TextChanged += (_, _) => { if (!updating) connection.UrlText = url.Text; };
        url.KeyDown += async (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; await Connect(); } };
        token.KeyDown += async (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; await Connect(); } };
        connect.Click += async (_, _) => await Connect();
        close.Click += (_, _) => onClose();
        forget.Click += async (_, _) =>
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "konpeito への接続を消しますか?",
                Content = "保存したアクセストークンをこの PC から消します。もう一度つなぐには、トークンの入力が要ります。",
                PrimaryButtonText = "消す", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Close };
            MainWindow.DialogCount++;
            try { if (await dialog.ShowAsync() == ContentDialogResult.Primary) { connection.Forget(); token.Password = ""; } }
            finally { MainWindow.DialogCount--; }
        };
    }
    private async Task Connect()
    {
        if (connection.IsConnecting) return;
        await connection.Connect(token.Password);
        if (connection.Model is not null) token.Password = "";
    }
    internal void Refresh()
    {
        updating = true;
        url.Text = connection.UrlText;
        updating = false;
        saved.Visibility = connection.HasSavedToken ? Visibility.Visible : Visibility.Collapsed;
        error.Text = connection.Message ?? "";
        connect.IsEnabled = !connection.IsConnecting;
        forget.IsEnabled = !connection.IsConnecting && connection.HasSavedConnection;
        progress.IsActive = connection.IsConnecting;
        progress.Visibility = connection.IsConnecting ? Visibility.Visible : Visibility.Collapsed;
    }
}
