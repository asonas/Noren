using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Noren.Core;

namespace Noren.Local
{
    internal static partial class Checks
    {
        private static async Task DisplayOn(string name)
        {
            var frame = new TaskCompletionSource<bool>();
            EventHandler<object> rendered = (_, _) => frame.TrySetResult(true);
            CompositionTarget.Rendering += rendered;
            try
            {
                try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (TimeoutException) { }
                Assert(frame.Task.IsCompletedSuccessfully, name);
            }
            finally { CompositionTarget.Rendering -= rendered; }
        }
        private static async Task Scene(MainWindow window, string name, int delay = 1000)
        {
            // Let layout and painting finish before inviting the external capture.
            window.Content.UpdateLayout();
            for (int i = 0; i < 2; i++)
            {
                var frame = new TaskCompletionSource<bool>();
                EventHandler<object> rendered = (_, _) => frame.TrySetResult(true);
                CompositionTarget.Rendering += rendered;
                try { await frame.Task.WaitAsync(TimeSpan.FromMilliseconds(50)); }
                catch (TimeoutException) { }
                finally { CompositionTarget.Rendering -= rendered; }
            }
            Native.SetWindowPos(window.Hwnd, new nint(1), 0, 0, 0, 0, 0x13);
            Log(writer => { writer.WriteString("event", "scene"); writer.WriteString("name", name); });
            await Task.Delay(Math.Min(delay, 1200));
        }
        private static async Task Look(MainWindow window)
        {
            await DisplayOn("look-display-on");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Until(() => window.Content.XamlRoot is not null);
            using var server = new LocalServer { Design = true };
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                string prefix = theme == ElementTheme.Light ? "light-" : "dark-";
                Task Show(string name) => Scene(window, prefix + name);
                window.LookTheme(theme);
                window.Connection.Forget();
                window.Connection.UrlText = server.Origin.AbsoluteUri;
                await window.Connection.Connect("local-check-token");
                await Until(() => window.Reader is { Model.IsLoading: false });
                var reader = window.Reader!;
                await reader.Model.Select(ItemScope.Unread);
                reader.FocusSidebar(); // As after a click there. Otherwise the first button takes the focus.
                await Until(() => FocusManager.GetFocusedElement(reader.XamlRoot) is FrameworkElement focused &&
                    (ReferenceEquals(focused, reader.Sidebar) || StripElements(reader.Sidebar).Contains(focused)));
                await reader.Model.SelectArticle(1);
                await Until(() => reader.Pages.ShownId == 1 && reader.Pages.Shown?.IsLoading == false && !reader.Stage.Covered);
                await Show("reader");
                reader.Sidebar.ScrollIntoView(reader.Sidebar.Items.Last());
                await Show("sidebar-end");
                reader.Sidebar.ScrollIntoView(reader.Sidebar.Items.First());
                reader.ToggleSidebar();
                await Show("sidebar-hidden");
                reader.ToggleSidebar();
                await reader.Model.Select(ItemScope.Bookmarked);
                await reader.Model.Select(ItemScope.Unread);
                reader.FocusSidebar(); // As after a click there. Otherwise the first button takes the focus.
                await Show("unselected");
                reader.ManualPages = true;
                var opening = reader.Pages.Show(new ArticleTarget(1, server.Url("/slow/1")), []);
                await Until(() => reader.Pages.Current?.IsLoading == true);
                await Show("opening");
                await opening;
                reader.ManualPages = false;
                server.NoUrl = true;
                await reader.Model.Reload();
                await reader.Model.SelectArticle(2);
                await Show("no-url");
                server.NoUrl = false;
                server.ItemsDelay = 1200;
                var loading = reader.Model.Reload();
                await Show("loading");
                await loading;
                server.ItemsDelay = 0;
                server.RejectItems = true;
                await reader.Model.Reload();
                Assert(reader.Model.LastError is { } error && Messages.Connection(error) == "konpeito につながりません", "look-list-connection-error");
                await Show("list-error");
                server.RejectItems = false;
                await reader.Model.Select(ItemScope.Bookmarked);
                await Show("list-empty");
                window.Connection.Forget();
                await Show("connection-empty");
                window.Connection.UrlText = server.Origin.AbsoluteUri;
                await window.Connection.Connect("local-check-token");
                window.OpenConnection();
                await Show("connection-saved");
                server.BootstrapDelay = 1200;
                var previousReader = window.Reader;
                var connecting = window.Connection.Connect("");
                await Show("connecting");
                await connecting;
                await Until(() => window.Reader is { Model.IsLoading: false } current && !ReferenceEquals(current, previousReader));
                server.BootstrapDelay = 0;
                window.OpenConnection();
                server.RejectBootstrap = true;
                await window.Connection.Connect("");
                Assert(window.Connection.HasSavedToken && window.Connection.Message == "konpeito につながりません", "look-saved-connection-error");
                await Show("connection-error");
                server.RejectBootstrap = false;
                await window.Connection.Connect("");
                window.OpenConnection();
                var dialog = window.LookConnection.ForgetDialog();
                MainWindow.DialogCount++;
                try
                {
                    var shown = dialog.ShowAsync();
                    await Show("connection-confirm");
                    dialog.Hide();
                    await shown;
                }
                finally { MainWindow.DialogCount--; }
            }
            Assert(clock.Elapsed < TimeSpan.FromSeconds(50), "look-duration");
        }
    }
}

namespace Noren
{
    public sealed partial class MainWindow
    {
        internal void LookTheme(ElementTheme theme) => Root.RequestedTheme = theme;
        internal ConnectionView LookConnection => connectionView ?? throw new InvalidOperationException("Connection view is missing");
        internal void CloseLookConnection() { connectionOpen = false; Update(); }
    }
}
