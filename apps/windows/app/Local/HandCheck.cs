using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Noren.Core;
using Windows.Graphics;

namespace Noren.Local;

internal sealed class HandCheck
{
    private static HandCheck? active;
    private readonly TextBlock band = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly int[] next = new int[3], previous = new int[3];
    private ReaderView? reader;
    private bool started, updated, converted, composing, movedInInput, pendingInputCommand, moved;
    private string? warning;
    private readonly List<string> compositionEvents = [];
    private HandCheck() => Refresh();
    private bool PageDone => next[0] >= 1;
    private bool ListDone => next[1] >= 1 && previous[1] >= 1;
    private bool SidebarDone => next[2] >= 1;
    private bool Complete => converted && PageDone && ListDone && SidebarDone && moved && !movedInInput;
    private bool SidebarFocused()
    {
        if (reader is null) return false;
        var focused = FocusManager.GetFocusedElement(reader.XamlRoot) as DependencyObject;
        while (focused is not null)
        {
            if (ReferenceEquals(focused, reader.Sidebar)) return true;
            focused = VisualTreeHelper.GetParent(focused);
        }
        return false;
    }
    private void Refresh()
    {
        band.Text = $"1 変換{(converted ? " 済み" : "")}　2 ページで j{(PageDone ? " 済み" : "")}　3 一覧で j k{(ListDone ? " 済み" : "")}　4 左の列で j{(SidebarDone ? " 済み" : "")}　5 右上の帯で窓を動かす{(moved ? " 済み" : "")}";
        if (movedInInput) band.Text += "　1 で記事が動きました";
        else if (Complete) band.Text += "　全部済みました。窓を閉じてください";
        if (warning is not null) band.Text += "　" + warning;
    }
    internal static void Key(bool page, bool processKey, int key, bool command, bool editing)
    {
        if (active is not { } check) return;
        int source = check.SidebarFocused() ? 2 : page ? 0 : 1;
        Checks.Log(writer =>
        {
            writer.WriteString("event", "hand_key");
            writer.WriteString("source", source == 2 ? "sidebar" : source == 0 ? "page" : "list");
            writer.WriteBoolean("process_key", processKey);
            writer.WriteString("key", ((char)key).ToString().ToLowerInvariant());
            writer.WriteBoolean("command", command);
            writer.WriteBoolean("editing", editing);
        });
        if (key is not (0x4a or 0x4b)) return;
        check.pendingInputCommand = command && (editing || check.composing);
        if (!command || editing || check.composing) return;
        if (!processKey) check.warning = "日本語入力が切れています";
        else
        {
            check.warning = null;
            if (key == 0x4a) check.next[source]++;
            else check.previous[source]++;
        }
        check.Refresh();
    }
    private void InputMoved()
    {
        if (movedInInput) return;
        movedInInput = true;
        Checks.Log(writer => { writer.WriteString("event", "hand_input_moved"); });
        Refresh();
    }
    private void Composition(string phase, bool time)
    {
        compositionEvents.Add(phase == "compositionend" ? $"{phase}(time={time})" : phase);
        Checks.Log(writer =>
        {
            writer.WriteString("event", phase);
            if (phase == "compositionend") writer.WriteBoolean("time", time);
        });
        switch (phase)
        {
            case "compositionstart": started = composing = true; updated = false; break;
            case "compositionupdate": if (started) updated = true; break;
            case "compositionend":
                composing = false;
                converted |= started && updated && time;
                started = updated = false;
                break;
        }
        Refresh();
    }
    internal static async Task<bool> Run(MainWindow window, bool rehearsal = false)
    {
        var check = new HandCheck();
        active = check;
        var closed = new TaskCompletionSource();
        // Leave one second for displaying the final rehearsal band.
        var deadline = Task.Delay(rehearsal ? TimeSpan.FromSeconds(28) : TimeSpan.FromMinutes(10));
        using var stop = new CancellationTokenSource();
        void OnClosed(object sender, WindowEventArgs args) => closed.TrySetResult();
        var position = window.AppWindow.Position;
        var size = window.AppWindow.Size;
        void OnChanged(AppWindow sender, AppWindowChangedEventArgs args)
        {
            var current = sender.Position;
            var currentSize = sender.Size;
            if (args.DidSizeChange || currentSize.Width != size.Width || currentSize.Height != size.Height ||
                sender.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })
            {
                position = current;
                size = currentSize;
                return;
            }
            if (check.moved || !args.DidPositionChange) return;
            double dx = current.X - position.X, dy = current.Y - position.Y;
            if (dx * dx + dy * dy < 400) return;
            check.moved = true;
            Checks.Log(writer => { writer.WriteString("event", "hand_moved"); });
            check.Refresh();
        }
        window.Closed += OnClosed;
        using var server = new LocalServer { PageKind = "hand" };
        server.HandComposition = (phase, time) => window.DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(active, check)) check.Composition(phase, time);
        });
        try
        {
            double scale = Native.GetDpiForWindow(window.Hwnd) / 96.0;
            var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)(1280 * scale), area.Width), height = Math.Min((int)(844 * scale), area.Height);
            window.AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
                area.Y + (area.Height - height) / 2, width, height));
            if (rehearsal)
            {
                Native.SetWindowPos(window.Hwnd, new nint(1), 0, 0, 0, 0, 0x13);
                await Task.Delay(100);
                window.AssumeForeground();
            }
            else window.Activate();
            window.Connection.UrlText = server.Origin.AbsoluteUri;
            var connecting = window.Connection.Connect("local-check-token");
            if (await Task.WhenAny(connecting, closed.Task, deadline) != connecting)
            {
                if (rehearsal) throw new TimeoutException("hand-rehearsal: connection did not finish before close/deadline");
                return check.Complete;
            }
            await connecting;
            if (window.Reader is not { } reader) return check.Complete;
            check.reader = reader;
            int? selected = reader.Model.SelectedId;
            var scope = reader.Model.Scope;
            reader.Model.Changed += (_, _) =>
            {
                if (!ReferenceEquals(active, check)) return;
                if (scope != reader.Model.Scope || reader.Model.IsLoading) check.pendingInputCommand = false;
                scope = reader.Model.Scope;
                if (selected != reader.Model.SelectedId)
                {
                    if (check.pendingInputCommand && selected is not null && reader.Model.SelectedId is not null) check.InputMoved();
                    check.pendingInputCommand = false;
                    selected = reader.Model.SelectedId;
                }
            };
            window.AddCheckBand(new Border { Padding = new Thickness(10, 4, 10, 4), Child = check.band });
            position = window.AppWindow.Position;
            size = window.AppWindow.Size;
            window.AppWindow.Changed += OnChanged;
            var preparing = reader.Model.SelectArticle(1);
            if (rehearsal)
            {
                var running = Rehearse();
                if (await Task.WhenAny(running, closed.Task, deadline) != running)
                    throw new TimeoutException("hand-rehearsal: closed or exceeded 28 seconds before final band; composition=" + string.Join(", ", check.compositionEvents));
                await running;
                return check.Complete;
            }
            await preparing;
            await Task.WhenAny(closed.Task, deadline);
            return check.Complete;

            async Task Rehearse()
            {
                await preparing.WaitAsync(stop.Token);
                await check.Rehearse(reader, window, stop.Token);
            }
        }
        finally
        {
            stop.Cancel();
            if (!closed.Task.IsCompleted) window.AppWindow.Changed -= OnChanged;
            if (rehearsal)
            {
                Checks.Log(writer => { writer.WriteString("event", "hand_band"); writer.WriteString("text", check.band.Text); });
                await Task.Delay(1000);
            }
            active = null;
            window.Closed -= OnClosed;
        }
    }

    private async Task Rehearse(ReaderView reader, MainWindow window, CancellationToken stop)
    {
        async Task Wait(Func<bool> condition) => await Checks.Until(condition).WaitAsync(stop);
        void Post(ushort key, string name) => Checks.Assert(Checks.Post(window, 0xe5, Native.MapVirtualKeyW(key, 0)), name);
        await Wait(() => reader.Pages.ShownId == 1 && reader.Pages.Shown is ArticleBrowser { IsLoading: false });
        var page = (ArticleBrowser)reader.Pages.Shown!;
        await Checks.FocusPage(page, reader, window).WaitAsync(stop);
        await page.Core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}").AsTask().WaitAsync(stop);
        await page.Core.ExecuteScriptAsync("document.querySelector('#target').focus()").AsTask().WaitAsync(stop);
        await Wait(() => page.Editing);
        Post(0x4a, "hand-input-ime-j-posted");
        await Task.Delay(200, stop);
        Checks.Assert(reader.Model.SelectedId == 1 && !movedInInput && !PageDone, "hand-input-ime-j-keeps-selection");
        await page.Core.CallDevToolsProtocolMethodAsync("Input.imeSetComposition", "{\"text\":\"じかん\",\"selectionStart\":3,\"selectionEnd\":3}").AsTask().WaitAsync(stop);
        await page.Core.CallDevToolsProtocolMethodAsync("Input.imeSetComposition", "{\"text\":\"時間\",\"selectionStart\":2,\"selectionEnd\":2}").AsTask().WaitAsync(stop);
        await page.Core.CallDevToolsProtocolMethodAsync("Input.insertText", "{\"text\":\"時間\"}").AsTask().WaitAsync(stop);
        try { await Wait(() => converted); }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException("Expected compositionstart, compositionupdate, compositionend(data=時間); received: " + string.Join(", ", compositionEvents), error);
        }
        Checks.Assert(converted, "hand-converted");
        await page.Core.ExecuteScriptAsync("document.activeElement.blur()").AsTask().WaitAsync(stop);
        await Wait(() => !page.Editing);
        Checks.Assert(window.PageHasNativeFocus, "hand-page-focus-after-blur");
        Post(0x4a, "hand-page-ime-j-posted");
        await Wait(() => PageDone && reader.Model.SelectedId == 2 && reader.Pages.ShownId == 2);
        Checks.Assert(next[0] == 1 && reader.Model.SelectedId == 2, "hand-page-ime-j-one-article");
        reader.FocusSelection();
        Post(0x4a, "hand-list-ime-j-posted");
        await Wait(() => next[1] == 1 && reader.Model.SelectedId == 3 && reader.Pages.ShownId == 3);
        reader.FocusSelection();
        Post(0x4b, "hand-list-ime-k-posted");
        await Wait(() => ListDone && reader.Model.SelectedId == 2 && reader.Pages.ShownId == 2);
        reader.Sidebar.SelectedItem = reader.Sidebar.Items.Cast<SidebarRow>().First(row => row.Scope == ItemScope.All && !row.Heading);
        await Wait(() => reader.Model.Scope == ItemScope.All && !reader.Model.IsLoading && reader.Model.Items.Count > 0);
        Checks.Assert(reader.Model.SelectedId is null && !movedInInput, "hand-sidebar-scope-clears-selection");
        reader.Sidebar.UpdateLayout();
        await Wait(() => reader.Sidebar.Focus(FocusState.Programmatic) && SidebarFocused());
        Checks.Assert(SidebarFocused(), "hand-sidebar-focus");
        int first = reader.Model.Items[0].Id;
        Post(0x4a, "hand-sidebar-ime-j-posted");
        await Wait(() => SidebarDone && reader.Model.SelectedId == first && reader.Pages.ShownId == first);
        Checks.Assert(next[2] == 1 && !movedInInput, "hand-sidebar-ime-j-first-article");
        var position = window.AppWindow.Position;
        var size = window.AppWindow.Size;
        Checks.Assert(!moved, "hand-not-moved-before-rehearsal");
        try
        {
            window.AppWindow.Move(new PointInt32(position.X + 40, position.Y));
            await Wait(() => moved);
            Checks.Assert(window.AppWindow.Size.Width == size.Width && window.AppWindow.Size.Height == size.Height, "hand-move-keeps-size");
        }
        finally { window.AppWindow.Move(position); }
        await Wait(() => window.AppWindow.Position.X == position.X && window.AppWindow.Position.Y == position.Y);
        Checks.Assert(Complete, "hand-complete");
    }
}
