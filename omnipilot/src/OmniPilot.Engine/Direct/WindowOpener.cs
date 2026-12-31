using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;

namespace OmniPilot.Engine.Direct;

/// <summary>打开软件、文件和网址时用到的窗口操作。单元测试用替身，不读取也不切换这台电脑上真实的窗口。</summary>
public interface IWindowDesk
{
    bool Available { get; }
    /// <summary>可见的普通窗口，从最上层到最下层，不含本软件、桌面和任务栏。</summary>
    IReadOnlyList<WindowRef> All();
    WindowRef? Foreground();
    /// <summary>切换到前面；前台就是它或它的对话框时返回 true。</summary>
    bool Activate(WindowRef w, CancellationToken ct);
    /// <summary>前台是它，或它的菜单、对话框。</summary>
    bool InFront(WindowRef w);
    /// <summary>浏览器窗口的网址；读不到时为 null。</summary>
    Task<string?> UrlAsync(WindowRef w, CancellationToken ct);
    bool IsForbidden(WindowRef w, string? url);
    /// <summary>pid 是不是 root，或由它启动的程序。</summary>
    bool StartedBy(int pid, int root);
    bool Running(int pid);
    /// <summary>商店应用的编号；不是商店应用时为 null。</summary>
    string? AppId(int pid);
    /// <summary>没有指明窗口时用哪个：刚才打开或操作的窗口，或用户后来换过去的窗口。</summary>
    WindowRef? Current();
    /// <summary>可以直接写字的记事本；没有时为 null。</summary>
    WindowRef? Notes();
    /// <summary>记住刚才打开的窗口。</summary>
    void Note(WindowRef w);
    /// <summary>资源管理器窗口中打开的文件夹，每个标签页一个；读不到时为空。</summary>
    IReadOnlyList<string> Folders(WindowRef w);
    /// <summary>切换到窗口中名称相同的标签页（Windows 11）；没有时返回 false。</summary>
    Task<bool> SelectTabAsync(WindowRef w, IReadOnlyList<string> names, CancellationToken ct);
}

/// <summary>怎样认出要打开的窗口。</summary>
internal abstract record OpenTarget
{
    /// <summary>应该由哪个程序显示（不含扩展名）；不知道时为空。</summary>
    public string Program { get; init; } = "";

