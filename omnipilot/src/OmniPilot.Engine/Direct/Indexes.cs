using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OmniPilot.Core.Store;

namespace OmniPilot.Engine.Direct;

/// <summary>Target 可以直接交给系统打开：程序路径、shell:AppsFolder 项目或 ms-settings:。</summary>
public sealed record AppEntry(string Name, string Target);

public interface IAppIndex
{
    /// <summary>先找名称相同的，没有时找部分相同的。</summary>
    IReadOnlyList<AppEntry> Find(string name, out bool exact);
    IReadOnlyList<AppEntry> StartingWith(string text, int max);
    /// <summary>同一个软件的其他叫法，用来查找窗口。</summary>
    IReadOnlyList<string> Names(string name);
    /// <summary>所有软件的名称和常用叫法，用来准备本机语音识别的说法。</summary>
    IReadOnlyList<string> All => [];
    /// <summary>它运行的程序（不含扩展名），用来确认新窗口是不是它的；不知道时为空。</summary>
    string Program(AppEntry app) => "";
}

public interface IFileIndex
{
    IReadOnlyList<string> Find(string name, out bool exact);
    /// <summary>“下载”“桌面”等文件夹。</summary>
    string? Folder(string name);
    /// <summary>这台电脑现在有的盘符，大写。</summary>
    IReadOnlyList<char> Drives => [.. DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0]))];
}

