using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Noren.Core;

namespace Noren.Local;

internal static partial class Checks
{
    private static async Task Sidebar(ReaderView reader, MainWindow window, LocalServer server)
    {
        SidebarRow[] Rows() => reader.Sidebar.Items.Cast<SidebarRow>().ToArray();
        SidebarRow Row(ItemScope scope, int? group = null) => Rows().First(row => row.Scope == scope && row.Group == group);
        async Task Choose(ItemScope scope, int? group = null)
        {
            int before = server.Requests.Count;
            var row = Row(scope, group);
            reader.Sidebar.SelectedItem = row;
            await Until(() => reader.Model.Scope == scope && !reader.Model.IsLoading && server.Requests.Count > before);
            Assert(ReferenceEquals(reader.Sidebar.SelectedItem, row), "sidebar-selected-row");
        }
        void Requested(string stream, string? filter = null)
        {
            string request = server.Requests.Last();
            Assert(request.Contains("stream=" + stream, StringComparison.Ordinal) &&
                (filter is null || request.Contains(filter, StringComparison.Ordinal)), "sidebar-request-" + stream + (filter ?? ""));
        }
        await Until(() => !reader.Model.IsLoading && Rows().Length > 4);
        bool SidebarFocused()
        {
            var focused = FocusManager.GetFocusedElement(reader.XamlRoot) as DependencyObject;
            while (focused is not null)
            {
                if (ReferenceEquals(focused, reader.Sidebar)) return true;
                focused = VisualTreeHelper.GetParent(focused);
            }
            return false;
        }
        await Until(SidebarFocused);
        Assert(SidebarFocused(), "sidebar-connected-focus");
        Assert(Rows().Select(row => row.Label).SequenceEqual(new[]
        {
            "すべての記事", "未読の記事", "ブックマークした記事", "おすすめ", "風景", "雨粒の手帖",
            "暮らし", "雨粒の手帖", "窓辺の台所", "未分類", "夜の散歩"
        }), "sidebar-order-and-row-count");
        Assert(Row(ItemScope.Unread).Count == 65 && Row(ItemScope.ForFeed(1), 2).Count == 33 &&
            Row(ItemScope.ForFeed(2), 1).Count == 31 && Row(ItemScope.ForFeed(3)).Count == 1, "sidebar-unread-counts");
        Assert(!Rows().Any(row => row.Scope == ItemScope.ForFeed(4)), "sidebar-zero-unread-hidden");
        await Until(() => Rows().Where(row => row.Scope == ItemScope.ForFeed(1) || row.Scope == ItemScope.ForFeed(2)).All(row => row.HasIcon));
        Assert(Row(ItemScope.ForFeed(1), 2).HasIcon, "sidebar-svg-icon");
        Assert(Row(ItemScope.ForFeed(2), 1).HasIcon, "sidebar-png-icon");
        Assert(server.IconRequests.Count(path => path == "/icons/1.svg") == 1 &&
            server.IconRequests.Count(path => path == "/icons/2.png") == 1, "sidebar-shared-icons-fetched-once");
        await Until(() => server.IconRequests.Contains("/icons/missing"));
        Assert(!Row(ItemScope.ForFeed(3)).HasIcon && Row(ItemScope.ForFeed(3)).Children.OfType<Border>()
            .Any(border => border.Child is TextBlock { Text: "夜" }), "sidebar-404-initial");

        await Choose(ItemScope.All);
        Requested("all");
        Assert(reader.Model.Items.Count == 50, "sidebar-all-list");
        await Choose(ItemScope.Bookmarked);
        Requested("bookmarked");
        Assert(reader.Model.Items.Count == 0, "sidebar-bookmarked-list");
        await Choose(ItemScope.Recommended);
        Assert(server.Requests.Last().StartsWith("/api/v1/recommendations?", StringComparison.Ordinal) && reader.Model.Items.Count > 0, "sidebar-recommendations-list-and-request");
        await Choose(ItemScope.Unread);
        Requested("unread");
        await Choose(ItemScope.ForTag(2), 2);
        Requested("unread", "tag_id=2");
        Assert(reader.Model.Items.Count == 33 && reader.Model.Items.All(article => article.FeedId == 1), "sidebar-tag-list");
        await Choose(ItemScope.ForFeed(1), 2);
        Requested("unread", "feed_id=1");
        Assert(reader.Model.Items.Count == 33, "sidebar-feed-list");
        var duplicate = Row(ItemScope.ForFeed(1), 1);
        reader.Sidebar.SelectedItem = duplicate;
        await Task.Delay(100);
        Assert(reader.Sidebar.SelectedItems.Count == 1 && ReferenceEquals(reader.Sidebar.SelectedItem, duplicate), "sidebar-duplicate-only-clicked-row-selected");
        await reader.Model.SelectArticle(1);
        var root = (FrameworkElement)window.Content;
        var entry = reader.ConnectionEntry;
        bool EntryVisible()
        {
            for (DependencyObject? element = entry; element is not null; element = VisualTreeHelper.GetParent(element))
                if (element is FrameworkElement part && (part.Visibility != Visibility.Visible || part.ActualWidth == 0)) return false;
            return true;
        }
        await Until(() => EntryVisible() && entry.ActualHeight > 0);
        root.UpdateLayout();
        var entryRect = StripBounds(entry, root);
        var panelRect = StripBounds((FrameworkElement)VisualTreeHelper.GetParent(reader.Sidebar), root);
        Assert(entryRect.Height >= 32 && entryRect.X >= panelRect.X && entryRect.Right <= panelRect.Right &&
            Math.Abs(entryRect.Bottom - panelRect.Bottom) <= 4, "sidebar-entry-bottom");
        var sidebarScroll = StripElements(reader.Sidebar).OfType<ScrollViewer>().First();
        sidebarScroll.ChangeView(null, sidebarScroll.ScrollableHeight, null, true);
        await Until(() => Math.Abs(sidebarScroll.VerticalOffset - sidebarScroll.ScrollableHeight) <= 1);
        reader.Sidebar.ScrollIntoView(reader.Sidebar.Items.Last());
        await Until(() => reader.Sidebar.ContainerFromIndex(reader.Sidebar.Items.Count - 1) is FrameworkElement);
        root.UpdateLayout();
        var scrolledEntry = StripBounds(entry, root);
        Assert(Math.Abs(scrolledEntry.X - entryRect.X) <= 1 && Math.Abs(scrolledEntry.Y - entryRect.Y) <= 1,
            "sidebar-entry-fixed-after-scroll");
        var lastRow = (FrameworkElement)reader.Sidebar.ContainerFromIndex(reader.Sidebar.Items.Count - 1);
        Assert(StripBounds(lastRow, root).Bottom <= scrolledEntry.Top, "sidebar-entry-last-feed-above");
        reader.ToggleSidebar();
        root.UpdateLayout();
        Assert(!EntryVisible(), "sidebar-entry-hidden");
        reader.ToggleSidebar();
        await Until(EntryVisible);
        Assert(EntryVisible(), "sidebar-entry-reopened");
        await Until(() => reader.Sidebar.Focus(FocusState.Programmatic) && Native.GetFocus() != 0);
        Assert(Post(window, 0x09), "sidebar-entry-post-tab");
        await Until(() => ReferenceEquals(FocusManager.GetFocusedElement(reader.XamlRoot), entry));
        Assert(ReferenceEquals(FocusManager.GetFocusedElement(reader.XamlRoot), entry), "sidebar-entry-tab-focus");
        Assert(Post(window, 0x4a), "sidebar-entry-post-j");
        await Until(() => reader.Model.SelectedId == 2);
        Assert(reader.Model.SelectedId == 2, "sidebar-entry-j-next");
        Assert(window.ReaderVisible, "sidebar-entry-j-keeps-reader");
        Assert(entry.Focus(FocusState.Programmatic), "sidebar-entry-focus-k");
        Assert(Post(window, 0x4b), "sidebar-entry-post-k");
        await Until(() => reader.Model.SelectedId == 1);
        Assert(reader.Model.SelectedId == 1, "sidebar-entry-k-previous");
        Assert(window.ReaderVisible, "sidebar-entry-k-keeps-reader");
        var entryScope = reader.Model.Scope;
        var entrySelection = reader.Sidebar.SelectedItem;
        Assert(entry.Focus(FocusState.Programmatic), "sidebar-entry-focus-enter");
        Assert(Post(window, 0x0d), "sidebar-entry-post-enter");
        await Until(() => !window.ReaderVisible);
        bool ConnectionFocused()
        {
            var focused = FocusManager.GetFocusedElement(root.XamlRoot) as DependencyObject;
            while (focused is not null)
            {
                if (ReferenceEquals(focused, window.LookConnection)) return true;
                focused = VisualTreeHelper.GetParent(focused);
            }
            return false;
        }
        await Until(ConnectionFocused);
        Assert(!window.ReaderVisible, "sidebar-entry-enter-opens-connection");
        Assert(ConnectionFocused(), "sidebar-entry-connection-focus");
        window.CloseLookConnection();
        await Until(() => window.ReaderVisible);
        Assert(reader.Model.SelectedId == 1 && reader.Model.Scope == entryScope &&
            ReferenceEquals(reader.Sidebar.SelectedItem, entrySelection), "sidebar-entry-close-keeps-article-and-scope");
        window.OpenConnection();
        server.RejectBootstrap = true;
        try
        {
            await window.Connection.Connect("");
            Assert(!window.ReaderVisible && ReferenceEquals(window.Reader, reader) &&
                window.Connection.Message == "konpeito につながりません", "sidebar-failed-reconnect-keeps-reader");
            window.CloseLookConnection();
            Assert(window.ReaderVisible && ReferenceEquals(window.Reader, reader) && reader.Model.SelectedId == 1 &&
                ReferenceEquals(reader.Sidebar.SelectedItem, duplicate), "sidebar-close-restores-reader-and-selection");
        }
        finally { server.RejectBootstrap = false; }
        var ids = reader.Model.Items.Select(article => article.Id).ToArray();
        reader.ToggleSidebar();
        Assert(reader.SidebarHidden, "sidebar-hidden");
        reader.ToggleSidebar();
        Assert(!reader.SidebarHidden && reader.Model.SelectedId == 1 &&
            reader.Model.Items.Select(article => article.Id).SequenceEqual(ids) && ReferenceEquals(reader.Sidebar.SelectedItem, duplicate), "sidebar-reopen-keeps-list-and-selection");
        await Until(() => reader.Sidebar.Focus(FocusState.Programmatic) && Native.GetFocus() != 0);
        Assert(Post(window, 0x4a), "sidebar-post-j");
        await Until(() => reader.Model.SelectedId == 2);
        Assert(reader.Model.SelectedId == 2, "sidebar-j-next-article");
        reader.Model.ToggleRead();
        await Until(() => server.Reads.Contains(2));
        Assert(Row(ItemScope.Unread).Count == 64 && Rows().Where(row => row.Scope == ItemScope.ForFeed(1)).All(row => row.Count == 32), "sidebar-read-decrements-total-and-feed");

        await Choose(ItemScope.ForFeed(3));
        await reader.Model.SelectArticle(65);
        reader.Model.ToggleRead();
        await Until(() => server.Reads.Contains(65));
        Assert(Row(ItemScope.ForFeed(3)).Count == 0 && reader.Model.UnreadCount == 63, "sidebar-open-zero-unread-feed-remains");
        await Choose(ItemScope.All);
        Assert(!Rows().Any(row => row.Scope == ItemScope.ForFeed(3)), "sidebar-left-zero-unread-feed-hidden");
        server.UnreadOnlyFeeds = false;
        await reader.Model.Reload();
        Assert(Rows().Any(row => row.Scope == ItemScope.ForFeed(3)) && Rows().Any(row => row.Scope == ItemScope.ForFeed(4)), "sidebar-unread-only-disabled");
        server.UnreadOnlyFeeds = true;
        await reader.Model.Reload();
        Assert(!Rows().Any(row => row.Scope == ItemScope.ForFeed(3) || row.Scope == ItemScope.ForFeed(4)), "sidebar-unread-only-enabled");

        await reader.Model.SelectArticle(3);
        int total = Row(ItemScope.Unread).Count, feed = Row(ItemScope.ForFeed(1), 2).Count;
        server.RejectReads = true;
        reader.Model.ToggleRead();
        Assert(Row(ItemScope.Unread).Count == total - 1 && Row(ItemScope.ForFeed(1), 2).Count == feed - 1, "sidebar-optimistic-counts");
        await Until(() => reader.Model.WriteError is not null);
        Assert(Row(ItemScope.Unread).Count == total && Row(ItemScope.ForFeed(1), 2).Count == feed, "sidebar-failed-write-restores-counts");
        int missing = server.IconRequests.Count(path => path == "/icons/missing");
        server.UnreadOnlyFeeds = false;
        await window.Connection.Connect("");
        await Until(() => window.Reader is { } current && !ReferenceEquals(current, reader) &&
            server.IconRequests.Count(path => path == "/icons/missing") > missing);
        Assert(true, "sidebar-reconnect-retries-failed-icon");
    }
}
