using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace OmniPilot.Engine.Sources;

/// <summary>查找程序时用到的几个位置；测试用假的文件夹代替。没有填写的位置不查找，不会找到这台电脑上真实的程序。</summary>
public sealed record ProgramPlaces(string Local, string Roaming, string Profile, string Path)
{
    /// <summary>为所有用户安装的程序放在这里。</summary>
    public string ProgramFiles { get; init; } = "";
    /// <summary>用户用环境变量 CODEX_HOME 改过的 Codex 文件夹；没有改时为空。</summary>
    public string CodexHome { get; init; } = "";
    /// <summary>正在运行的同名程序的位置。只看位置，不影响它们。</summary>
    public Func<string, IReadOnlyList<string>>? Running { get; init; }
    /// <summary>名称以参数开头的商店应用；系统报告错误时返回 null。</summary>
    public Func<string, IReadOnlyList<StorePackage>?>? Store { get; init; }
    /// <summary>“已安装的应用”列表中，名称含有参数的软件的安装文件夹。</summary>
    public Func<string, IReadOnlyList<string>>? Installed { get; init; }
    /// <summary>读取程序的数字签名；不填时用 Windows 检查。</summary>
    public Func<string, string?>? Publisher { get; init; }

    private static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    public static ProgramPlaces Current => new(Folder(Environment.SpecialFolder.LocalApplicationData), Folder(Environment.SpecialFolder.ApplicationData),
        Folder(Environment.SpecialFolder.UserProfile), Paths())
    {
        ProgramFiles = Folder(Environment.SpecialFolder.ProgramFiles), CodexHome = Environment.GetEnvironmentVariable("CODEX_HOME") ?? "",
        Running = Copies, Store = Packages, Installed = Listed,
    };

    /// <summary>自己启动以后才安装的程序，不在自己的 PATH 中，所以也读系统现在的设置。</summary>
    private static string Paths() => string.Join(';', new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }.Select(t =>
    {
        try { return Environment.GetEnvironmentVariable("PATH", t); }
        catch (SecurityException) { return null; }
    }).Where(p => !string.IsNullOrEmpty(p)));

    private static IReadOnlyList<string> Copies(string name)
    {
        var found = new List<string>();
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
                try { if (p.MainModule?.FileName is { } f) found.Add(f); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // 别的用户的，或刚好退出
        return found;
    }

    /// <summary>
    /// 应用包接口要用完整的系列名称查询。每个安装过的商店应用在 %LOCALAPPDATA%\Packages 中有一个同名文件夹；正式版的名称另外写明，没有这个文件夹时也能找到。
    /// </summary>
    private static IReadOnlyList<StorePackage>? Packages(string prefix)
    {
        List<string> families = [];
        if (CodexFamily.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) families.Add(CodexFamily);
        families.AddRange(ProgramLocator.Folders(System.IO.Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Packages"), prefix + "*").Select(d => System.IO.Path.GetFileName(d)!));
        var all = new List<StorePackage>();
        foreach (var f in families.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (StoreApps.Find(f) is not { } some) return null;
            all.AddRange(some);
        }
        return all;
    }

    private const string CodexFamily = "OpenAI.Codex_2p2nqsd0c76g0";

    private static IReadOnlyList<string> Listed(string name)
    {
        var found = new List<string>();
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var list = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var id in list?.GetSubKeyNames() ?? [])
                {
                    using var app = list!.OpenSubKey(id);
                    if (app?.GetValue("DisplayName") is string shown && shown.Contains(name, StringComparison.OrdinalIgnoreCase) && app.GetValue("InstallLocation") is string { Length: > 3 } dir) found.Add(dir.Trim('"', ' '));
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { } // 没有权限看的当作没有
        return found;
    }
}
