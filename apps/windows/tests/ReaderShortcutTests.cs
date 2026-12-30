using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Noren.Core.Tests;

[TestClass]
public sealed class ReaderShortcutTests
{
    [TestMethod]
    public void KeysAndGuards()
    {
        static ReaderShortcut? Key(int key, bool[]? flags = null)
        {
            flags ??= [false, true, false, false, false, false];
            return ReaderShortcuts.Resolve(key, flags[0], flags[1], flags[2], flags[3], flags[4], flags[5]);
        }
        Assert.AreEqual(ReaderShortcut.Next, Key(0x4A));
        Assert.AreEqual(ReaderShortcut.Previous, Key(0x4B));
        Assert.AreEqual(ReaderShortcut.Reload, Key(0x52));
        Assert.AreEqual(ReaderShortcut.ToggleRead, Key(0x4D));
        foreach (var key in new[] { 0x46, 0xBA, 0, 0x6A, 0x6B, 0x72 }) Assert.IsNull(Key(key));
        for (var index = 0; index < 6; index++)
        {
            bool[] flags = [false, true, false, false, false, false]; flags[index] = !flags[index];
            foreach (var key in new[] { 0x4A, 0x4B, 0x52, 0x4D }) Assert.IsNull(Key(key, flags));
        }
    }

    [TestMethod]
    public void ErrorMessagesMatchMac()
    {
        foreach (var (reason, expected) in new[]
        {
            (KonpeitoError.Authentication, "アクセストークンが正しくありません"),
            (KonpeitoError.RateLimited, "アクセスが多すぎます。しばらく待ってください"),
            (KonpeitoError.Connection, "konpeito につながりません")
        })
        {
            var error = new KonpeitoException(reason);
            Assert.AreEqual(expected, Messages.Connection(error)); Assert.AreEqual(expected, Messages.Write(error));
        }
        Assert.AreEqual("konpeito の応答を読み取れません", Messages.Connection(new(KonpeitoError.HttpStatus, 500)));
        Assert.AreEqual("konpeito の応答を読み取れません", Messages.Connection(new(KonpeitoError.UnreadableResponse)));
        Assert.AreEqual("既読を保存できませんでした (403)", Messages.Write(new(KonpeitoError.HttpStatus, 403)));
        Assert.AreEqual("既読を保存できませんでした", Messages.Write(new(KonpeitoError.UnreadableResponse)));
    }
}