internal static class Names
{
    public static string Key(string s) => string.Concat(s.ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>
    /// 在新的 STA 线程中读取：Shell 的 COM 对象只能在建立它的线程中使用，线程结束后就不能再用，所以每次新建、用完释放。
    /// 线程中没有处理的错误会让整个软件退出，所以全部接住并记录，返回 fallback。
    /// </summary>
    public static T OnSta<T>(Func<T> f, T fallback)
    {
        T result = fallback;
        var t = new Thread(() =>
        {
            try { result = f(); }
            catch (Exception e) { CoreLog.Error("读取系统列表出错", e); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return result;
    }
}

/// <summary>
/// 一个 Shell 自动化对象，用完立即释放。不用 dynamic：它会按调用位置缓存绑定结果，其中可能留有上一个线程的对象，
/// 那个线程结束以后再用就会出错（InvalidComObjectException）。
/// </summary>
internal sealed class ShellObject(object com) : IDisposable
{
    public static ShellObject Application() => new(Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!);

    private object? Invoke(string name, BindingFlags kind, object[] args)
    {
        try { return com.GetType().InvokeMember(name, kind, null, com, args); }
        catch (TargetInvocationException e) when (e.InnerException is { } inner) { throw inner; }
    }

    public object? Value(string name) => Invoke(name, BindingFlags.GetProperty, []);
    /// <summary>调用后得到文字、数字等普通的值。</summary>
    public object? Get(string name, params object[] args) => Invoke(name, BindingFlags.InvokeMethod, args);
    public ShellObject? Object(string name) => Value(name) is { } o ? new(o) : null;
    public ShellObject? Call(string name, params object[] args) => Invoke(name, BindingFlags.InvokeMethod, args) is { } o ? new(o) : null;

    /// <summary>文件夹中的项目，逐个取出并释放。单个项目读不到时跳过。</summary>
    public static void Each(string folder, Func<ShellObject, bool> next)
    {
        using var shell = Application();
        using var place = shell.Call("NameSpace", folder);
        using var items = place?.Call("Items");
        for (int i = 0, n = items?.Value("Count") is int c ? c : 0; i < n; i++)
        {
            using var item = items!.Call("Item", i);
            try { if (item is not null && !next(item)) return; }
            catch (COMException e) { CoreLog.Info($"有一个项目读不到：0x{e.HResult:X8}"); }
        }
    }

    public void Dispose() { if (Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); }
}

/// <summary>开始菜单中的软件（含商店应用）、App Paths 和几个系统自带软件。</summary>
internal sealed class AppIndex : IAppIndex
{
    private static readonly string[][] Same =
    [
        ["记事本", "Notepad"], ["计算器", "Calculator", "calc", "win32calc", "CalculatorApp"], ["画图", "Paint", "mspaint"], ["截图工具", "Snipping Tool"],
        ["资源管理器", "文件资源管理器", "File Explorer", "explorer"], ["此电脑", "我的电脑", "This PC", "My Computer"], ["设置", "Settings", "系统设置"], ["任务管理器", "Task Manager", "taskmgr"],
        ["控制面板", "Control Panel"], ["命令提示符", "Command Prompt", "cmd"], ["浏览器", "browser", "默认浏览器"],
        ["谷歌浏览器", "Google Chrome", "chrome"], ["Microsoft Edge", "edge", "msedge"], ["微信", "WeChat", "Weixin"], ["Visual Studio Code", "vscode", "vs code"],
        ["PowerPoint", "ppt"], ["企业微信", "WeCom", "WXWork"], ["钉钉", "DingTalk"], ["网易云音乐", "NetEase Cloud Music", "cloudmusic"],
    ];

    /// <summary>“此电脑”。Windows 11 的资源管理器打开后显示“主文件夹”，所以要单独打开它。</summary>
    public const string ThisPc = "shell:MyComputerFolder";
    /// <summary>“此电脑”在资源管理器中的路径。</summary>
    public const string ThisPcPath = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    /// <summary>开始菜单里也有“此电脑”（This PC）。它是一个文件夹，不是软件：要和上面的用同一个入口，才认得出已经打开的窗口。</summary>
    internal static bool IsThisPc(string name, string path) => path.Equals("Microsoft.Windows.Computer", StringComparison.OrdinalIgnoreCase)
        || path.Contains(ThisPcPath[3..^1], StringComparison.OrdinalIgnoreCase) || ThisPcNames.Any(n => Names.Key(n) == Names.Key(name));
    /// <summary>中英文的叫法，也是它的窗口和标签页的标题。</summary>
    internal static IReadOnlyList<string> ThisPcNames => Same.Single(g => g[0] == "此电脑");

    private readonly object _lock = new();
    private List<AppEntry> _all = [];
    private long _loaded = -1;

    /// <summary>超过 5 分钟就在后台更新；第一次要等读取完成。</summary>
    private List<AppEntry> All()
    {
        lock (_lock)
        {
            if (_loaded < 0) { _all = Load(); _loaded = Environment.TickCount64; }
            else if (Environment.TickCount64 - _loaded > 300_000)
            {
                _loaded = Environment.TickCount64;
                _ = Task.Run(() => { var fresh = Load(); lock (_lock) if (fresh.Count > 0) _all = fresh; });
            }
            return _all;
        }
    }

    private static List<AppEntry> Load()
    {
        var sw = Stopwatch.StartNew();
        var list = Names.OnSta(() =>
        {
            var found = new List<AppEntry>();
            ShellObject.Each("shell:AppsFolder", item =>
            {
                if (item.Value("Name") is string { Length: > 0 } name && item.Value("Path") is string { Length: > 0 } path)
                    found.Add(new(name, IsThisPc(name, path) ? ThisPc : AppsFolder + path));
                return true;
            });
            return found;
        }, []);
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
            foreach (var n in key?.GetSubKeyNames() ?? [])
            {
                using var k = key!.OpenSubKey(n);
                if (k?.GetValue(null) is string p && p.Trim('"') is var exe && Path.IsPathFullyQualified(exe) && File.Exists(exe)) Add(Path.GetFileNameWithoutExtension(n), exe);
            }
        }
        var sys = Environment.SystemDirectory;
        foreach (var (name, exe) in new[] { ("记事本", "notepad.exe"), ("计算器", "calc.exe"), ("画图", "mspaint.exe"), ("任务管理器", "taskmgr.exe"), ("控制面板", "control.exe"), ("命令提示符", "cmd.exe") })
            if (File.Exists(Path.Combine(sys, exe))) Add(name, Path.Combine(sys, exe));
        Add("资源管理器", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        Add("此电脑", ThisPc);
        Add("设置", "ms-settings:");
        if (DefaultBrowser() is { } b) Add("浏览器", b);
        CoreLog.Info($"软件索引：{list.Count} 个，用时 {sw.ElapsedMilliseconds} 毫秒");
        return list;

        void Add(string name, string target)
        {
            if (!Aliases(name).Any(a => list.Any(e => Names.Key(e.Name) == Names.Key(a)))) list.Add(new(name, target));
        }
    }

    /// <summary>立即重新读取，相当于过了 5 分钟。</summary>
    internal void Reload() { var fresh = Load(); lock (_lock) (_all, _loaded) = (fresh, Environment.TickCount64); }

    private static string? DefaultBrowser()
    {
        var id = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice", "ProgId", null) as string;
        if (id is null || Registry.GetValue($@"HKEY_CLASSES_ROOT\{id}\shell\open\command", null, null) is not string cmd) return null;
        var exe = cmd.StartsWith('"') ? cmd.Split('"')[1] : cmd.Split(' ')[0];
        return File.Exists(exe) ? exe : null;
    }

    private static IReadOnlyList<string> Aliases(string name)
    {
        var k = Names.Key(name);
        return Same.FirstOrDefault(g => g.Any(n => Names.Key(n) == k)) ?? [name];
    }

    IReadOnlyList<string> IAppIndex.Names(string name) => [name, .. Aliases(name).Where(a => a != name)];

    private const string AppsFolder = @"shell:AppsFolder\";

    string IAppIndex.Program(AppEntry app)
    {
        var target = app.Target;
        if (target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return "SystemSettings";
        if (target == ThisPc) return "explorer";
        var id = target.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase) ? target[AppsFolder.Length..] : target;
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(id);
        if (id.Length == target.Length || id.Contains('!')) return ""; // 商店应用按编号确认
        // 其余的是开始菜单中的快捷方式，读出它指向的程序
        return Direct.Names.OnSta(() =>
        {
            using var shell = ShellObject.Application();
            using var place = shell.Call("NameSpace", "shell:AppsFolder");
            using var item = place?.Call("ParseName", id);
            return item?.Get("ExtendedProperty", "System.Link.TargetParsingPath") is string { Length: > 0 } exe && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(exe) : "";
        }, "");
    }

    IReadOnlyList<string> IAppIndex.All => [.. All().Where(e => !Side(e.Name)).SelectMany(e => Aliases(e.Name).Prepend(e.Name)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static bool Side(string name) => name.Contains("卸载") || name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("readme", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<AppEntry> Find(string name, out bool exact)
    {
        var all = All();
        var keys = Aliases(name).Select(Names.Key).Where(k => k.Length > 0).ToList();
        var same = all.Where(e => keys.Contains(Names.Key(e.Name))).ToList();
        exact = same.Count > 0;
        if (exact) return [same[0]]; // 名称相同的是同一个软件的不同入口
        var key = Names.Key(name);
        if (key.Length < 2) return [];
        return [.. all.Where(e => Names.Key(e.Name).Contains(key) && (!Side(e.Name) || Side(name))).OrderBy(e => e.Name.Length).DistinctBy(e => Names.Key(e.Name)).Take(8)];
    }

    public IReadOnlyList<AppEntry> StartingWith(string text, int max)
    {
        var key = Names.Key(text);
        return key.Length == 0 ? [] : [.. All().Where(e => Names.Key(e.Name).StartsWith(key) && !Side(e.Name)).OrderBy(e => e.Name.Length).DistinctBy(e => Names.Key(e.Name)).Take(max)];
    }
}

/// <summary>只查桌面、文档、下载和最近使用的文件，不读取文件内容。</summary>
internal sealed class FileIndex(IReadOnlyList<string>? roots = null, string? recent = null) : IFileIndex
{
    [DllImport("shell32")] private static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, [MarshalAs(UnmanagedType.LPWStr)] out string path);

    private static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    private static string Downloads => SHGetKnownFolderPath(new("374DE290-123F-4565-9164-39C4925E467B"), 0, 0, out var p) == 0 ? p : "";

    private readonly object _lock = new();
    private List<string> _all = [];
    private long _loaded = -1;

    public string? Folder(string name) => Names.Key(name.EndsWith("文件夹") ? name[..^3] : name) switch
    {
        "下载" or "downloads" or "download" or "downloadsfolder" => Exists(Downloads),
        "桌面" or "desktop" => Exists(Special(Environment.SpecialFolder.DesktopDirectory)),
        "文档" or "我的文档" or "documents" or "mydocuments" or "documentsfolder" => Exists(Special(Environment.SpecialFolder.MyDocuments)),
        "图片" or "pictures" or "picturesfolder" => Exists(Special(Environment.SpecialFolder.MyPictures)),
        "音乐" or "musicfolder" => Exists(Special(Environment.SpecialFolder.MyMusic)),
        "视频" or "videos" or "videosfolder" => Exists(Special(Environment.SpecialFolder.MyVideos)),
        _ => null,
    };

    /// <summary>下次查找时重新读取。</summary>
    internal void Expire() { lock (_lock) _loaded = -1; }

    private static string? Exists(string p) => Directory.Exists(p) ? p : null;

    private List<string> All()
    {
        lock (_lock)
        {
            if (_loaded >= 0 && Environment.TickCount64 - _loaded < 30_000) return _all;
            var sw = Stopwatch.StartNew();
            var o = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
            var list = new List<string>();
            foreach (var root in roots ?? [Special(Environment.SpecialFolder.DesktopDirectory), Special(Environment.SpecialFolder.MyDocuments), Downloads])
            {
                if (!Directory.Exists(root)) continue;
                foreach (var f in Directory.EnumerateFileSystemEntries(root, "*", o))
                {
                    list.Add(f);
                    if (list.Count > 30_000 || sw.ElapsedMilliseconds > 3000) break;
                }
            }
            if (roots is null || recent is not null) list.AddRange(Recent(recent ?? Special(Environment.SpecialFolder.Recent)));
            _all = [.. list.Distinct(StringComparer.OrdinalIgnoreCase)];
            _loaded = Environment.TickCount64;
            return _all;
        }
    }

    private static List<string> Recent(string folder) => Names.OnSta(() =>
    {
        var found = new List<string>();
        ShellObject.Each(folder, item =>
        {
            if (item.Value("IsLink") is not true) return true;
            using var link = item.Object("GetLink");
            // 网络路径不检查是否存在，否则会向对方发送登录信息
            if (link?.Value("Path") is string { Length: > 3 } p && Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\") && Path.Exists(p)) found.Add(p);
            return found.Count < 200;
        });
        return found;
    }, []);

    public IReadOnlyList<string> Find(string name, out bool exact)
    {
        exact = false;
        var key = Names.Key(name);
        if (key.Length < 2) return [];
        var all = All();
        var same = all.Where(f => Names.Key(Path.GetFileName(f)) == key || Names.Key(Path.GetFileNameWithoutExtension(f)) == key).Take(8).ToList();
        exact = same.Count > 0;
        return exact ? same : [.. all.Where(f => Names.Key(Path.GetFileName(f)).Contains(key)).OrderBy(f => Path.GetFileName(f).Length).Take(8)];
    }
}
