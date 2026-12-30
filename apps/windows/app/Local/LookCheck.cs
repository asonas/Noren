using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Noren.Core;

namespace Noren.Local
{
    internal static partial class Checks
    {
        private static async Task Scene(MainWindow window, string name, int delay = 2500)
        {
            // Let layout and painting finish before inviting the external capture.
            window.Content.UpdateLayout();
            for (int i = 0; i < 2; i++)
            {
                var frame = new TaskCompletionSource<bool>();
                EventHandler<object> rendered = (_, _) => frame.TrySetResult(true);
                CompositionTarget.Rendering += rendered;
                try { await frame.Task.WaitAsync(TimeSpan.FromMilliseconds(delay == 800 ? 50 : 500)); }
                catch (TimeoutException) { }
                finally { CompositionTarget.Rendering -= rendered; }
            }
            Native.SetWindowPos(window.Hwnd, new nint(1), 0, 0, 0, 0, 0x13);
            Log(writer => { writer.WriteString("event", "scene"); writer.WriteString("name", name); });
            await Task.Delay(delay);
        }

        private static async Task Look(MainWindow window)
        {
            await Until(() => window.Content.XamlRoot is not null);
            window.LookTheme(ElementTheme.Light);
            Assert(window.Connection.UrlText == "", "look-empty-url");
            await Scene(window, "connect");

            // Reserve an unused port, then close it so connection refusal is immediate.
            using (var unavailable = new LocalServer()) window.Connection.UrlText = unavailable.Origin.AbsoluteUri;
            await window.Connection.Connect("local-check-token");
            await Until(() => !window.Connection.IsConnecting && window.Connection.Message is not null);
            Assert(window.Reader is null, "look-connect-error");
            await Scene(window, "connect-error");

            using var server = new LocalServer();
            window.Connection.UrlText = server.Origin.AbsoluteUri;
            await window.Connection.Connect("local-check-token");
            await Until(() => window.Reader is { Model.IsLoading: false });
            var reader = window.Reader!;
            Assert(reader.Model.SelectedId is null && reader.Model.Items.Count > 0, "look-empty");
            await Scene(window, "empty");

            for (int id = 1; id <= 2; id++)
            {
                await reader.Model.SelectArticle(id);
                reader.Model.ToggleRead();
                await Until(() => server.Reads.Contains(id));
            }
            await reader.Model.SelectArticle(3);
            await Until(() => reader.Pages.ShownId == 3 && reader.Pages.Shown?.IsLoading == false && !reader.Stage.Covered);
            Assert(reader.Model.Items.Take(2).All(article => article.IsRead), "look-read-one-two");
            await Scene(window, "article");

            reader.ManualPages = true;
            var slow = reader.Pages.Show(new ArticleTarget(3, server.Url("/slow/3")), []);
            await Until(() => reader.Stage.Covered && reader.Pages.Current?.IsLoading == true);
            await Scene(window, "cover", 800);
            await slow;
            await Until(() => reader.Pages.Shown?.IsLoading == false && !reader.Stage.Covered);

            server.RejectReads = true;
            reader.Model.ToggleRead();
            await Until(() => reader.Model.WriteError is not null);
            Assert(reader.Model.WriteError!.StatusCode == 500, "look-write-error");
            await Scene(window, "write-error");

            window.OpenConnection();
            Assert(window.Connection.HasSavedToken && !window.ReaderVisible, "look-saved");
            await Scene(window, "connect-saved");
            window.CloseLookConnection();
            window.LookTheme(ElementTheme.Dark);
            await Scene(window, "dark");
            window.OpenConnection();
            await Scene(window, "dark-connect");
        }
    }
}

namespace Noren
{
    public sealed partial class MainWindow
    {
        internal void LookTheme(ElementTheme theme) => Root.RequestedTheme = theme;
        internal void CloseLookConnection() { connectionOpen = false; Update(); }
    }
}
