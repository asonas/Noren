using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace Noren.Local;

internal static partial class Checks
{
    private delegate nint StripSubclass(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct StripWindowPos
    {
        internal nint Hwnd, InsertAfter;
        internal int X, Y, Width, Height;
        internal uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StripPoint
    {
        internal int X, Y;
        internal StripPoint(PointInt32 point) { X = point.X; Y = point.Y; }
    }
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, StripSubclass callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, StripSubclass callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint parent, StripPoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref StripPoint point);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out StripRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [StructLayout(LayoutKind.Sequential)]
    private struct StripRect { internal int Left, Top, Right, Bottom; }

    private static IEnumerable<FrameworkElement> StripElements(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement element) yield return element;
            foreach (var descendant in StripElements(child)) yield return descendant;
        }
    }
    private static Rect StripBounds(FrameworkElement element, UIElement root) =>
        element.TransformToVisual(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    private static nint StripLocation(PointInt32 point) => unchecked((nint)((uint)(ushort)point.X | (uint)(ushort)point.Y << 16));

    private static (nint Hwnd, int Value) StripHit(nint window, PointInt32 point, string name)
    {
        // Search only this window's tree: a foreground window may cover the test window.
        (nint Hwnd, int Value) Walk(nint parent)
        {
            var local = new StripPoint(point);
            if (!ScreenToClient(parent, ref local)) throw new InvalidOperationException("ScreenToClient failed");
            nint child = ChildWindowFromPointEx(parent, local, 3);
            if (child == parent) child = 0;
            for (; child != 0; child = GetWindow(child, 2))
            {
                if (!IsWindowVisible(child) || !IsWindowEnabled(child) || !GetWindowRect(child, out var rect) ||
                    point.X < rect.Left || point.X >= rect.Right || point.Y < rect.Top || point.Y >= rect.Bottom) continue;
                var hit = Walk(child);
                if (hit.Value != -1) return hit;
            }
            if (SendMessageTimeoutW(parent, 0x84, 0, StripLocation(point), 2, 100, out var result) == 0)
                throw new TimeoutException("WM_NCHITTEST failed");
            return (parent, unchecked((int)result));
        }
        var hit = Walk(window);
        var className = new StringBuilder(256);
        GetClassNameW(hit.Hwnd, className, className.Capacity);
        Log(writer =>
        {
            writer.WriteString("event", "hit");
            writer.WriteString("name", name);
            writer.WriteNumber("hwnd", hit.Hwnd.ToInt64());
            writer.WriteString("class", className.ToString());
            writer.WriteNumber("value", hit.Value);
            writer.WriteNumber("x", point.X);
            writer.WriteNumber("y", point.Y);
        });
        return hit;
    }

    private static async Task TitleBar(ReaderView reader, MainWindow window)
    {
        await DisplayOn("titlebar-display-on");
        var clock = Stopwatch.StartNew();
        var root = (FrameworkElement)window.Content;
        var strip = ((Grid)root).Children.OfType<Grid>().Single(element => element.Name == "TitleStrip");
        var presenter = (OverlappedPresenter)window.AppWindow.Presenter;
        StripSubclass callback = (hwnd, message, wParam, lParam, _, _) =>
        {
            if (message == 0x46)
            {
                var position = Marshal.PtrToStructure<StripWindowPos>(lParam);
                position.InsertAfter = 1;
                position.Flags = (position.Flags & ~4u) | 0x10u;
                Marshal.StructureToPtr(position, lParam, false);
            }
            return DefSubclassProc(hwnd, message, wParam, lParam);
        };
        Task Wait(Func<bool> condition, int timeout = 2000) => Until(condition,
            Math.Max(1, Math.Min(timeout, 24000 - (int)clock.ElapsedMilliseconds)));
        PointInt32 Screen(double x, double y) => root.XamlRoot.CoordinateConverter.ConvertLocalToScreen(new Point(x, y));
        (nint Hwnd, int Value) Hit(double x, double y, string name) => StripHit(window.Hwnd, Screen(x, y), name);
        void CheckHit(double x, double y, int expected, string name) => Assert(Hit(x, y, name).Value == expected, "titlebar-" + name);
        bool Near(double a, double b) => Math.Abs(a - b) <= 0.5;
        bool Placed(double left)
        {
            root.UpdateLayout();
            var rect = StripBounds(strip, root);
            return Near(rect.X, left) && Near(rect.Y, 0) && Near(rect.Height, 32) && Near(rect.Right, root.ActualWidth);
        }
        Button Toggle() => StripElements(reader).OfType<Button>().First(button =>
            button.Visibility == Visibility.Visible && button.ActualWidth > 0 &&
            AutomationProperties.GetName(button) == "サイドバーを非表示");
        void Center(FrameworkElement element, string name)
        {
            var rect = StripBounds(element, root);
            CheckHit(rect.X + rect.Width / 2, rect.Y + rect.Height / 2, 1, name);
        }
        async Task Colors(string suffix)
        {
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                string name = theme == ElementTheme.Light ? "light" : "dark";
                window.LookTheme(theme);
                await Wait(() => window.AppWindow.TitleBar.PreferredTheme ==
                    (theme == ElementTheme.Light ? TitleBarTheme.Light : TitleBarTheme.Dark));
                Assert(window.AppWindow.TitleBar.PreferredTheme ==
                    (theme == ElementTheme.Light ? TitleBarTheme.Light : TitleBarTheme.Dark), "titlebar-" + name + "-" + suffix + "-theme");
                Assert(SendMessageTimeoutW(window.Hwnd, 0x86, 1, 0, 2, 100, out _) != 0, "titlebar-" + name + "-" + suffix + "-activate-paint");
                await Scene(window, name + "-" + suffix);
            }
        }
        async Task DoubleClick(OverlappedPresenterState state, string name)
        {
            var point = Screen((reader.PageLeft + root.ActualWidth) / 2, 16);
            var hit = StripHit(window.Hwnd, point, name);
            Assert(hit.Value == 2, "titlebar-" + name + "-caption");
            Assert(Native.PostMessageW(hit.Hwnd, 0xa3, 2, StripLocation(point)), "titlebar-" + name + "-post");
            await Wait(() => presenter.State == state);
            Assert(presenter.State == state, "titlebar-" + name + "-state");
        }
        Assert(SetWindowSubclass(window.Hwnd, callback, 1, 0), "titlebar-subclass");
        try
        {
            Native.SetWindowPos(window.Hwnd, new nint(1), 0, 0, 0, 0, 0x13);
            await Wait(() => !reader.Model.IsLoading && reader.List.ContainerFromIndex(0) is FrameworkElement);
            await Wait(() => Placed(reader.PageLeft));
            Assert(Near(reader.PageLeft, 542), "titlebar-open-page-left");
            Assert(Placed(reader.PageLeft), "titlebar-restored-rectangle");
            var sidebarPanel = (FrameworkElement)VisualTreeHelper.GetParent(reader.Sidebar);
            var listPanel = reader.Children.OfType<Grid>().Single(element => Grid.GetColumn(element) == 2);
            Assert(Near(StripBounds(sidebarPanel, root).Y, 0), "titlebar-sidebar-top");
            Assert(Near(StripBounds(listPanel, root).Y, 0), "titlebar-list-top");
            Assert(Near(StripBounds(reader.Stage, root).Y, 32), "titlebar-page-top");
            CheckHit((reader.PageLeft + root.ActualWidth) / 2, 16, 2, "restored-caption");
            Center(Toggle(), "toggle-client");
            Center((FrameworkElement)reader.List.ContainerFromIndex(0), "first-row-client");
            CheckHit(reader.PageLeft + 20, 52, 1, "page-client");
            CheckHit(root.ActualWidth - 23, 16, 20, "restored-close");
            CheckHit(root.ActualWidth - 69, 16, 9, "restored-maximize");
            CheckHit(root.ActualWidth - 115, 16, 8, "restored-minimize");
            reader.ToggleSidebar();
            await Wait(() => Placed(reader.PageLeft));
            Assert(Near(reader.PageLeft, 321), "titlebar-hidden-page-left");
            Assert(Placed(reader.PageLeft), "titlebar-hidden-rectangle");
            CheckHit((reader.PageLeft + root.ActualWidth) / 2, 16, 2, "hidden-caption");
            CheckHit(160, 20, 1, "hidden-list-client");
            reader.ToggleSidebar();
            await Wait(() => Placed(542));
            Assert(Placed(542), "titlebar-reopened-rectangle");
            window.OpenConnection();
            await Wait(() => Placed(0));
            Assert(Placed(0), "titlebar-connection-rectangle");
            CheckHit(100, 10, 2, "connection-caption");
            window.CloseLookConnection();
            await Wait(() => Placed(reader.PageLeft));
            await Colors("active");

            var size = window.AppWindow.Size;
            await DoubleClick(OverlappedPresenterState.Maximized, "maximize");
            var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            bool FillsWorkArea()
            {
                root.UpdateLayout();
                var top = Screen(0, 0);
                var bottom = Screen(root.ActualWidth, root.ActualHeight);
                return Math.Abs(top.X - area.X) <= 1 && Math.Abs(top.Y - area.Y) <= 1 &&
                    Math.Abs(bottom.X - area.X - area.Width) <= 1 && Math.Abs(bottom.Y - area.Y - area.Height) <= 1;
            }
            await Wait(FillsWorkArea);
            Assert(FillsWorkArea(), "titlebar-maximized-workarea");
            void Inside(FrameworkElement element, string name)
            {
                var rect = StripBounds(element, root);
                var top = Screen(rect.X, rect.Y);
                var bottom = Screen(rect.Right, rect.Bottom);
                Assert(rect.Width > 0 && rect.Height > 0 && top.X >= area.X && top.Y >= area.Y &&
                    bottom.X <= area.X + area.Width && bottom.Y <= area.Y + area.Height, "titlebar-maximized-" + name);
            }
            Inside(Toggle(), "toggle-visible");
            Inside(reader.ConnectionEntry, "entry-visible");
            Assert(StripHit(window.Hwnd, new PointInt32(area.X + area.Width - 3, area.Y + 3), "maximized-close").Value == 20, "titlebar-maximized-close");
            CheckHit(root.ActualWidth - 69, 16, 9, "maximized-maximize");
            CheckHit(root.ActualWidth - 115, 16, 8, "maximized-minimize");
            CheckHit((reader.PageLeft + root.ActualWidth) / 2, 16, 2, "maximized-caption");
            await Colors("maximized");
            await DoubleClick(OverlappedPresenterState.Restored, "restore");
            await Wait(() => window.AppWindow.Size.Width == size.Width && window.AppWindow.Size.Height == size.Height && Placed(reader.PageLeft));
            Assert(window.AppWindow.Size.Width == size.Width && window.AppWindow.Size.Height == size.Height, "titlebar-restored-size");
            Assert(Native.GetForegroundWindow() != window.Hwnd, "titlebar-never-foreground");
            Assert(clock.Elapsed < TimeSpan.FromSeconds(25), "titlebar-duration");
        }
        finally
        {
            RemoveWindowSubclass(window.Hwnd, callback, 1);
            GC.KeepAlive(callback);
        }
    }
}
