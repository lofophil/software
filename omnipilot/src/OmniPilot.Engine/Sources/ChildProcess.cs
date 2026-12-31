using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace OmniPilot.Engine.Sources;

/// <summary>
/// 本软件启动的子进程都放进同一个 Job Object：主程序正常退出、出错或被强制结束时，系统会结束它们，
/// 不影响别人启动的同名进程。插件模块也使用它。
/// </summary>
public static unsafe class ChildProcess
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Basic
    {
        public long PerProcess, PerJob;
        public uint Flags;
        public nuint Min, Max;
        public uint Active;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Extended
    {
        public Basic Basic;
        public fixed ulong Io[6];
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("kernel32", SetLastError = true)] private static extern nint CreateJobObjectW(nint attributes, nint name);
    [DllImport("kernel32", SetLastError = true)] private static extern int SetInformationJobObject(nint job, int kind, Extended* info, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern int AssignProcessToJobObject(nint job, nint process);

    private static readonly Lazy<nint> Job = new(() =>
    {
        var job = CreateJobObjectW(0, 0);
        var info = new Extended();
        info.Basic.Flags = 0x2000; // KILL_ON_JOB_CLOSE
        if (job == 0 || SetInformationJobObject(job, 9, &info, sizeof(Extended)) == 0) throw new Win32Exception();
        return job; // 句柄一直保留到本进程结束
    });

    /// <summary>用标准输入输出通信的后台进程，编码为不带 BOM 的 UTF-8。env 中值为 null 的变量会被去掉。</summary>
    public static Process Start(string exe, IEnumerable<string> args, string workDir, IReadOnlyDictionary<string, string?>? env = null)
    {
        var utf8 = new UTF8Encoding(false);
        var si = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        foreach (var a in args) si.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string?>())
            if (v is null) si.Environment.Remove(k); else si.Environment[k] = v;
        var p = Process.Start(si) ?? throw new InvalidOperationException("进程没有启动");
        if (AssignProcessToJobObject(Job.Value, p.Handle) == 0 && !p.HasExited)
        {
            var e = new Win32Exception();
            Kill(p); // 不能保证退出时被清理，就不启动
            throw e;
        }
        return p;
    }

    /// <summary>只结束自己启动的这个进程和它的子进程。</summary>
    public static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(true); }
        catch (InvalidOperationException) { } // 已经退出
        catch (Win32Exception) { }
    }
}
