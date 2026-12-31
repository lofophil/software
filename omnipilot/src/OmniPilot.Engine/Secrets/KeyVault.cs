using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace OmniPilot.Engine.Secrets;

/// <summary>API 密钥。provider 为 openai、claude、qwen 或 deepseek。</summary>
public interface IKeyVault
{
    bool Has(string provider);
    /// <summary>只在发送请求时读取，不要保存、显示或写入日志。</summary>
    string? Read(string provider);
    /// <summary>格式不对时抛出 ArgumentException；异常信息不包含密钥。</summary>
    void Save(string provider, string key);
    void Delete(string provider);
    event Action? Changed;
}

/// <summary>保存在 Windows 凭据管理器中，由系统按当前 Windows 用户加密。</summary>
public sealed unsafe class KeyVault(string prefix = "OmniPilot/") : IKeyVault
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
        public nint Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32", SetLastError = true)] private static extern int CredWriteW(Credential* c, uint flags);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int CredReadW(string target, uint type, uint flags, out Credential* c);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32")] private static extern void CredFree(void* p);
    private const int NotFound = 1168;

    public event Action? Changed;

    private string Target(string provider) => prefix + provider switch
    {
        "openai" => "OpenAI", "claude" => "Claude", "qwen" => "Qwen", "deepseek" => "DeepSeek", _ => throw new ArgumentException("没有这个来源"),
    };

    public bool Has(string provider) => Read(provider) is not null;

    public string? Read(string provider)
    {
        if (CredReadW(Target(provider), 1, 0, out var c) == 0)
            return Marshal.GetLastWin32Error() is var e && e == NotFound ? null : throw new Win32Exception(e);
        try { return c->BlobSize == 0 ? null : Encoding.Unicode.GetString((byte*)c->Blob, (int)c->BlobSize); }
        finally { CredFree(c); }
    }

    public static bool Valid(string key) => key.Length is >= 8 and <= 1000 && key.All(ch => ch is > ' ' and <= '~');

    public void Save(string provider, string key)
    {
        key = key.Trim();
        if (!Valid(key)) throw new ArgumentException("密钥格式不对");
        var blob = Encoding.Unicode.GetBytes(key);
        fixed (char* target = Target(provider), user = "OmniPilot")
        fixed (byte* p = blob)
        {
            var c = new Credential { Type = 1, TargetName = (nint)target, UserName = (nint)user, Blob = (nint)p, BlobSize = (uint)blob.Length, Persist = 2 };
            int ok = CredWriteW(&c, 0), error = Marshal.GetLastWin32Error();
            Array.Clear(blob);
            if (ok == 0) throw new Win32Exception(error);
        }
        Changed?.Invoke();
    }

    public void Delete(string provider)
    {
        if (CredDeleteW(Target(provider), 1, 0) == 0 && Marshal.GetLastWin32Error() is var e && e != NotFound) throw new Win32Exception(e);
        Changed?.Invoke();
    }
}