    protected bool ByProgram(WindowRef w) => Program.Length > 0 && w.Process.Equals(Program, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Names：这个软件的各种叫法。Id：商店应用的编号。</summary>
internal sealed record AppTarget(IReadOnlyList<string> Names, string Id = "") : OpenTarget
{
    /// <summary>确定是它：程序相同，或者程序名就是它的一个叫法。资源管理器还显示桌面和很多小窗口，只认文件夹窗口。</summary>
    public bool Sure(WindowRef w, string? id) =>
        ByProgram(w) && (!IsExplorer(w) || w.ClassName is "CabinetWClass" or "ExploreWClass")
        || Id.Length > 0 && Id.Equals(id, StringComparison.OrdinalIgnoreCase)
        || !IsExplorer(w) && w.Process.Length > 0 && Names.Any(n => Direct.Names.Key(n) == Direct.Names.Key(w.Process))
        // 命令行窗口的标题常常是程序的路径
        || Program.Length > 0 && w.Title.Contains(Program + ".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>只有标题像它：“文档 - 软件名”。文件夹窗口的标题是文件夹名，必须整个相同。</summary>
    public bool Likely(WindowRef w) => Names.Any(n => n.Length > 1 && (w.Title.Equals(n, StringComparison.OrdinalIgnoreCase)
        || !IsExplorer(w) && (w.Title.EndsWith("- " + n, StringComparison.OrdinalIgnoreCase) || w.Title.EndsWith("— " + n, StringComparison.OrdinalIgnoreCase))));

    /// <summary>
    /// 已经打开的窗口，确定就是这个软件的。比 Sure 严：标题里写着程序名的可能是别的软件；最小化的商店应用读不到真正的程序，标题整个相同才算。
    /// </summary>
    public bool Already(WindowRef w, string? id) =>
        ByProgram(w) && (!IsExplorer(w) || w.ClassName is "CabinetWClass" or "ExploreWClass")
        || Id.Length > 0 && Id.Equals(id, StringComparison.OrdinalIgnoreCase)
        || !IsExplorer(w) && w.Process.Length > 0 && Names.Any(n => Direct.Names.Key(n) == Direct.Names.Key(w.Process))
        || w.ClassName == "ApplicationFrameWindow" && Names.Any(n => w.Title.Equals(n, StringComparison.OrdinalIgnoreCase));

    internal static bool IsExplorer(WindowRef w) => w.Process.Equals("explorer", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Shown：文件夹在资源管理器中显示的名称，例如“下载”。</summary>
internal sealed partial record FileTarget(string Path, bool Folder, string Shown = "") : OpenTarget
{
    /// <summary>其他可能的显示名称，例如“此电脑”和“This PC”。</summary>
    public IReadOnlyList<string> Also { get; init; } = [];
    /// <summary>找不到另一个同名的文件，看标题就能确定是它。</summary>
    public bool Unique { get; init; }

    /// <summary>名称后面还有软件名（“下载 - 文件资源管理器”），或 Windows 11 的“和另外 2 个选项卡”。</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^(\s+[-–—]\s|\s*(和|以?及|与|and)\s*(另外|其他|其它)?\s*\d+\s*(个|more|other))", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex AfterName();

    /// <summary>窗口和标签页会用的名称。</summary>
    public IReadOnlyList<string> Labels => [.. new[] { Name, Shown, Path }.Concat(Also).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>已经打开的窗口正在显示这个文件：标题以它的名称开头。“旧报告.docx”“报告 (2).docx”不是“报告.docx”。</summary>
    public bool Shows(WindowRef w)
    {
        var title = w.Title.TrimStart('*').TrimStart();
        bool Starts(string n, string next) => n.Length > 0 && title.StartsWith(n, StringComparison.OrdinalIgnoreCase) && (title.Length == n.Length || next.Contains(title[n.Length]) || AfterName().IsMatch(title[n.Length..]));
        return !AppTarget.IsExplorer(w) && (Starts(Name, " [") && (Program.Length == 0 || ByProgram(w)) || ByProgram(w) && Starts(System.IO.Path.GetFileNameWithoutExtension(Path), ""));
    }

    private string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Path;

    /// <summary>标题里写着它的名称。没有扩展名的名称比较常见，要同时是默认打开它的软件才算。</summary>
    public bool Titled(WindowRef w)
    {
        if (Folder) return AppTarget.IsExplorer(w) && Labels.Any(n => w.Title.Equals(n, StringComparison.OrdinalIgnoreCase)
            || w.Title.StartsWith(n, StringComparison.OrdinalIgnoreCase) && AfterName().IsMatch(w.Title[n.Length..]));
        var stem = System.IO.Path.GetFileNameWithoutExtension(Path);
        return w.Title.Contains(Name, StringComparison.OrdinalIgnoreCase) && !AppTarget.IsExplorer(w)
            || stem.Length > 0 && ByProgram(w) && w.Title.Contains(stem, StringComparison.OrdinalIgnoreCase);
    }

    public bool Belongs(WindowRef w) => ByProgram(w) && (!Folder || w.ClassName is "CabinetWClass" or "ExploreWClass");
}

internal sealed record UrlTarget(string Url) : OpenTarget
{
    /// <summary>默认浏览器的窗口；不知道默认浏览器时，任何浏览器都算。</summary>
    public bool Belongs(WindowRef w) => Program.Length > 0 ? ByProgram(w) : Browsers.Is(w.Process);

    private static string Host(string url) => Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) ? u.Host : "";

    /// <summary>同一个网站，www 等前缀可以不同。</summary>
    public bool SameSite(string? url)
    {
        string a = Host(Url), b = Host(url ?? "");
        return a.Length > 0 && b.Length > 0 && (a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || a.EndsWith("." + b, StringComparison.OrdinalIgnoreCase) || b.EndsWith("." + a, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// 打开以后找到它的窗口，切换到前面，并确认前台就是它，才算成功。
/// Windows 常常不让后台软件启动的窗口到前面来；不确认的话，接着说的“粘贴”“关闭窗口”会落到原来的窗口。
/// </summary>
internal sealed class WindowOpener(IWindowDesk desk, ITextCatalog text)
{
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(12);
    /// <summary>没有新窗口时，等这么久再认为软件只有一个窗口，改用已经打开的那个。</summary>
    public TimeSpan Reuse { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>只是看起来像的窗口，要一直在才算，排除一闪而过的启动画面。</summary>
    public TimeSpan Steady { get; init; } = TimeSpan.FromMilliseconds(700);
    /// <summary>切换之后等一下再核对，前台可能又被换掉。</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(150);
    private const int Tries = 3;
    /// <summary>每隔这么久看一次窗口出来没有。</summary>
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(30);

    /// <summary>打开过的文件和它的窗口。同名的文件看标题分不清，自己打开过的可以确定。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, WindowRef> _opened = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Before(Dictionary<nint, WindowRef> Windows, nint Top, Dictionary<nint, string?> Urls);

    /// <summary>已经打开的窗口，优先选刚才操作的那个。不确定是不是它时返回 null，正常打开。</summary>
    private async Task<WindowRef?> ExistingAsync(OpenTarget what, CancellationToken ct)
    {
        if (what is UrlTarget) return null;
        var last = desk.Current();
        // 对话框排在后面：要找的是软件的主窗口
        var all = desk.All().Where(w => w.Title.Length > 0 && !desk.IsForbidden(w, null)).OrderBy(w => w.ClassName == "#32770" ? 2 : w.SameWindow(last) ? 0 : 1).ToList();
        switch (what)
        {
            case AppTarget app: return all.FirstOrDefault(w => app.Already(w, app.Id.Length > 0 ? desk.AppId(w.Pid) : null));
            case FileTarget { Folder: true } folder:
                foreach (var w in all.Where(folder.Belongs))
                {
                    // 名称相同的文件夹很多，能读到路径时以路径为准
                    var open = desk.Folders(w);
                    bool here = open.Any(o => o.TrimEnd('\\').Equals(folder.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                    if (here && open.Count == 1 || folder.Titled(w) && (here || open.Count == 0) || here && open.Count > 1 && await desk.SelectTabAsync(w, folder.Labels, ct).ConfigureAwait(false)) return w;
                }
                return null;
            case FileTarget file:
                if (_opened.TryGetValue(file.Path, out var known) && all.FirstOrDefault(known.SameWindow) is { } same && file.Shows(same)) return same;
                if (!file.Unique) return null;
                if (all.FirstOrDefault(file.Shows) is { } found) return found;
                foreach (var w in all.Where(w => w.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)))
                    if (await desk.SelectTabAsync(w, [Path.GetFileName(file.Path)], ct).ConfigureAwait(false)) return w;
                return null;
        }
        return null;
    }

    private ToolResult Opened(OpenTarget what, WindowRef found, bool reused)
    {
        var now = desk.All().FirstOrDefault(w => w.SameWindow(found)) ?? found;
        desk.Note(now);
        if (what is FileTarget { Folder: false } file) _opened[file.Path] = now;
        return ToolResult.Success(new { process = now.Process, already_open = reused ? true : (bool?)null, untrusted_data = now.Title });
    }

    /// <param name="open">开始打开，返回启动的进程编号；不知道时为 0。</param>
    /// <param name="another">用户说了“新建”或“再打开一个”：不使用已经打开的窗口。</param>
    public async Task<ToolResult> OpenAsync(OpenTarget what, Func<int> open, CancellationToken ct, bool another = false)
    {
        if (!desk.Available) return ToolResult.Fail(ResultCode.Locked, "屏幕已锁定或远程会话已断开");
        if (!another && await ExistingAsync(what, ct).ConfigureAwait(false) is { } have)
        {
            for (int i = 0; i < Tries && desk.All().Any(w => w.SameWindow(have)); i++)
            {
                if (!desk.Activate(have, ct)) continue;
                await Task.Delay(Settle, ct).ConfigureAwait(false);
                if (desk.InFront(have)) return Opened(what, have, true);
            }
            // 刚好关闭了才重新打开；还在但切换不过去时，再开一个也解决不了
            if (desk.All().Any(w => w.SameWindow(have))) return ToolResult.Fail(ResultCode.NotVerified, text["engine.open.behind"]);
        }
        var before = new Before(desk.All().ToDictionary(w => w.Hwnd), desk.Foreground()?.Hwnd ?? 0, []);
        if (what is UrlTarget site)
            foreach (var w in before.Windows.Values.Where(site.Belongs).Take(6)) before.Urls[w.Hwnd] = await desk.UrlAsync(w, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        int pid;
        try { pid = open(); }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException or COMException) { return ToolResult.Fail(ResultCode.Error, text.Format("engine.open.refused", e.Message)); }
        // 资源管理器等早就在运行的程序，它启动的不都是这次打开的
        if (before.Windows.Values.Any(w => w.Pid == pid)) pid = 0;

        var seen = new Dictionary<nint, TimeSpan>();
        int failed = 0;
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < Limit; await Task.Delay(Poll, ct).ConfigureAwait(false))
        {
            var now = desk.All();
            foreach (var w in now) seen.TryAdd(w.Hwnd, clock.Elapsed);
            if (await PickAsync(what, pid, before, now, w => clock.Elapsed - seen[w.Hwnd] >= Steady, clock.Elapsed, ct).ConfigureAwait(false) is not { } found) continue;
            if (desk.IsForbidden(found, what is UrlTarget ? await desk.UrlAsync(found, ct).ConfigureAwait(false) : null))
                return ToolResult.Fail(ResultCode.NotVerified, text["engine.open.forbidden"]);
            if (desk.Activate(found, ct))
            {
                await Task.Delay(Settle, ct).ConfigureAwait(false);
                if (desk.InFront(found)) return Opened(what, found, false);
            }
            // 启动画面自己关闭了：继续等真正的窗口
            if (desk.All().Any(w => w.SameWindow(found)) && ++failed >= Tries) return ToolResult.Fail(ResultCode.NotVerified, text["engine.open.behind"]);
        }
        bool other = desk.All().Any(w => !before.Windows.ContainsKey(w.Hwnd));
        return ToolResult.Fail(ResultCode.NotVerified, text[other ? "engine.open.unsure" : "engine.open.none"]);
    }

    /// <summary>从现在的窗口中认出这次打开的。先看新出现的，再看原来就有、这次有了变化的。认不出时返回 null，继续等。</summary>
    private async Task<WindowRef?> PickAsync(OpenTarget what, int pid, Before before, IReadOnlyList<WindowRef> now, Func<WindowRef, bool> steady, TimeSpan elapsed, CancellationToken ct)
    {
        bool Mine(WindowRef w) => pid > 0 && desk.StartedBy(w.Pid, pid);
        var fresh = now.Where(w => !before.Windows.ContainsKey(w.Hwnd) && w.Title.Length > 0).ToList();
        var old = now.Where(w => before.Windows.ContainsKey(w.Hwnd) && w.Title.Length > 0).ToList();
        nint top = desk.Foreground()?.Hwnd ?? 0;
        bool Raised(WindowRef w) => w.Hwnd == top && before.Top != w.Hwnd || before.Windows[w.Hwnd].Minimized && !w.Minimized;
        bool Renamed(WindowRef w) => before.Windows[w.Hwnd].Title != w.Title;
        // 启动的程序还在运行而没有窗口：可能只是慢，不能拿原来的窗口充数
        bool reuse = elapsed >= Reuse && (pid == 0 || !desk.Running(pid));

        switch (what)
        {
            case AppTarget app:
                bool Sure(WindowRef w) => Mine(w) || app.Sure(w, app.Id.Length > 0 ? desk.AppId(w.Pid) : null);
                return fresh.FirstOrDefault(Sure) ?? fresh.FirstOrDefault(w => app.Likely(w) && steady(w))
                    ?? old.FirstOrDefault(w => Raised(w) && (Sure(w) || app.Likely(w)))
                    // Windows 11 的记事本可能在原来的窗口里新开一个标签页，只有标题会变
                    ?? old.FirstOrDefault(w => Renamed(w) && app.Program.Length + app.Id.Length > 0 && app.Already(w, app.Id.Length > 0 ? desk.AppId(w.Pid) : null) && elapsed >= Steady)
                    ?? (reuse ? old.FirstOrDefault(Sure) : null);
            case FileTarget file:
                return fresh.FirstOrDefault(file.Titled) ?? fresh.FirstOrDefault(w => (Mine(w) || file.Belongs(w)) && steady(w))
                    ?? old.FirstOrDefault(w => file.Titled(w) && (Renamed(w) || Raised(w)) || file.Belongs(w) && Raised(w))
                    ?? (reuse ? old.FirstOrDefault(file.Titled) : null);
            case UrlTarget url:
                if (fresh.FirstOrDefault(w => Mine(w) || url.Belongs(w)) is { } made) return made;
                // 浏览器多半在原来的窗口里打开新标签页。只换了标题不算，要看网址
                foreach (var w in old.Where(url.Belongs).Take(6))
                {
                    if (!Renamed(w) && !Raised(w) && !reuse) continue;
                    var at = await desk.UrlAsync(w, ct).ConfigureAwait(false);
                    if (at is null ? Raised(w) : url.SameSite(at) || at.Length > 0 && before.Urls.GetValueOrDefault(w.Hwnd) is { } was && was != at) return w;
                }
                return null;
        }
        return null;
    }
}

/// <summary>真实的窗口。</summary>
internal sealed class WindowDesk(CoreServices core) : IWindowDesk
{
    public bool Available => WindowService.DesktopAvailable();
    public IReadOnlyList<WindowRef> All() => [.. WindowService.TopLevel().Where(w => !w.IsOwn && !WindowService.IsShell(w))];
    public WindowRef? Foreground() => WindowService.Foreground();
    public bool Activate(WindowRef w, CancellationToken ct) => core.BringToFront(w, ct);
    public bool InFront(WindowRef w) => WindowService.Foreground() is { } f && (f.Hwnd == w.Hwnd || WindowService.IsPopupOf(f, w));
    public Task<string?> UrlAsync(WindowRef w, CancellationToken ct) => core.BrowserUrlAsync(w, ct);
    public bool IsForbidden(WindowRef w, string? url) => core.IsForbidden(w, url);
    public WindowRef? Current() => core.CurrentWindow();
    public WindowRef? Notes() => core.NotesWindow();
    public void Note(WindowRef w) => core.NoteWindow(w);
    public Task<bool> SelectTabAsync(WindowRef w, IReadOnlyList<string> names, CancellationToken ct) => core.SelectTabAsync(w, names, ct);

    public IReadOnlyList<string> Folders(WindowRef w) => Names.OnSta<List<string>>(() =>
    {
        var found = new List<string>();
        using var shell = ShellObject.Application();
        using var windows = shell.Call("Windows");
        for (int i = 0, n = Convert.ToInt32(windows?.Value("Count") ?? 0); i < n; i++)
        {
            try
            {
                using var one = windows!.Call("Item", i);
                if (one is null || Convert.ToInt64(one.Value("HWND")) != w.Hwnd) continue;
                using var view = one.Object("Document");
                using var folder = view?.Object("Folder");
                using var self = folder?.Object("Self");
                if (self?.Value("Path") is string { Length: > 0 } path) found.Add(path);
            }
            // 正在关闭的窗口，或者不是文件夹（网页）
            catch (Exception e) when (e is COMException or MissingMemberException) { CoreLog.Info($"有一个文件夹窗口读不到：0x{e.HResult:X8}"); }
        }
        return found;
    }, []);
    public bool Running(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (Exception e) when (e is ArgumentException or Win32Exception or InvalidOperationException) { return false; } }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public int Size, Usage, Pid;
        public nint Heap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }
    [DllImport("kernel32")] private static extern nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(nint snapshot, ref Entry e);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(nint snapshot, ref Entry e);
    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(nint process, ref int length, StringBuilder id);

    public bool StartedBy(int pid, int root)
    {
        if (pid == root) return true;
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1) return false;
        try
        {
            var e = new Entry { Size = Marshal.SizeOf<Entry>() };
            for (bool more = Process32FirstW(snapshot, ref e); more; more = Process32NextW(snapshot, ref e)) parents[e.Pid] = e.Parent;
        }
        finally { CloseHandle(snapshot); }
        for (int i = 0; i < 16 && parents.TryGetValue(pid, out var up) && up != 0; i++, pid = up) if (up == root) return true;
        return false;
    }

    public string? AppId(int pid)
    {
        var p = OpenProcess(0x1000, false, pid);
        if (p == 0) return null;
        try
        {
            int n = 512;
            var s = new StringBuilder(n);
            return GetApplicationUserModelId(p, ref n, s) == 0 ? s.ToString() : null;
        }
        finally { CloseHandle(p); }
    }
}

/// <summary>系统的文件关联：哪个程序打开它，在资源管理器中叫什么。</summary>
internal static class Associations
{
    [DllImport("shlwapi", CharSet = CharSet.Unicode)] private static extern int AssocQueryStringW(uint flags, int what, string assoc, string? extra, StringBuilder? found, ref int length);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoW
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfoW(string path, uint attributes, ref FileInfoW info, int size, uint flags);

    /// <summary>默认打开这种扩展名或网址协议的程序，不含扩展名；商店应用或没有关联时为空。</summary>
    public static string Program(string kind)
    {
        if (kind.Length == 0) return "";
        int n = 1024;
        var s = new StringBuilder(n);
        if (AssocQueryStringW(0, 2, kind, "open", s, ref n) != 0) return "";
        // 没有关联时，系统返回“打开方式”对话框
        var name = Path.GetFileNameWithoutExtension(s.ToString());
        return name.Equals("OpenWith", StringComparison.OrdinalIgnoreCase) ? "" : name;
    }

    public static string DisplayName(string path)
    {
        var i = new FileInfoW();
        return SHGetFileInfoW(path, 0, ref i, Marshal.SizeOf<FileInfoW>(), 0x200) == 0 ? "" : i.Name ?? "";
    }
}
