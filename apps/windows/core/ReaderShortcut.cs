namespace Noren.Core;

public enum ReaderShortcut { Next, Previous, Reload, ToggleRead }

public static class ReaderShortcuts
{
    public static ReaderShortcut? Resolve(int virtualKey, bool hasModifiers, bool readerIsKey,
        bool hasDialog, bool nativeInput, bool markedText, bool webInput)
    {
        if (hasModifiers || !readerIsKey || hasDialog || nativeInput || markedText || webInput) return null;
        return virtualKey switch
        {
            0x4A => ReaderShortcut.Next, 0x4B => ReaderShortcut.Previous,
            0x52 => ReaderShortcut.Reload, 0x4D => ReaderShortcut.ToggleRead, _ => null
        };
    }
}

public static class Messages
{
    public static string Connection(KonpeitoException error) => error.Reason switch
    {
        KonpeitoError.Authentication => "アクセストークンが正しくありません",
        KonpeitoError.RateLimited => "アクセスが多すぎます。しばらく待ってください",
        KonpeitoError.Connection => "konpeito につながりません",
        _ => "konpeito の応答を読み取れません"
    };
    public static string Write(KonpeitoException error) => error.Reason switch
    {
        KonpeitoError.Authentication or KonpeitoError.RateLimited or KonpeitoError.Connection => Connection(error),
        KonpeitoError.HttpStatus => $"既読を保存できませんでした ({error.StatusCode})",
        _ => "既読を保存できませんでした"
    };
}
