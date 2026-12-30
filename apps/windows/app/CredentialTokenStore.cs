using System.Runtime.InteropServices;
using Noren.Core;

namespace Noren;

internal sealed unsafe class CredentialTokenStore(string prefix = "Noren:", uint persist = 2) : ITokenStore
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public nint TargetName, Comment;
        public long LastWritten;
        public uint BlobSize;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes, Alias, UserName;
    }
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    private static extern bool Write(ref Credential value, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Read(string target, uint type, uint flags, out nint value);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteNative(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] private static extern void CredFree(nint value);
    private string Target(KonpeitoServer server) => prefix + server.Origin.GetLeftPart(UriPartial.Authority);
    private static Exception Failure() => new InvalidOperationException("資格情報を保存または取得できませんでした");
    public void Save(KonpeitoServer server, string token)
    {
        var target = Marshal.StringToCoTaskMemUni(Target(server));
        var blob = Marshal.StringToCoTaskMemUni(token);
        try
        {
            var credential = new Credential { Type = 1, TargetName = target, Blob = blob,
                BlobSize = checked((uint)token.Length * 2), Persist = persist };
            if (!Write(ref credential, 0)) throw Failure();
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
            Marshal.FreeCoTaskMem(target);
        }
    }
    public string? Load(KonpeitoServer server)
    {
        if (!Read(Target(server), 1, 0, out var pointer))
        {
            if (Marshal.GetLastWin32Error() == 1168) return null;
            throw Failure();
        }
        try
        {
            var value = (Credential*)pointer;
            if (value->BlobSize % 2 != 0) throw Failure();
            return Marshal.PtrToStringUni(value->Blob, checked((int)value->BlobSize / 2));
        }
        finally
        {
            var value = (Credential*)pointer;
            if (value->Blob != 0) new Span<byte>((void*)value->Blob, checked((int)value->BlobSize)).Clear();
            CredFree(pointer);
        }
    }
    public bool Has(KonpeitoServer server)
    {
        if (!Read(Target(server), 1, 0, out var pointer))
        {
            if (Marshal.GetLastWin32Error() == 1168) return false;
            throw Failure();
        }
        var value = (Credential*)pointer;
        if (value->Blob != 0) new Span<byte>((void*)value->Blob, checked((int)value->BlobSize)).Clear();
        CredFree(pointer);
        return true;
    }
    public void Delete(KonpeitoServer server)
    {
        if (!DeleteNative(Target(server), 1, 0) && Marshal.GetLastWin32Error() != 1168) throw Failure();
    }
}
