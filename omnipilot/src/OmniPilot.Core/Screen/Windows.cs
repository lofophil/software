using System.Text;
using OmniPilot.Core.Interop;

namespace OmniPilot.Core.Screen;

/// <summary>一个顶层窗口在某一时刻的信息。</summary>
public sealed record WindowRef(nint Hwnd, int Pid, long ProcessStart, string Process, string Title, string ClassName,
    PixelRect Bounds, bool Minimized)
{
    public bool IsOwn => Pid == Environment.ProcessId;
    /// <summary>句柄可能被系统重新使用，所以同时比较进程号和进程启动时间。</summary>
    public bool SameWindow(WindowRef? o) => o is not null && o.Hwnd == Hwnd && o.Pid == Pid && o.ProcessStart == ProcessStart;
}

public static class WindowService
{
    private static readonly HashSet<string> ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    /// <summary>可见的顶层窗口，从最上层到最下层。</summary>
    public static List<WindowRef> TopLevel()
    {
        Dpi.EnsureThread();
        var handles = new List<nint>();
        Native.EnumWindows((h, _) => { if (IsShown(h)) handles.Add(h); return true; }, 0);
        return handles.Select(Get).OfType<WindowRef>().ToList();
    }

    public static bool IsShell(WindowRef w) => ShellClasses.Contains(w.ClassName);

    private static unsafe bool IsShown(nint h)
    {
        if (!Native.IsWindowVisible(h)) return false;
        int cloaked = 0;
        Native.DwmGetWindowAttribute(h, 14, &cloaked, 4);
        return cloaked == 0;
    }

    public static unsafe WindowRef? Get(nint h)
    {
        if (h == 0 || !Native.IsWindow(h)) return null;
        Dpi.EnsureThread();
        Native.GetWindowThreadProcessId(h, out var pid);
        var cls = Native.Class(h);
        // 商店应用的窗口属于 ApplicationFrameHost，要找到真正的程序
        if (cls == "ApplicationFrameWindow")
        {
            uint real = pid;
            Native.EnumChildWindows(h, (c, _) =>
            {
                Native.GetWindowThreadProcessId(c, out var p);
                if (p == pid) return true;
                real = p;
                return false;
            }, 0);
            pid = real;
        }
        Native.RECT r;
        if (Native.DwmGetWindowAttribute(h, 9, &r, sizeof(Native.RECT)) != 0) Native.GetWindowRect(h, out r);
        var (name, start) = ProcessInfo(pid);
        return new(h, (int)pid, start, name, Native.Text(h), cls, PixelRect.From(r), Native.IsIconic(h));
    }

    public static WindowRef? Foreground() => Get(Root(Native.GetForegroundWindow()));

    public static nint Root(nint h) => h == 0 ? 0 : Native.GetAncestor(h, Native.GA_ROOT);

    public static WindowRef? AtPoint(PixelPoint p)
    {
        Dpi.EnsureThread();
        return Get(Root(Native.WindowFromPoint(new Native.POINT { X = p.X, Y = p.Y })));
    }

