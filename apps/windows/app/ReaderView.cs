using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Noren.Core;

namespace Noren;

internal sealed partial class ReaderView : Grid
{
    internal ReaderModel Model { get; }
    internal PageStage Stage { get; } = new();
    internal ArticlePages Pages { get; }
    internal ListView List { get; } = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ObservableCollection<ArticleRow> items = [];
    internal ListView Sidebar { get; } = new() { SelectionMode = ListViewSelectionMode.Single };
    internal bool SidebarHidden { get; private set; }
    internal double PageLeft => ColumnDefinitions.Take(4).Sum(column => column.Width.Value);
    internal Button ConnectionEntry { get; } = new();
    private readonly MainWindow owner;
    private readonly ObservableCollection<SidebarRow> sidebarRows = [];
    private readonly Grid sidebarPanel = new();
    private readonly StackPanel collapsedControls = new() { Orientation = Orientation.Horizontal, Height = 40 };
    private ItemScope? previousScope;
    private readonly TextBlock banner = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel bannerPanel = new() { Orientation = Orientation.Horizontal, Spacing = 7 };
    private readonly ProgressRing bannerProgress = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock empty = new() { Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button more = new() { Content = "さらに読む", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8) };
    private readonly ProgressRing moreProgress = new() { Width = 20, Height = 20, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button back = IconButton("\uE76B", "戻る");
    private readonly Button forward = IconButton("\uE76C", "進む");
    private readonly Button reload = IconButton("\uE72C", "再読み込み");
    private readonly TextBlock host = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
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
        this.owner = owner;
        Model = model;
        Pages = new ArticlePages(Stage);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        ColumnDefinitions.Add(new ColumnDefinition());
        BuildSidebar(owner);
        Children.Add(sidebarPanel);
        foreach (int column in new[] { 1, 3 })
        {
            var divider = new Border { Style = (Style)Application.Current.Resources["ReaderDivider"] };
            Grid.SetColumn(divider, column);
            Children.Add(divider);
        }
        var left = new Grid { Style = (Style)Application.Current.Resources["ArticleListSurface"] };
        empty.Style = (Style)Application.Current.Resources["SecondaryText"];
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());
        var show = IconButton("\uE700", "サイドバーを表示");
        show.Click += (_, _) => ToggleSidebar();
        collapsedControls.Children.Add(show);
        collapsedControls.Visibility = Visibility.Collapsed;
        left.Children.Add(collapsedControls);
        Grid.SetRow(bannerPanel, 1);
        bannerPanel.Height = 40;
        bannerPanel.HorizontalAlignment = HorizontalAlignment.Center;
        bannerPanel.VerticalAlignment = VerticalAlignment.Center;
        bannerPanel.Children.Add(bannerProgress);
        bannerPanel.Children.Add(banner);
        var bannerBorder = new Border { Child = bannerPanel, BorderThickness = new Thickness(0, 0, 0, 1), Style = (Style)Application.Current.Resources["ReaderBand"] };
        bannerPanel.Tag = bannerBorder;
        Grid.SetRow(bannerBorder, 1);
        left.Children.Add(bannerBorder);
        var listSlot = new Grid();
        Grid.SetRow(listSlot, 2);
        List.ItemsSource = items;
        List.ItemTemplate = (DataTemplate)Application.Current.Resources["ArticleTemplate"];
        List.ContainerContentChanging += OnContainer;
        List.SelectionChanged += async (_, _) =>
        {
            if (!updating && List.SelectedItem is ArticleRow row) await Model.SelectArticle(row.Article.Id);
        };
        var footer = new Grid();
        footer.Children.Add(more);
        footer.Children.Add(moreProgress);
        List.Footer = footer;
        more.Click += async (_, _) => await Model.LoadMore();
        listSlot.Children.Add(List);
        listSlot.Children.Add(empty);
        left.Children.Add(listSlot);
        Grid.SetColumn(left, 2);
        Children.Add(left);
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength((double)Application.Current.Resources["TitleStripHeight"]) });
        right.RowDefinitions.Add(new RowDefinition());
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(Stage, 1);
        right.Children.Add(Stage);
        var toolbar = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 2, 8, 2) };
        for (var i = 0; i < 6; i++) toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = i is 3 or 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        back.Click += (_, _) => Stage.Top?.Back();
        forward.Click += (_, _) => Stage.Top?.Forward();
        reload.Click += (_, _) => Stage.Top?.Reload();
        FrameworkElement[] controls = [back, forward, reload, host, loading, error];
        for (var i = 0; i < controls.Length; i++) { Grid.SetColumn(controls[i], i); toolbar.Children.Add(controls[i]); }
        var toolbarBorder = new Border { Child = toolbar, BorderThickness = new Thickness(0, 1, 0, 0), Style = (Style)Application.Current.Resources["ReaderBand"] };
        Grid.SetRow(toolbarBorder, 2);
        right.Children.Add(toolbarBorder);
        Grid.SetColumn(right, 4);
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
    private static Button IconButton(string glyph, string name)
    {
        var button = new Button { Width = 32, Height = 32, Padding = new Thickness(0),
            Style = (Style)Application.Current.Resources["ReaderIconButton"],
            Content = new FontIcon { Glyph = glyph, FontSize = 14, FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"] } };
        ToolTipService.SetToolTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }
    private void BuildSidebar(MainWindow owner)
    {
        sidebarPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        sidebarPanel.RowDefinitions.Add(new RowDefinition());
        sidebarPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        sidebarPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        var controls = new Grid { Padding = new Thickness(8, 0, 8, 0) };
        controls.ColumnDefinitions.Add(new ColumnDefinition());
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hide = IconButton("\uE700", "サイドバーを非表示");
        hide.Click += (_, _) => ToggleSidebar();
        Grid.SetColumn(hide, 1);
        controls.Children.Add(hide);
        sidebarPanel.Children.Add(controls);
        Sidebar.ItemsSource = sidebarRows;
        // Disabled headings must retain the secondary text contrast.
        Sidebar.Resources["ListViewItemDisabledThemeOpacity"] = 1.0;
        Sidebar.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue || args.Item is not SidebarRow row) return;
            args.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            args.ItemContainer.IsEnabled = !row.Heading;
            args.ItemContainer.IsTabStop = !row.Heading;
            args.ItemContainer.Margin = new Thickness(0, row.Section ? 12 : 0, 0, 0);
        };
        Sidebar.SelectionChanged += async (_, _) =>
        {
            if (!updating && Sidebar.SelectedItem is SidebarRow { Heading: false } row) await Model.Select(row.Scope);
        };
        Grid.SetRow(Sidebar, 1);
        sidebarPanel.Children.Add(Sidebar);
        var divider = new Border { Style = (Style)Application.Current.Resources["ReaderDivider"] };
        Grid.SetRow(divider, 2);
        sidebarPanel.Children.Add(divider);
        var entry = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        entry.Children.Add(new FontIcon { Glyph = "\uE713", FontSize = 16, Width = 16,
            FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"] });
        entry.Children.Add(new TextBlock { Text = "接続", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        ConnectionEntry.Style = (Style)Application.Current.Resources["ConnectionEntryButton"];
        ConnectionEntry.Content = entry;
        AutomationProperties.SetName(ConnectionEntry, "接続");
        ConnectionEntry.Click += (_, _) => owner.OpenConnection();
        Grid.SetRow(ConnectionEntry, 3);
        sidebarPanel.Children.Add(ConnectionEntry);
    }
    internal void ToggleSidebar()
    {
        bool moveFocus = false;
        if (!SidebarHidden)
        {
            var focused = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;
            while (focused is not null)
            {
                if (ReferenceEquals(focused, sidebarPanel)) { moveFocus = true; break; }
                focused = VisualTreeHelper.GetParent(focused);
            }
        }
        SidebarHidden = !SidebarHidden;
        sidebarPanel.Visibility = SidebarHidden ? Visibility.Collapsed : Visibility.Visible;
        ColumnDefinitions[0].Width = new GridLength(SidebarHidden ? 0 : 220);
        ColumnDefinitions[1].Width = new GridLength(SidebarHidden ? 0 : 1);
        collapsedControls.Visibility = SidebarHidden ? Visibility.Visible : Visibility.Collapsed;
        owner.UpdateTitleStrip();
        if (moveFocus)
        {
            List.Focus(FocusState.Keyboard);
            FocusSelection();
        }
    }
    private void RefreshSidebar()
    {
        bool wasUpdating = updating;
        updating = true;
        var wanted = new List<(ItemScope Scope, int? Group, string Label, int Count, Uri? Icon, bool Feed, bool Section, bool Heading)>
        {
            (ItemScope.All, null, "すべての記事", 0, null, false, false, false),
            (ItemScope.Unread, null, "未読の記事", Model.UnreadCount, null, false, false, false),
            (ItemScope.Bookmarked, null, "ブックマークした記事", 0, null, false, false, false),
            (ItemScope.Recommended, null, "おすすめ", 0, null, false, false, false)
        };
        foreach (var tag in Model.SidebarTags)
        {
            wanted.Add((ItemScope.ForTag(tag.Id), tag.Id, tag.Name, 0, null, false, true, false));
            foreach (var feed in Model.SectionFeeds(tag.Id))
                wanted.Add((ItemScope.ForFeed(feed.Id), tag.Id, feed.DisplayName, feed.UnreadCount, feed.Icon, true, false, false));
        }
        var untagged = Model.SectionFeeds(null);
        if (untagged.Length > 0)
        {
            wanted.Add((default, null, "未分類", 0, null, false, true, true));
            foreach (var feed in untagged)
                wanted.Add((ItemScope.ForFeed(feed.Id), null, feed.DisplayName, feed.UnreadCount, feed.Icon, true, false, false));
        }
        for (int index = 0; index < wanted.Count; index++)
        {
            var value = wanted[index];
            bool Matches(SidebarRow row) => row.Scope == value.Scope && row.Group == value.Group && row.Heading == value.Heading;
            if (index >= sidebarRows.Count || !Matches(sidebarRows[index]))
            {
                var existing = sidebarRows.FirstOrDefault(Matches);
                if (existing is not null) sidebarRows.Move(sidebarRows.IndexOf(existing), index);
                else sidebarRows.Insert(index, new SidebarRow(value.Scope, value.Group, value.Heading));
            }
            sidebarRows[index].Update(value.Label, value.Count, value.Icon, value.Feed, value.Section);
        }
        while (sidebarRows.Count > wanted.Count) sidebarRows.RemoveAt(sidebarRows.Count - 1);
        if (Sidebar.SelectedItem is not SidebarRow selected || selected.Scope != Model.Scope || !sidebarRows.Contains(selected))
            Sidebar.SelectedItem = sidebarRows.FirstOrDefault(row => !row.Heading && row.Scope == Model.Scope);
        updating = wasUpdating;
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
        bool scopeChanged = previousScope != Model.Scope;
        previousScope = Model.Scope;
        RefreshSidebar();
        double? offset = preserveOffset && !scopeChanged ? scroll?.VerticalOffset : null;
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
        if (scopeChanged) scroll?.ChangeView(null, 0, null, true);
        banner.Text = Model.IsLoading ? "記事を読み込み中…" : Model.LastError is { } load ? Messages.Connection(load)
            : Model.WriteError is { } write ? Messages.Write(write) : "";
        bannerPanel.Visibility = banner.Text.Length == 0 || Model.IsLoadingMore ? Visibility.Collapsed : Visibility.Visible;
        ((Border)bannerPanel.Tag).Visibility = bannerPanel.Visibility;
        bannerProgress.IsActive = Model.IsLoading;
        bannerProgress.Visibility = Model.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        banner.Style = (Style)Application.Current.Resources[Model.IsLoading ? "SecondaryText" : "ErrorText"];
        moreProgress.IsActive = Model.IsLoadingMore;
        more.IsEnabled = !Model.IsLoadingMore;
        more.Visibility = Model.HasMore && !Model.IsLoadingMore ? Visibility.Visible : Visibility.Collapsed;
        moreProgress.Visibility = Model.IsLoadingMore ? Visibility.Visible : Visibility.Collapsed;
        empty.Visibility = items.Count == 0 && !Model.IsLoading && Model.LastError is null ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = Model.Scope.Kind switch
        {
            ItemScopeKind.Unread => "未読の記事はありません",
            ItemScopeKind.Bookmarked => "ブックマークした記事はありません",
            ItemScopeKind.Recommended => "おすすめはまだありません",
            _ => "記事はありません"
        };
        BrowserChanged();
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
    internal void FocusSidebar()
    {
        if (Model.SelectedId is null && !SidebarHidden) Sidebar.Focus(FocusState.Pointer);
    }
    private void BrowserChanged()
    {
        var page = Stage.Top;
        var core = page?.Control.CoreWebView2;
        bool current = Pages.ShownId is not null && Pages.ShownId == Model.SelectedId;
        back.IsEnabled = current && (core?.CanGoBack == true || page?.Opener is not null);
        forward.IsEnabled = current && core?.CanGoForward == true;
        reload.IsEnabled = current && page is not null;
        host.Text = Pages.ShownId == Model.SelectedId && Uri.TryCreate(core?.Source, UriKind.Absolute, out var uri) ? uri.Host : "";
        error.Text = current ? page?.Error ?? (Pages.Current as ArticleBrowser)?.Error ?? "" : "";
        loading.IsActive = current && (Pages.Current?.IsLoading == true || page?.IsLoading == true);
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
