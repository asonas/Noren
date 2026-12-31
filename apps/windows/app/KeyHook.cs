using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Noren.Core;

namespace Noren;

internal sealed class KeyHook : IDisposable
{
    private static KeyHook? current;
    private readonly MainWindow owner;
    private readonly HashSet<int> held = [];
    private readonly nint hook;
    internal static bool ScriptMode => Environment.GetEnvironmentVariable("NOREN_KEYS") == "script";
    internal bool AssumeForeground { get; set; }
    public unsafe KeyHook(MainWindow owner)
    {
        this.owner = owner;
        current = this;
        hook = Native.SetWindowsHookExW(3, &Callback, 0, Native.GetCurrentThreadId());
        if (hook == 0) throw new InvalidOperationException("キー入力を準備できませんでした");
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe nint Callback(int code, nuint removed, nint pointer)
    {
        var self = current;
        if (self is not null && code >= 0 && removed == 1 && pointer != 0)
        {
            try { self.Receive((Native.Message*)pointer); }
            catch { }
        }
        return Native.CallNextHookEx(self?.hook ?? 0, code, removed, pointer);
    }
    private unsafe void Receive(Native.Message* message)
    {
        if (message->Hwnd != owner.Hwnd && !Native.IsChild(owner.Hwnd, message->Hwnd)) return;
        int scan = (int)(((long)message->LParam >> 16) & 0xff);
        if (message->Id == 0x101 && held.Remove(scan)) { message->Id = 0; return; }
        if (message->Id != 0x100) return;
        int key = (int)message->WParam;
#if NOREN_LOCAL
        bool processKey = key == 0xe5;
#endif
        // IME replaces the virtual key while preserving the physical scan code.
        if (key == 0xe5) key = (int)Native.MapVirtualKeyW((uint)scan, 1);
        if (ScriptMode && owner.PageHasNativeFocus) return;
        var command = ReaderShortcuts.Resolve(key, Native.Modifiers(),
            owner.ReaderIsKey,
            owner.HasDialog, owner.NativeInputFocused, false, owner.Reader?.Stage.Top?.Editing == true);
#if NOREN_LOCAL
        if (key is 0x4a or 0x4b or 0x4d or 0x52)
            Local.HandCheck.Key(owner.PageHasNativeFocus, processKey, key, command is not null,
                owner.Reader?.Stage.Top?.Editing == true);
#endif
        if (command is null) return;
        if (owner.PageHasNativeFocus && owner.Reader?.Stage.Top is { Unheard: true } page)
        {
            int navigation = page.Navigation;
            owner.DispatcherQueue.TryEnqueue(() => ExecuteUnheard(page, navigation, command.Value));
            return;
        }
        held.Add(scan);
        message->Id = 0;
        owner.DispatcherQueue.TryEnqueue(() => owner.Reader?.Execute(command.Value));
    }
    private async void ExecuteUnheard(ArticleBrowser page, int navigation, ReaderShortcut command)
    {
        if (page.Navigation != navigation || page.Closed) return;
        int? selected = owner.Reader?.Model.SelectedId;
        if (await page.ProbeNonEditable() && !page.Closed && page.Navigation == navigation &&
            ReferenceEquals(owner.Reader?.Stage.Top, page) && owner.Reader?.Model.SelectedId == selected &&
            owner.ReaderIsKey && !owner.HasDialog)
            owner.Reader?.Execute(command);
    }
    public void Dispose()
    {
        Native.UnhookWindowsHookEx(hook);
        if (ReferenceEquals(current, this)) current = null;
    }
}

internal static unsafe class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct Message
    {
        public nint Hwnd; public uint Id; public nuint WParam; public nint LParam;
        public uint Time; public Point Pt; public uint Private;
    }
    [DllImport("user32.dll")] internal static extern nint GetFocus();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, char* text, int count);
    internal static string Class(nint hwnd)
    {
        char* text = stackalloc char[256];
        int length = GetClassNameW(hwnd, text, 256);
        return new string(text, 0, Math.Max(0, length));
    }
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] internal static extern short GetKeyState(int key);
    [DllImport("user32.dll")] internal static extern uint MapVirtualKeyW(uint key, uint map);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] internal static extern nint SetWindowsHookExW(int id, delegate* unmanaged[Stdcall]<int, nuint, nint, nint> callback, nint module, uint thread);
    [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] internal static extern nint CallNextHookEx(nint hook, int code, nuint wp, nint lp);
    [DllImport("user32.dll")] internal static extern bool PostMessageW(nint hwnd, uint message, nuint wp, nint lp);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    internal static bool Modifiers() => new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c }.Any(key => GetKeyState(key) < 0);
}