    /// <summary>用户正在用的窗口：最上层的、不属于本软件的普通窗口。</summary>
    public static WindowRef? UserWindow()
    {
        var fg = Foreground();
        if (fg is { IsOwn: false } && !IsShell(fg)) return fg;
        return TopLevel().FirstOrDefault(w => !w.IsOwn && !w.Minimized && !IsShell(w) && w.Title.Length > 0
            && (Native.GetWindowLongPtrW(w.Hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) == 0);
    }

    /// <summary>窗口还开着，并且看得见。关闭后仍留着隐藏窗口的软件，也算已经关闭。</summary>
    public static bool IsOpen(WindowRef w) => IsShown(w.Hwnd) && Get(w.Hwnd) is { } now && now.SameWindow(w);

    /// <summary>按标题或程序名查找窗口，先整个相同，再部分相同。有几个同样符合时，先选 prefer。</summary>
    public static WindowRef? Find(string query, WindowRef? prefer = null)
    {
        var all = TopLevel().Where(w => !w.IsOwn && w.Title.Length > 0).OrderBy(w => w.SameWindow(prefer) ? 0 : 1).ToList();
        bool Eq(string a) => a.Equals(query, StringComparison.OrdinalIgnoreCase);
        return all.FirstOrDefault(w => Eq(w.Title)) ?? all.FirstOrDefault(w => Eq(w.Process))
            ?? all.FirstOrDefault(w => w.Title.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>目标窗口的菜单、下拉列表和对话框。</summary>
    public static List<WindowRef> Popups(WindowRef w) =>
        TopLevel().Where(o => o.Hwnd != w.Hwnd && !o.Bounds.IsEmpty && IsPopupOf(o, w)).ToList();

    public static bool IsPopupOf(WindowRef o, WindowRef w)
    {
        if (o.Pid != w.Pid) return false;
        if (o.ClassName is "#32768" or "ComboLBox") return true;
        for (nint owner = Native.GetWindow(o.Hwnd, Native.GW_OWNER), i = 0; owner != 0 && i < 8; owner = Native.GetWindow(owner, Native.GW_OWNER), i++)
            if (owner == w.Hwnd) return true;
        return false;
    }

    /// <summary>对方权限高于本软件（管理员窗口）时，系统会丢弃我们的输入。</summary>
    public static bool IsElevatedAbove(WindowRef w)
    {
        var p = Native.OpenProcess(0x1000, false, (uint)w.Pid);
        if (p == 0) return true;
        try
        {
            var mine = Native.Integrity(Native.GetCurrentProcess()) ?? 0;
            // 能打开进程但读不到令牌，说明权限更高
            return Native.Integrity(p) is not { } other || other > mine;
        }
        finally { Native.CloseHandle(p); }
    }

    private static (string Name, long Start) ProcessInfo(uint pid)
    {
        var p = Native.OpenProcess(0x1000, false, pid);
        if (p == 0) return ("", 0);
        try
        {
            var sb = new StringBuilder(1024);
            int n = sb.Capacity;
            var name = Native.QueryFullProcessImageNameW(p, 0, sb, ref n) ? Path.GetFileNameWithoutExtension(sb.ToString()) : "";
            return (name, Native.GetProcessTimes(p, out var start, out _, out _, out _) ? start : 0);
        }
        finally { Native.CloseHandle(p); }
    }

    /// <summary>锁屏、授权提示或远程会话断开时，普通桌面不能操作。</summary>
    public static bool DesktopAvailable()
    {
        var d = Native.OpenInputDesktop(0, false, 0x1);
        if (d == 0) return false;
        try
        {
            var s = new StringBuilder(64);
            return Native.GetUserObjectInformationW(d, 2, s, 128, out _) && s.ToString() == "Default"
                && Native.GetCursorPos(out _);
        }
        finally { Native.CloseDesktop(d); }
    }

    public static void Show(WindowRef w, string how) => Native.ShowWindow(w.Hwnd, how switch
    {
        "minimize" => 6, "maximize" => 3, "restore" => 9, _ => throw new ArgumentException(how),
    });

    /// <summary>只请求关闭，由目标软件自己提示保存。</summary>
    public static void RequestClose(WindowRef w) => Native.PostMessageW(w.Hwnd, Native.WM_CLOSE, 0, 0);

    public static unsafe void Move(WindowRef w, PixelRect to)
    {
        Dpi.EnsureThread();
        if (Native.IsZoomed(w.Hwnd) || Native.IsIconic(w.Hwnd)) Native.ShowWindow(w.Hwnd, 9);
        // 窗口外有一圈看不见的边框，按差值补上，让看得见的部分落在指定位置
        Native.RECT vis;
        Native.GetWindowRect(w.Hwnd, out var full);
        if (Native.DwmGetWindowAttribute(w.Hwnd, 9, &vis, sizeof(Native.RECT)) != 0) vis = full;
        int l = vis.Left - full.Left, t = vis.Top - full.Top, r = full.Right - vis.Right, b = full.Bottom - vis.Bottom;
        for (int i = 0; i < 2; i++) // 跨到缩放不同的屏幕时，第一次移动后系统会改变大小
            Native.SetWindowPos(w.Hwnd, 0, to.X - l, to.Y - t, to.Width + l + r, to.Height + t + b, 0x14);
    }
}
