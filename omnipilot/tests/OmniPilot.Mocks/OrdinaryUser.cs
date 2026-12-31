using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace OmniPilot.Mocks;

/// <summary>
/// 用普通用户的权限启动程序：还是现在的用户，但去掉管理员组和特权，完整性级别为“中”，和没有“以管理员身份运行”时相同。不建立账号，不改系统设置。
/// </summary>
public static unsafe class OrdinaryUser
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, W, H, Cx, Cy, Fill, Flags;
        public short Show, Extra;
        public nint Extra2, In, Out, Error;
    }

    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public nint Process, Thread; public int Pid, Tid; }
    [StructLayout(LayoutKind.Sequential)] private struct Label { public nint Sid; public uint Attributes; }

    [DllImport("advapi32", SetLastError = true)] private static extern int SaferCreateLevel(uint scope, uint level, uint open, out nint handle, nint reserved);
    [DllImport("advapi32", SetLastError = true)] private static extern int SaferComputeTokenFromLevel(nint level, nint token, out nint result, uint flags, nint reserved);
    [DllImport("advapi32")] private static extern int SaferCloseLevel(nint level);
    [DllImport("advapi32", SetLastError = true)] private static extern int SetTokenInformation(nint token, int kind, void* data, int size);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int CreateProcessAsUserW(nint token, string? app, StringBuilder command, nint processSecurity, nint threadSecurity, int inherit, uint flags, string? environment, string? dir, ref StartupInfo si, out ProcessInfo pi);
    [DllImport("kernel32")] private static extern int CloseHandle(nint h);

    private const uint UserScope = 2, NormalUser = 0x20000, Open = 1, UnicodeEnvironment = 0x400;
    private const int IntegrityLevel = 25;
    private const uint Integrity = 0x20;

    public static Process Start(string exe, IEnumerable<string> args, IReadOnlyDictionary<string, string?>? env = null)
    {
        if (SaferCreateLevel(UserScope, NormalUser, Open, out var level, 0) == 0) throw new Win32Exception();
        nint token;
        try { if (SaferComputeTokenFromLevel(level, 0, out token, 0, 0) == 0) throw new Win32Exception(); }
        finally { SaferCloseLevel(level); }
        try
        {
            var medium = new SecurityIdentifier("S-1-16-8192");
            var sid = new byte[medium.BinaryLength];
            medium.GetBinaryForm(sid, 0);
            fixed (byte* p = sid)
            {
                var label = new Label { Sid = (nint)p, Attributes = Integrity };
                if (SetTokenInformation(token, IntegrityLevel, &label, sizeof(Label) + sid.Length) == 0) throw new Win32Exception();
            }
            var all = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in env ?? new Dictionary<string, string?>()) if (v is null) all.Remove(k); else all[k] = v;
            var block = string.Concat(all.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Key}={e.Value}\0")) + "\0";
            var command = new StringBuilder(string.Join(' ', args.Prepend(exe).Select(a => a.Contains(' ') || a.Length == 0 ? $"\"{a.TrimEnd('\\')}\"" : a)));
            var si = new StartupInfo { Size = sizeof(StartupInfo) };
            if (CreateProcessAsUserW(token, exe, command, 0, 0, 0, UnicodeEnvironment, block, null, ref si, out var pi) == 0) throw new Win32Exception();
            var process = Process.GetProcessById(pi.Pid);
            _ = process.Handle; // 先取得句柄，退出后还能读退出码
            CloseHandle(pi.Thread);
            CloseHandle(pi.Process);
            return process;
        }
        finally { CloseHandle(token); }
    }

    /// <summary>管理员建立的测试文件夹，去掉管理员组以后可能不能写：明确允许现在的用户。</summary>
    public static void Allow(string dir)
    {
        var d = new DirectoryInfo(dir);
        var s = d.GetAccessControl(AccessControlSections.Access);
        s.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        d.SetAccessControl(s);
    }
}
