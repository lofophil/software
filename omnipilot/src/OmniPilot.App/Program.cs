using System.Security.Cryptography;
using System.Text;
using System.Windows;
using OmniPilot.Core;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Secrets;

namespace OmniPilot.App;

/// <summary>
/// 启动后桌面上只有语音浮标，通知区域有图标，主界面不打开；已经在运行时再次启动会打开主界面。
/// 启动参数：--background（开机启动使用，和平时启动一样）；--exit 让正在运行的 OmniPilot 退出（安装和卸载使用）；
/// --show 启动时同时打开主界面（自动检查使用：浮标是工具窗口，检查程序看不到）；
/// --data 文件夹，或环境变量 OMNIPILOT_DATA：使用单独的数据，凭据名称也分开，不改开机启动（测试使用）；
/// --no-listen 启动后不自动打开麦克风监听，不改设置（自动检查使用）；
/// --stand-ins 配置文件：和 --data 一起用，把浏览器、关机、声音和 API 换成替身（测试使用，见 dev-notes/App.md）；
/// --test-window：在单独的进程中打开测试窗口，不受“只运行一个”限制（测试使用）。
/// </summary>
internal static class Program
{
    public const string DataVariable = "OMNIPILOT_DATA";

    /// <summary>参数优先，其次是环境变量；都没有时为 null，使用平时的数据。</summary>
    internal static string? DataFolder(string[] args)
    {
        var given = Array.IndexOf(args, "--data") is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : Environment.GetEnvironmentVariable(DataVariable);
        return string.IsNullOrWhiteSpace(given) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(given));
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Dpi.EnsureProcess();
        if (args.Contains("--test-window")) return Testing.TestWindow.Run(args);
        var data = DataFolder(args);
        var scope = data is null ? "" : "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16];
        if (args.Contains("--exit")) return SingleInstance.AskToExit(scope, TimeSpan.FromSeconds(15)) ? 0 : 1;
        var (config, problem, ignored) = Testing.StandIns.Read(args);
        if (problem.Length > 0)
        {
            // 继续启动会用到真实的浏览器、关机和 API
            Directory.CreateDirectory(data!);
            File.WriteAllText(Path.Combine(data!, "standins.error.txt"), problem);
            return 3;
        }
        using var single = SingleInstance.Claim(scope);
        if (single is null) return 0; // 已经在运行，刚才已让它显示主界面

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppHost? host = null;
        using var stand = config is null ? null : new Testing.StandIns(config, data!, app.Dispatcher);
        int code = 0;
        app.Startup += (_, _) =>
        {
            try
            {
                host = new(new AppOptions
                {
                    Core = data is null ? null : stand?.Core(data) ?? new CoreOptions { DataDir = data },
                    Engine = data is null ? null : stand?.Engine(new KeyVault($"OmniPilot{scope}/")) ?? new EngineOptions { Vault = new KeyVault($"OmniPilot{scope}/") },
                    Assist = stand?.Assist(),
                    AutoStart = data is null ? null : new MemoryAutoStart(),
                    Listen = !args.Contains("--no-listen"),
                });
                if (ignored) CoreLog.Warn($"没有写 --data，忽略 {Testing.StandIns.Argument}");
                stand?.Start(host.Engine.Router);
                single.Show += () => app.Dispatcher.BeginInvoke(() => host.Ui.ShowMain());
                single.Exit += () => app.Dispatcher.BeginInvoke(() => _ = host.ExitAsync());
                host.Start();
                if (args.Contains("--show")) host.Ui.ShowMain();
            }
            catch (Exception e)
            {
                CoreLog.Error("不能启动", e);
                MessageBox.Show($"OmniPilot 不能启动。\nOmniPilot could not start.\n\n{Redactor.Clean(e.Message)}", "OmniPilot", MessageBoxButton.OK, MessageBoxImage.Error);
                code = 1;
                app.Shutdown();
            }
        };
        app.Run();
        return code;
    }
}
