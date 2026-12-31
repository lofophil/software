using System.Diagnostics;
using System.IO.Compression;
using System.Management;
using System.Text;
using OmniPilot.App;
using OmniPilot.Assist;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine;
using OmniPilot.Mocks;
using OmniPilot.Plugins;
using OmniPilot.UI;

namespace OmniPilot.Soak;

/// <summary>
/// 便携版长时间待命（AT10-03）：解压 zip，用模拟 Codex 启动，检查只有浮标、没有主界面，打开并关闭一次主界面后待命，检查没有模型请求、
/// 内存和句柄没有一直增加，反复打开主界面也不增加，正常退出和强制结束后都没有残留子进程，另外启动的模拟 Codex 不受影响。
/// 用法：OmniPilot.Soak --zip 便携版.zip --dir 空文件夹 [--minutes 30] [--reopen 20] [--listen]
/// 默认不打开麦克风；--listen 时打开真实麦克风监听，要在安静的房间中运行。
/// 最后一行是结论；通过时返回 0。
/// </summary>
internal static class Program
{
    private sealed class Failed(string message) : Exception(message);

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (Arg("--zip") is not { } zip || Arg("--dir") is not { } dir) { Console.WriteLine("用法：--zip 便携版.zip --dir 空文件夹 [--minutes 30] [--listen]"); return 2; }
        double minutes = double.TryParse(Arg("--minutes"), System.Globalization.CultureInfo.InvariantCulture, out var m) && m > 0 ? m : 30;
        try
        {
            Console.WriteLine("通过：" + await RunAsync(Path.GetFullPath(zip), Path.GetFullPath(dir), minutes, args.Contains("--listen"), int.TryParse(Arg("--reopen"), out var n) && n > 0 ? n : 20));
            return 0;
        }
        catch (Exception e)
        {
            if (e is not Failed) Console.WriteLine(e);
            Console.WriteLine("没有通过：" + e.Message);
            return 1;
        }
    }

    /// <summary>主界面被别的程序关闭的次数上限。</summary>
    private const int MostLost = 2;

    private static void Check(bool ok, string message) { if (!ok) throw new Failed(message); }

    private static async Task Until(Func<bool> f, string what, int seconds)
    {
        for (var sw = Stopwatch.StartNew(); !f(); await Task.Delay(100)) Check(sw.Elapsed.TotalSeconds < seconds, $"{seconds} 秒内没有等到：{what}");
    }

    private static List<int> Children(int pid)
    {
        using var q = new ManagementObjectSearcher($"SELECT ProcessId FROM Win32_Process WHERE ParentProcessId={pid}");
        return [.. q.Get().Cast<ManagementObject>().Select(o => Convert.ToInt32(o["ProcessId"]))];
    }

    private static bool Alive(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; } }

    /// <param name="reopen">待命之后再打开主界面的次数。</param>
    private static async Task<string> RunAsync(string zip, string dir, double minutes, bool listen, int reopen)
    {
        // 便携版使用正式的单实例名称；用户正在运行 OmniPilot 时不能测试，也不去关闭它
        if (Mutex.TryOpenExisting(@"Local\OmniPilot", out var running)) { running.Dispose(); throw new Failed("OmniPilot 正在运行，请先从托盘退出再测试"); }
        var app = Path.Combine(dir, "app");
        Check(!Directory.Exists(app), "文件夹不是空的：" + dir);
        ZipFile.ExtractToDirectory(zip, app);
        var exe = Path.Combine(app, "OmniPilot.exe");
        Check(File.Exists(exe) && File.Exists(Path.Combine(app, "portable.flag")) && !File.Exists(Path.Combine(app, "installed.flag")), "便携版 zip 的内容不对");

        var (codex, claude, other) = (new MockProgram(dir, "codex"), new MockProgram(dir, "claude"), new MockProgram(dir, "other"));
        var data = Path.Combine(app, "Data");
        using (var c = new CoreServices(new CoreOptions { DataDir = data, ShowOverlay = false, InstallHooks = false }))
        {
            c.Settings.Set(EngineKeys.CodexPath, MockProgram.Exe);
            c.Settings.Set(EngineKeys.ClaudePath, MockProgram.Exe);
            if (!listen) c.Settings.Set(AssistKeys.VoiceSource, "text");
            c.Settings.Set("app.welcomed", true);
            c.Settings.Set(SettingKeys.Screen, "allow");
            // 待命时间很长，不占用默认快捷键，否则同时运行的其他测试会失败
            c.Settings.Set(AssistKeys.TranslateHotkey, "");
            c.Settings.Set(AssistKeys.TalkHotkey, "");
            c.Settings.Set(UiServices.HotkeySetting, "Ctrl+Alt+Shift+F3");
            // 装好并启用测试用的 stdio 插件，它也是软件的子进程
            var plugin = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "OmniPilot.Plugins.Tests", Path.GetRelativePath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."), AppContext.BaseDirectory), "OmniPilot.Plugins.Tests.exe"));
            Check(File.Exists(plugin), "没有找到测试插件：" + plugin);
            var notes = Directory.CreateDirectory(Path.Combine(dir, "plugin")).FullName;
            await using var plugins = new PluginManager(c);
            var preview = await plugins.InspectAsync(new("示例笔记插件", PluginTransport.Stdio, $"\"{plugin}\" --plugin \"{notes}\""), CancellationToken.None);
            await plugins.SetEnabledAsync(plugins.Install(preview).Id, true, CancellationToken.None);
        }

        Process Launch(params string[] more)
        {
            var si = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = app };
            foreach (var a in more) si.ArgumentList.Add(a);
            if (!listen) si.ArgumentList.Add("--no-listen");
            foreach (var (k, v) in codex.Env) si.Environment[k] = v;
            si.Environment.Remove("OMNIPILOT_DATA");
            return Process.Start(si)!;
        }
        static WindowRef? Shown(Process p, string title) => WindowService.TopLevel().FirstOrDefault(w => w.Pid == p.Id && w.Title == title);
        async Task<Process> Start()
        {
            int before = codex.Count("start");
            var p = Launch("--background");
            await Until(() => codex.Count("start") > before || p.HasExited, "软件启动", 60);
            Check(!p.HasExited, "软件启动后退出了");
            await Until(() => Shown(p, "OmniPilot floater") is not null, "浮标出现", 20);
            Check(Shown(p, "OmniPilot") is null, "启动后不应该打开主界面");
            return p;
        }
        async Task Exit(Process p)
        {
            using var ask = Launch("--exit");
            await ask.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Check(ask.ExitCode == 0, "--exit 没有成功");
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check(p.ExitCode == 0, "退出码是 " + p.ExitCode);
        }

        (double Mb, int Handles) Measure(Process p) { p.Refresh(); return (p.PrivateMemorySize64 / 1048576.0, p.HandleCount); }
        string Show(string when, (double Mb, int Handles) v) => $"{when}：内存 {v.Mb:0} MB，句柄 {v.Handles}";
        // 输入法等软件会把自己的组件放进有窗口的程序。记下新出现的组件，内存突然变化时才知道是谁引起的
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void News(Process p)
        {
            var added = new List<string>();
            try
            {
                p.Refresh();
                foreach (ProcessModule x in p.Modules)
                    using (x)
                        if (seen.Add(x.FileName) && !x.FileName.StartsWith(app, StringComparison.OrdinalIgnoreCase)) added.Add($"{x.ModuleName}（{x.FileVersionInfo.CompanyName ?? "未写公司"}）");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Console.WriteLine("  读不到组件：" + e.Message); return; }
            var others = added.Where(a => !a.Contains("Microsoft")).ToList();
            if (added.Count > 0) Console.WriteLine($"  新加载系统组件 {added.Count - others.Count} 个，其他软件的组件：{(others.Count > 0 ? string.Join("、", others) : "无")}");
        }
        // 和用户再次启动软件一样：已经运行的那个显示主界面。关闭后窗口只是隐藏
        int lost = 0;
        async Task OpenAndClose(Process p)
        {
            WindowRef? Main() => Shown(p, "OmniPilot");
            while (true)
            {
                Check(!p.HasExited, "软件退出了");
                using (var again = Launch())
                {
                    await again.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                    Check(again.ExitCode == 0, "再次启动时退出码是 " + again.ExitCode);
                }
                await Until(() => Main() is not null, "主界面出现", 20);
                await Task.Delay(500);
                if (Main() is { } open) { WindowService.RequestClose(open); break; }
                // 同一桌面上的其他测试或用户可能关闭了它。写明当时的情况并重做这一次；次数多就是软件自己的问题
                lost++;
                Console.WriteLine($"  主界面出现后 0.5 秒内不见了（第 {lost} 次）：软件{(p.HasExited ? "已经退出" : "仍在运行")}，桌面{(WindowService.DesktopAvailable() ? "可用" : "不可用")}，前台程序 {WindowService.Foreground()?.Process ?? "无"}");
                Check(lost <= MostLost, $"主界面出现后自己不见了 {lost} 次");
            }
            await Until(() => Main() is null, "主界面关闭", 20);
            // 其他软件的窗口变化时，列出的窗口可能一时不全
            await Until(() => Shown(p, "OmniPilot floater") is not null, "关闭主界面后浮标仍在", 5);
        }

        var si = new ProcessStartInfo(MockProgram.Exe, "app-server") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var (k, v) in other.Env) si.Environment[k] = v;
        using var stranger = Process.Start(si)!; // 代表用户另外在用的 Codex
        Process? main = null;
        try
        {
            main = await Start();
            var total = TimeSpan.FromMinutes(minutes);
            var warm = TimeSpan.FromSeconds(Math.Min(120, total.TotalSeconds / 3)); // 刚启动时内存还在变化，不计入
            Console.WriteLine($"待命 {minutes:0.##} 分钟，监听{(listen ? "打开" : "关闭")}");
            await Task.Delay(2000);
            Console.WriteLine(Show("启动 2 秒", Measure(main)));
            News(main);
            await Task.Delay(warm / 2);
            // 有两样东西只加载一次，之后不释放：输入法放进本进程的组件（搜狗约 38 MB、320 个句柄）和主界面（约 10 MB）。
            // 输入法什么时候加载由系统决定，可能在启动时，也可能在待命一段时间之后。先打开一次主界面并让输入框得到焦点，
            // 使它们都计入起点，否则会被当成“一直增加”
            Console.WriteLine(Show("主界面打开之前", Measure(main)));
            News(main);
            await OpenAndClose(main);
            await Task.Delay(warm / 2);
            Console.WriteLine(Show("主界面打开并关闭一次之后", Measure(main)));
            News(main);
            var samples = new List<(double Mb, int Handles)>();
            var children = Children(main.Id);
            Check(children.Count >= 2, $"应该启动模拟 Codex 和测试插件，实际有 {children.Count} 个子进程");
            main.Refresh();
            var cpu = main.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            var step = TimeSpan.FromSeconds(Math.Clamp(total.TotalSeconds / 60, 1, 20));
            while (clock.Elapsed < total - warm)
            {
                await Task.Delay(step);
                Check(!main.HasExited, "待命时软件退出了");
                main.Refresh();
                samples.Add((main.PrivateMemorySize64 / 1048576.0, main.HandleCount));
                if (samples.Count > 1 && (samples[^1].Mb - samples[^2].Mb > 10 || samples[^1].Handles - samples[^2].Handles > 50))
                {
                    Console.WriteLine(Show($"{(clock.Elapsed + warm).TotalMinutes:0.0} 分钟时突然增加", samples[^1]));
                    News(main);
                }
                if (samples.Count % 10 == 0) Console.WriteLine($"{(clock.Elapsed + warm).TotalMinutes:0.0} 分钟：内存 {samples[^1].Mb:0} MB，句柄 {samples[^1].Handles}");
            }
            // 用前三分之一和后三分之一的中间值比较，不受偶然的高低影响
            int third = Math.Max(1, samples.Count / 3);
            static T Middle<T>(IEnumerable<T> v) { var s = v.Order().ToList(); return s[s.Count / 2]; }
            double mb0 = Middle(samples.Take(third).Select(s => s.Mb)), mb1 = Middle(samples.TakeLast(third).Select(s => s.Mb));
            int h0 = Middle(samples.Take(third).Select(s => s.Handles)), h1 = Middle(samples.TakeLast(third).Select(s => s.Handles));
            double load = (main.TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds * 100;
            var numbers = $"内存 {mb0:0}→{mb1:0} MB，句柄 {h0}→{h1}，处理器 {load:0.0}%（单核）";
            Console.WriteLine(numbers);
            Check(codex.Turns == 0 && claude.Turns == 0, $"待命时发送了模型请求：Codex {codex.Turns}，Claude Code {claude.Turns}");
            Check(codex.Count("rpc thread/realtime") == 0, "待命时开始了语音上传");
            Check(mb1 - mb0 < 30, "内存一直增加：" + numbers);
            Check(h1 - h0 < 150, "句柄一直增加：" + numbers);

            // 反复打开主界面也不能一直增加，否则上面把第一次计入起点就会掩盖泄漏
            var after = Measure(main);
            var reopened = "";
            for (int i = 1; i <= reopen; i++)
            {
                await OpenAndClose(main);
                if (i % 10 != 0 && i != reopen) continue;
                await Task.Delay(3000);
                after = Measure(main);
                Console.WriteLine(reopened = Show($"再打开并关闭主界面 {i} 次之后", after));
            }
            Check(after.Mb - mb1 < 30 && after.Handles - h1 < 150, "反复打开主界面时一直增加：" + reopened);
            Check(codex.Turns == 0 && claude.Turns == 0, "打开主界面时发送了模型请求");

            children = [.. children.Union(Children(main.Id))];
            await Exit(main);
            await Until(() => !children.Any(Alive), "正常退出后子进程结束", 10);
            Check(!stranger.HasExited, "另外启动的 Codex 被结束了");
            Check(Directory.GetFiles(data, "*.db").Length > 0, "数据不在便携版自己的文件夹中");

            main.Dispose();
            main = await Start();
            children = Children(main.Id);
            Check(children.Count > 0, "再次启动后没有启动模拟 Codex");
            main.Kill(); // 模拟异常退出，只结束自己启动的这一个
            await main.WaitForExitAsync();
            await Until(() => !children.Any(Alive), "强制结束后子进程结束", 10);
            main.Dispose();
            main = await Start();
            await Exit(main);
            Check(!stranger.HasExited, "另外启动的 Codex 被结束了");
            Check(codex.Turns == 0, "再次启动后发送了模型请求");
            return $"便携版待命 {minutes:0.##} 分钟，模型请求 0 次，{numbers}{(lost > 0 ? $"；主界面有 {lost} 次在关闭之前就不见了，已重做" : "")}；正常退出和强制结束后没有残留子进程，另外启动的 Codex 不受影响";
        }
        finally
        {
            if (main is { HasExited: false }) main.Kill();
            main?.Dispose();
            if (!stranger.HasExited) stranger.Kill();
        }
    }
}
