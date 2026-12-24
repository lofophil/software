using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// A private Windows job contains the worker, the test application and all
// WebView2 children, including those created before a controller is returned.
internal static class ProbeSupervisor
{
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ProcessLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Other, ReadBytes, WrittenBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Accounting
    {
        public long User, Kernel, LastUser, LastKernel;
        public uint Faults, Total, Active, Terminated;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr security, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting stats, int size, IntPtr length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool TerminateJobObject(SafeFileHandle job, uint code);

    /// <summary>
    /// Makes one stage of a probe hang and checks that the probe ends by itself, names the stage and leaves no process.
    /// Usage: stall &lt;stage&gt;[!] [blank 1 | app &lt;exe|zip&gt; 1]. "!" blocks the dispatcher instead of withholding the result.
    /// </summary>
    public static int Stall(string stage, string[] probe)
    {
        bool blocked = stage.EndsWith('!');
        var info = new ProcessStartInfo(Path.ChangeExtension(typeof(ProbeSupervisor).Assembly.Location, ".exe"))
            { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (string arg in probe.Length > 0 ? probe : new[] { "blank", "1" }) info.ArgumentList.Add(arg);
        info.Environment["SUBTITLE_PROBE_STALL"] = stage;
        var elapsed = Stopwatch.StartNew();
        using var process = Process.Start(info)!;
        var reading = process.StandardOutput.ReadToEndAsync();
        bool ended = process.WaitForExit(70000);
        if (!ended) process.Kill(true);
        string text = reading.GetAwaiter().GetResult();
        string expected = $"FAIL stage={stage.TrimEnd('!')} " + (blocked ? "dispatcher timeout" : "error=TimeoutException");
        bool ok = ended && process.ExitCode == (blocked ? 124 : 1) && text.Contains(expected) && text.Contains(" remaining=0");
        Console.WriteLine(text.TrimEnd());
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} stall {stage}: ended={ended} exit={(ended ? process.ExitCode : -1)} seconds={elapsed.Elapsed.TotalSeconds:0.0}");
        return ok ? 0 : 1;
    }

    public static int Run(string[] args)
    {
        bool blank = args[0] == "blank";
        if (args.Length < (blank ? 2 : 3) || !int.TryParse(args[blank ? 1 : 2], out int n) || n < (blank ? 1 : 0)) return 2;
        long budget = blank ? 30L + 120L * n : 240L + n;
        if (budget > int.MaxValue / 1000) return 2;
        try
        {
            const int ExtendedLimitInformation = 9, BasicAccountingInformation = 1;
            using var job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
            var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (job.IsInvalid || !SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<Limits>()))
                throw new Win32Exception();
            var info = new ProcessStartInfo(Path.ChangeExtension(typeof(ProbeSupervisor).Assembly.Location, ".exe"))
                { UseShellExecute = false, RedirectStandardInput = true };
            info.ArgumentList.Add("probe-worker");
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using var worker = Process.Start(info)!;
            // Wait for the job assignment before creating any descendants.
            if (!AssignProcessToJobObject(job, worker.Handle))
            {
                var failure = new Win32Exception();
                worker.StandardInput.Close();
                if (!worker.WaitForExit(3000)) worker.Kill(true);
                throw failure;
            }
            Console.WriteLine($"checkpoint probe={args[0]} worker={worker.Id} limit_s={budget}");
            worker.StandardInput.WriteLine("start");
            worker.StandardInput.Close();
            bool done = worker.WaitForExit((int)budget * 1000);
            if (!done) Console.WriteLine("FAIL stage=overall timeout");
            if (!TerminateJobObject(job, 124)) throw new Win32Exception();
            var wait = Stopwatch.StartNew();
            Accounting stats;
            do
            {
                if (!QueryInformationJobObject(job, BasicAccountingInformation, out stats, Marshal.SizeOf<Accounting>(), IntPtr.Zero))
                    throw new Win32Exception();
                if (stats.Active == 0) break;
                Thread.Sleep(30);
            } while (wait.ElapsedMilliseconds < 5000);
            Console.WriteLine($"checkpoint cleanup processes={stats.Total} remaining={stats.Active}");
            return !done ? 124 : stats.Active == 0 ? worker.ExitCode : 1;
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL stage=supervisor error={e.GetType().Name} code={(e as Win32Exception)?.NativeErrorCode ?? e.HResult}");
            return 1;
        }
    }
}
