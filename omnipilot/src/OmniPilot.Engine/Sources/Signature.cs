using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using OmniPilot.Core.Store;

namespace OmniPilot.Engine.Sources;

/// <summary>用 Windows 的 WinVerifyTrust 检查程序文件的数字签名。</summary>
public static unsafe class Signature
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo { public uint Size; public char* Path; public nint File; public Guid* Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Data
    {
        public uint Size;
        public nint Policy, Sip;
        public uint Ui, Revocation, Union;
        public FileInfo* File;
        public uint Action;
        public nint State, Url;
        public uint Flags, Context;
        public nint Settings;
    }

    [DllImport("wintrust")] private static extern int WinVerifyTrust(nint window, Guid* action, Data* data);
    [DllImport("wintrust")] private static extern nint WTHelperProvDataFromStateData(nint state);
    [DllImport("wintrust")] private static extern nint WTHelperGetProvSignerFromChain(nint data, uint signer, int counter, uint counterSigner);
    [DllImport("wintrust")] private static extern nint WTHelperGetProvCertFromChain(nint signer, uint cert);

    private const uint NoUi = 2, IsFile = 1, Verify = 1, Close = 2, NoRevocation = 0x10, CacheOnly = 0x1000;

    /// <summary>签名有效、文件没有改动时，返回签名证书中的单位名称；没有签名、签名无效或证书不受信任时返回 null。</summary>
    public static string? Publisher(string file) =>
        // 先不联网；新电脑上可能还没有需要的根证书，这时再允许 Windows 去取
        Check(file, NoRevocation | CacheOnly) ?? Check(file, NoRevocation);

    /// <summary>这个单位名称是不是 OpenAI。证书由受信任的机构核实过单位名称。</summary>
    public static bool IsOpenAi(string? publisher) => publisher is not null && publisher.StartsWith("OpenAI", StringComparison.Ordinal) && (publisher.Length == 6 || !char.IsLetterOrDigit(publisher[6]));

    private static string? Check(string file, uint flags)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        fixed (char* path = file)
        {
            var info = new FileInfo { Size = (uint)sizeof(FileInfo), Path = path };
            var data = new Data { Size = (uint)sizeof(Data), Ui = NoUi, Union = IsFile, File = &info, Action = Verify, Flags = flags };
            try
            {
                int e = WinVerifyTrust(-1, &action, &data);
                if (e != 0) CoreLog.Info($"数字签名检查没有通过：{System.IO.Path.GetFileName(file)}，0x{e:X8}");
                return e == 0 ? Organization(data.State) : null;
            }
            finally { data.Action = Close; WinVerifyTrust(-1, &action, &data); }
        }
    }

    private static string? Organization(nint state)
    {
        var provider = WTHelperProvDataFromStateData(state);
        var signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
        var entry = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
        if (entry == 0) return null;
        using var cert = new X509Certificate2(Marshal.ReadIntPtr(entry, nint.Size)); // CRYPT_PROVIDER_CERT.pCert
        return cert.SubjectName.EnumerateRelativeDistinguishedNames().Where(n => !n.HasMultipleElements && n.GetSingleElementType().Value == "2.5.4.10").Select(n => n.GetSingleElementValue()).FirstOrDefault();
    }
}
