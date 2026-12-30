using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Noren.Core;

namespace Noren;

internal sealed partial class ReaderView : Grid
{
    internal ReaderModel Model { get; }
    internal PageStage Stage { get; } = new();
    internal ArticlePages Pages { get; }
    internal ListView List { get; } = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ObservableCollection<ArticleRow> items = [];
    private readonly TextBlock count = new();
    private readonly TextBlock banner = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel bannerPanel = new() { Orientation = Orientation.Horizontal, Spacing = 7 };
    private readonly ProgressRing bannerProgress = new() { Width = 16, Height = 16 };
    private readonly TextBlock empty = new() { Text = "未読の記事はありません", Margin = new Thickness(16) };
    private readonly Button more = new() { Content = "さらに読む", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button back = new() { Content = "戻る", Padding = new Thickness(8, 0, 8, 0) };
    private readonly Button forward = new() { Content = "進む", Padding = new Thickness(8, 0, 8, 0) };
    private readonly Button reload = new() { Content = "再読み込み", Padding = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock host = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock error = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressRing loading = new() { Width = 16, Height = 16 };
    private bool updating, closed;
    private ScrollViewer? scroll;
    internal bool Cold { get; set; }
#if NOREN_LOCAL
    internal bool ManualPages { get; set; }
#endif
    internal ReaderView(ReaderModel model, MainWindow owner)
    {
        Model = model;
        Pages = new ArticlePages(Stage);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        ColumnDefinitions.Add(new ColumnDefinition());
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());
        var heading = new Grid { Padding = new Thickness(16, 12, 12, 12), ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(new TextBlock { Text = "未読の記事", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(count, 1);
        count.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(count);
        var connect = new Button { Content = "接続" };
        connect.Click += (_, _) => owner.OpenConnection();
        Grid.SetColumn(connect, 2);
        heading.Children.Add(connect);
        left.Children.Add(heading);
        Grid.SetRow(bannerPanel, 1);
        bannerPanel.Margin = new Thickness(12, 0, 12, 8);
        bannerPanel.Children.Add(bannerProgress);
        bannerPanel.Children.Add(banner);
        left.Children.Add(bannerPanel);
        var listSlot = new Grid();
        Grid.SetRow(listSlot, 2);
        List.ItemsSource = items;
        List.ItemTemplate = (DataTemplate)Application.Current.Resources["ArticleTemplate"];
        List.ContainerContentChanging += OnContainer;
        List.SelectionChanged += async (_, _) =>
        {
            if (!updating && List.SelectedItem is ArticleRow row) await Model.SelectArticle(row.Article.Id);
        };
        List.Footer = more;
        more.Click += async (_, _) => await Model.LoadMore();
        listSlot.Children.Add(List);
        listSlot.Children.Add(empty);
        left.Children.Add(listSlot);
        Children.Add(left);
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition());
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        right.Children.Add(Stage);
        var toolbar = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 2, 8, 2) };
        for (var i = 0; i < 6; i++) toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        back.Click += (_, _) => Stage.Top?.Back();
        forward.Click += (_, _) => Stage.Top?.Forward();
        reload.Click += (_, _) => Stage.Top?.Reload();
        FrameworkElement[] controls = [back, forward, reload, host, loading, error];
        for (var i = 0; i < controls.Length; i++) { Grid.SetColumn(controls[i], i); toolbar.Children.Add(controls[i]); }
        Grid.SetRow(toolbar, 1);
        right.Children.Add(toolbar);
        Grid.SetColumn(right, 1);
        Children.Add(right);
        Model.Changed += ModelChanged;
        Pages.Displayed += Model.MarkDisplayed;
        Pages.Changed += BrowserChanged;
        Stage.Changed += BrowserChanged;
        Stage.ScriptKey += key =>
        {
            var command = ReaderShortcuts.Resolve(key, Native.Modifiers(), owner.ReaderIsKey,
                owner.HasDialog, owner.NativeInputFocused, false, Stage.Top?.Editing == true);
            if (command is { } value) Execute(value);
        };
        Loaded += (_, _) =>
        {
            if (scroll is not null) return;
            scroll = FindScroll(List);
            if (scroll is not null) scroll.ViewChanged += EndReached;
        };
        Refresh();
    }
    private static ScrollViewer? FindScroll(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScroll(child) is { } found) return found;
        }
        return null;
    }
    private async void EndReached(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (scroll is not null && scroll.ScrollableHeight > 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - 80 &&
            !Model.IsLoadingMore && Model.LastError is null) await Model.LoadMore();
    }
    private void ModelChanged(object? sender, ReaderChangedEventArgs args) => Refresh(args.Kind == ReaderChange.Replaced);
    private void Refresh(bool preserveOffset = false)
    {
        if (closed) return;
        double? offset = preserveOffset ? scroll?.VerticalOffset : null;
        updating = true;
        // Reconcile by id to keep realized containers and the scroll anchor during reloads.
        var wanted = Model.Items;
        Dictionary<int, int>? positions = null;
        for (int index = 0; index < wanted.Count; index++)
        {
            var article = wanted[index];
            if (index >= items.Count || items[index].Article.Id != article.Id)
            {
                positions ??= items.Select((row, position) => (row.Article.Id, position))
                    .ToDictionary(pair => pair.Id, pair => pair.position);
                int lastChanged;
                if (positions.TryGetValue(article.Id, out var position))
                {
                    items.Move(position, index);
                    lastChanged = position;
                }
                else
                {
                    items.Insert(index, new ArticleRow(article, Model.FeedName(article.FeedId)));
                    lastChanged = items.Count - 1;
                }
                // Only positions shifted by the collection change need updating.
                for (int i = index; i <= lastChanged; i++) positions[items[i].Article.Id] = i;
            }
            if (items[index].Set(article, Model.FeedName(article.FeedId)) &&
                List.ContainerFromIndex(index) is ListViewItem container) SetRow(container, items[index]);
        }
        while (items.Count > wanted.Count) items.RemoveAt(items.Count - 1);
        List.SelectedItem = items.FirstOrDefault(row => row.Article.Id == Model.SelectedId);
        updating = false;
        if (offset is { } savedOffset) DispatcherQueue.TryEnqueue(() =>
        {
            if (!closed) scroll?.ChangeView(null, savedOffset, null, true);
        });
        count.Text = Model.UnreadCount > 0 ? Model.UnreadCount.ToString("N0") : "";
        banner.Text = Model.IsLoading ? "記事を読み込み中…" : Model.LastError is { } load ? Messages.Connection(load)
            : Model.WriteError is { } write ? Messages.Write(write) : "";
        bannerPanel.Visibility = banner.Text.Length == 0 || Model.IsLoadingMore ? Visibility.Collapsed : Visibility.Visible;
        bannerProgress.IsActive = Model.IsLoading;
        bannerProgress.Visibility = Model.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        banner.Style = (Style)Application.Current.Resources[Model.IsLoading ? "SecondaryText" : "ErrorText"];
        more.Content = Model.IsLoadingMore ? "記事を読み込み中…" : "さらに読む";
        more.IsEnabled = !Model.IsLoadingMore;
        more.Visibility = Model.HasMore ? Visibility.Visible : Visibility.Collapsed;
        empty.Visibility = items.Count == 0 && !Model.IsLoading && Model.LastError is null ? Visibility.Visible : Visibility.Collapsed;
        _ = ShowSelection();
    }
    private void OnContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ArticleRow row) SetRow(args.ItemContainer, row);
    }
    private static void SetRow(SelectorItem container, ArticleRow row)
    {
        container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(container, row.AutomationName);
    }
    internal async Task ShowSelection()
    {
#if NOREN_LOCAL
        if (ManualPages) return;
#endif
        var article = Model.SelectedArticle;
        ArticleTarget? target = article?.Url is { } url ? new ArticleTarget(article.Id, url) : null;
        ArticleTarget[] next = Cold ? [] : Model.NextArticles(ArticlePages.AheadCount).Select(a => new ArticleTarget(a.Id, a.Url!)).ToArray();
        var showing = Pages.Show(target, next);
        if (target is null) Stage.Hint(article is null ? "j で最初の記事を開く" : "この記事には元のページの URL がありません");
        await showing;
    }
    internal async void Execute(ReaderShortcut command)
    {
        if (closed) return;
        switch (command)
        {
            case ReaderShortcut.Next: await Model.SelectNext(); FocusSelection(); break;
            case ReaderShortcut.Previous: await Model.SelectPrevious(); FocusSelection(); break;
            case ReaderShortcut.ToggleRead: Model.ToggleRead(); break;
            case ReaderShortcut.Reload: await Model.Reload(); break;
        }
    }
    internal void FocusSelection()
    {
        if (List.SelectedItem is not ArticleRow row) return;
        List.ScrollIntoView(row);
        List.UpdateLayout();
        if (List.ContainerFromItem(row) is ListViewItem container) container.Focus(FocusState.Keyboard);
    }
    private void BrowserChanged()
    {
        var page = Stage.Top;
        var core = page?.Control.CoreWebView2;
        back.IsEnabled = core?.CanGoBack == true || page?.Opener is not null;
        forward.IsEnabled = core?.CanGoForward == true;
        reload.IsEnabled = page is not null;
        host.Text = Pages.ShownId == Model.SelectedId && Uri.TryCreate(core?.Source, UriKind.Absolute, out var uri) ? uri.Host : "";
        error.Text = page?.Error ?? (Pages.Current as ArticleBrowser)?.Error ?? "";
        loading.IsActive = Pages.Current?.IsLoading == true || page?.IsLoading == true;
        loading.Visibility = loading.IsActive ? Visibility.Visible : Visibility.Collapsed;
    }
    internal void Close()
    {
        if (closed) return;
        closed = true;
        Model.Changed -= ModelChanged;
        Pages.Displayed -= Model.MarkDisplayed;
        Pages.Changed -= BrowserChanged;
        Stage.Changed -= BrowserChanged;
        if (scroll is not null) scroll.ViewChanged -= EndReached;
        Pages.Close();
        Stage.CloseAll();
    }
}
