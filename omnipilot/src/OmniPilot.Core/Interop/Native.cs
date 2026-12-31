using System.Runtime.InteropServices;
using System.Text;

namespace OmniPilot.Core.Interop;

internal static unsafe class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public INPUTUNION u; }

    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_MOVE = 1, MOUSEEVENTF_LEFTDOWN = 2, MOUSEEVENTF_LEFTUP = 4, MOUSEEVENTF_RIGHTDOWN = 8,
        MOUSEEVENTF_RIGHTUP = 0x10, MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_HWHEEL = 0x1000,
        MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4;

    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT* inputs, int size);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern uint GetMessagePos();
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32.dll")] public static extern nint GetMessageExtraInfo();
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();

    // 窗口
    public delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, nint lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(nint parent, EnumWindowsProc cb, nint lParam);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint h, uint cmd);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint h, uint flags);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(nint h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] public static extern nint SendMessageTimeoutW(nint h, uint msg, nint w, nint l, uint flags, uint ms, out nint result);
    public const uint WM_NULL = 0, WM_GETTEXTLENGTH = 0xE, SMTO_ABORTIFHUNG = 2;
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern nint GetWindowLongPtrW(nint h, int index);
    [DllImport("user32.dll")] public static extern nint SetWindowLongPtrW(nint h, int index, nint v);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint h, int attr, void* v, int size);
    public const uint GA_ROOT = 2, GW_OWNER = 4;
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;

    // 显示器
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    public delegate bool MonitorEnumProc(nint mon, nint dc, nint rect, nint data);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc cb, nint data);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfoW(nint mon, ref MONITORINFO mi);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint mon, int type, out uint x, out uint y);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint ctx);
    [DllImport("user32.dll")] public static extern nint SetThreadDpiAwarenessContext(nint ctx);
    public const nint PerMonitorV2 = -4;

    // 钩子和消息循环
    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; }
    public delegate nint HookProc(int code, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWindowsHookExW(int id, HookProc cb, nint mod, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(nint h);
    [DllImport("user32.dll")] public static extern nint CallNextHookEx(nint h, int code, nint w, nint l);
    [DllImport("user32.dll")] public static extern int GetMessageW(out MSG m, nint h, uint min, uint max);
    [DllImport("user32.dll")] public static extern nint DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] public static extern bool PostThreadMessageW(uint thread, uint msg, nint w, nint l);
    [DllImport("user32.dll")] public static extern nuint SetTimer(nint h, nuint id, uint ms, nint proc);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string? name);
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    public const uint WM_QUIT = 0x12, WM_TIMER = 0x113, WM_CLOSE = 0x10;

    // 截图
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [DllImport("user32.dll")] public static extern nint GetDC(nint h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint h, nint dc);
    [DllImport("user32.dll")] public static extern nint GetWindowDC(nint h);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(nint h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool GetMenuBarInfo(nint h, int obj, int item, ref MENUBARINFO i);
    [StructLayout(LayoutKind.Sequential)] public struct MENUBARINFO { public int cbSize; public RECT rcBar; public nint hMenu, hwndMenu; public int flags; }
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] public static extern nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER bi, uint usage, out nint bits, nint sec, uint off);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern bool BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint rop);
    public const uint SRCCOPY = 0xCC0020, CAPTUREBLT = 0x40000000;
    [DllImport("user32.dll")] public static extern bool PrintWindow(nint h, nint dc, uint flags);
    [DllImport("user32.dll")] public static extern bool RedrawWindow(nint h, nint rect, nint region, uint flags);
    [DllImport("user32.dll")] public static extern bool GetUpdateRect(nint h, nint rect, bool erase);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(nint h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint h);
    public const uint PW_RENDERFULLCONTENT = 2;

    // 会话和进程
    [DllImport("user32.dll", SetLastError = true)] public static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(nint d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformationW(nint o, int index, StringBuilder s, int len, out int need);
    [DllImport("kernel32.dll")] public static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageNameW(nint p, uint flags, StringBuilder s, ref int size);
    [DllImport("kernel32.dll")] public static extern bool GetProcessTimes(nint p, out long create, out long exit, out long kernel, out long user);
    [DllImport("advapi32.dll")] public static extern bool OpenProcessToken(nint p, uint access, out nint token);
    [DllImport("advapi32.dll")] public static extern bool GetTokenInformation(nint token, int cls, void* buf, int len, out int need);
    [DllImport("advapi32.dll")] public static extern byte* GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] public static extern uint* GetSidSubAuthority(nint sid, uint i);

    public static string Text(nint h)
    {
        var s = new StringBuilder(512);
        GetWindowTextW(h, s, s.Capacity);
        return s.ToString();
    }

    public static string Class(nint h)
    {
        var s = new StringBuilder(256);
        GetClassNameW(h, s, s.Capacity);
        return s.ToString();
    }

    /// <summary>进程的完整性级别；读不到时返回 null。</summary>
    public static uint? Integrity(nint process)
    {
        if (!OpenProcessToken(process, 0x8, out var token)) return null;
        try
        {
            var buf = stackalloc byte[256];
            if (!GetTokenInformation(token, 25, buf, 256, out _)) return null;
            var sid = *(nint*)buf;
            return *GetSidSubAuthority(sid, (uint)(*GetSidSubAuthorityCount(sid) - 1));
        }
        finally { CloseHandle(token); }
    }
}
