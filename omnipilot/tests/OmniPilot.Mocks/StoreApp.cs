using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Mocks;

/// <summary>
/// 模拟微软商店版 Codex 的安装文件夹。权限和真实的一样：WindowsApps 不能列出，里面的程序可以读取，但不能启动（“拒绝访问”）。
/// 拒绝的权限对管理员也有效。
/// </summary>
public sealed class StoreApp : IDisposable
{
    public static readonly string[] Parts = ["codex.exe", "codex-code-mode-host.exe", "codex-command-runner.exe", "codex-windows-sandbox-setup.exe"];
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    private readonly string _root;
    private readonly List<StorePackage> _packages = [];
    /// <summary>现在安装的应用包，给替身配置中的 codex.store 使用。</summary>
    public string ListFile { get; }

    public StoreApp(string dir)
    {
        _root = Path.Combine(dir, "WindowsApps");
        ListFile = Path.Combine(dir, "store.json");
        Directory.CreateDirectory(_root);
        Rule(new DirectoryInfo(_root), FileSystemRights.ListDirectory, true);
        Save();
    }

    public IReadOnlyList<StorePackage> Find(string prefix) => [.. _packages.Where(p => p.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];

    /// <summary>安装一个版本；原来的版本同时去掉，和商店更新一样。</summary>
    /// <param name="gui">有窗口的程序，代替界面程序 app\Codex.exe。</param>
    public StorePackage Install(string version, string gui)
    {
        var name = $"OpenAI.Codex_{version}_x64__sample";
        var package = new StorePackage(name, Path.Combine(_root, name));
        var resources = Directory.CreateDirectory(Path.Combine(package.Folder, "app", "resources")).FullName;
        File.Copy(gui, Path.Combine(package.Folder, "app", "Codex.exe"));
        MockProgram.InstallAlone(resources, "codex.exe");
        foreach (var part in Parts.Skip(1)) File.WriteAllText(Path.Combine(resources, part), part + version);
        File.WriteAllText(Path.Combine(resources, "app.asar"), "界面用的文件，不应复制");
        File.WriteAllText(Path.Combine(resources, "node.exe"), "界面用的文件，不应复制");
        foreach (var exe in Directory.GetFiles(package.Folder, "*.exe", SearchOption.AllDirectories)) Rule(new FileInfo(exe), FileSystemRights.ExecuteFile, true);
        var old = _packages.ToList();
        _packages.Clear();
        _packages.Add(package);
        Save();
        foreach (var p in old) Directory.Delete(p.Folder, true);
        return package;
    }

    public void Uninstall()
    {
        foreach (var p in _packages) Directory.Delete(p.Folder, true);
        _packages.Clear();
        Save();
    }

    private void Save()
    {
        File.WriteAllText(ListFile + ".new", JsonSerializer.Serialize(_packages, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, IgnoreReadOnlyProperties = true }), new UTF8Encoding(false));
        File.Move(ListFile + ".new", ListFile, true);
    }

    private static void Rule(FileSystemInfo f, FileSystemRights what, bool deny)
    {
        var rule = new FileSystemAccessRule(Everyone, what, AccessControlType.Deny);
        if (f is DirectoryInfo d) { var s = d.GetAccessControl(AccessControlSections.Access); if (deny) s.AddAccessRule(rule); else s.RemoveAccessRule(rule); d.SetAccessControl(s); }
        else if (f is FileInfo x) { var s = x.GetAccessControl(AccessControlSections.Access); if (deny) s.AddAccessRule(rule); else s.RemoveAccessRule(rule); x.SetAccessControl(s); }
    }

    /// <summary>恢复列出的权限，测试文件夹才能删除。</summary>
    public void Dispose() { if (Directory.Exists(_root)) Rule(new DirectoryInfo(_root), FileSystemRights.ListDirectory, false); }
}
