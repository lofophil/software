using OmniPilot.Core.Interop;

namespace OmniPilot.Core.Screen;

/// <summary>虚拟桌面物理像素，左侧和上方的屏幕坐标可以为负。</summary>
public readonly record struct PixelPoint(int X, int Y)
{
    public double DistanceTo(PixelPoint o) => Math.Sqrt(Math.Pow(X - o.X, 2) + Math.Pow(Y - o.Y, 2));
}

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public PixelPoint Center => new(X + Width / 2, Y + Height / 2);
    public bool Contains(PixelPoint p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;

    public PixelRect Intersect(PixelRect o)
    {
        int l = Math.Max(X, o.X), t = Math.Max(Y, o.Y), r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
        return r > l && b > t ? new(l, t, r - l, b - t) : default;
    }

    public PixelRect Union(PixelRect o)
    {
        if (IsEmpty) return o;
        if (o.IsEmpty) return this;
        int l = Math.Min(X, o.X), t = Math.Min(Y, o.Y);
        return new(l, t, Math.Max(Right, o.Right) - l, Math.Max(Bottom, o.Bottom) - t);
    }

    public PixelRect Inflate(int n) => new(X - n, Y - n, Width + 2 * n, Height + 2 * n);

    /// <summary>减去 o 后剩下的矩形，最多 4 块。</summary>
    public IEnumerable<PixelRect> Subtract(PixelRect o)
    {
        var i = Intersect(o);
        if (i.IsEmpty) { yield return this; yield break; }
        if (i.Y > Y) yield return new(X, Y, Width, i.Y - Y);
        if (i.Bottom < Bottom) yield return new(X, i.Bottom, Width, Bottom - i.Bottom);
        if (i.X > X) yield return new(X, i.Y, i.X - X, i.Height);
        if (i.Right < Right) yield return new(i.Right, i.Y, Right - i.Right, i.Height);
    }

    internal static PixelRect From(Native.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
}

/// <summary>截图坐标和屏幕坐标的换算。Scale = 截图像素 / 屏幕像素，横竖相同。</summary>
public sealed record ScaleMap(int OriginX, int OriginY, double Scale)
{
    public const int MaxSide = 1568;

    public static ScaleMap For(PixelRect region) =>
        new(region.X, region.Y, Math.Min(1.0, (double)MaxSide / Math.Max(region.Width, region.Height)));

    /// <summary>取截图像素中心对应的屏幕像素。</summary>
    public PixelPoint ToScreen(double x, double y) => new(
        OriginX + (int)Math.Floor((x + 0.5) / Scale),
        OriginY + (int)Math.Floor((y + 0.5) / Scale));

    public (double X, double Y) ToImage(PixelPoint p) =>
        ((p.X - OriginX + 0.5) * Scale - 0.5, (p.Y - OriginY + 0.5) * Scale - 0.5);
}

public sealed record MonitorArea(PixelRect Bounds, PixelRect Work, double Scale, bool Primary);

/// <summary>全部显示器。测试可以传入模拟的三屏布局。</summary>
public sealed class VirtualDesktop
{
    public IReadOnlyList<MonitorArea> Monitors { get; }
    public PixelRect Bounds { get; }

    public VirtualDesktop(IReadOnlyList<MonitorArea> monitors)
    {
        if (monitors.Count == 0) throw new ArgumentException("没有显示器");
        Monitors = monitors;
        Bounds = monitors.Aggregate(default(PixelRect), (a, m) => a.Union(m.Bounds));
    }

    /// <summary>点是否落在某块屏幕上；屏幕高低不齐时，外接矩形里会有不属于任何屏幕的空白。</summary>
    public bool OnScreen(PixelPoint p) => Monitors.Any(m => m.Bounds.Contains(p));

    public MonitorArea MonitorOf(PixelPoint p) =>
        Monitors.FirstOrDefault(m => m.Bounds.Contains(p)) ?? Monitors.FirstOrDefault(m => m.Primary) ?? Monitors[0];

    /// <summary>换算成 SendInput 的 0–65535 绝对坐标（配合 VIRTUALDESK）。取像素中间，避免舍入差一个像素。</summary>
    public (int X, int Y) ToAbsolute(PixelPoint p) => (
        (int)(((long)(p.X - Bounds.X) * 65536 + 32768) / Bounds.Width),
        (int)(((long)(p.Y - Bounds.Y) * 65536 + 32768) / Bounds.Height));

    /// <summary>系统把绝对坐标换回像素的方法，用于核对。</summary>
    public PixelPoint FromAbsolute(int ax, int ay) => new(
        Bounds.X + (int)((long)ax * Bounds.Width / 65536),
        Bounds.Y + (int)((long)ay * Bounds.Height / 65536));

    public static VirtualDesktop Current()
    {
        Dpi.EnsureThread();
        var list = new List<MonitorArea>();
        Native.EnumDisplayMonitors(0, 0, (mon, _, _, _) =>
        {
            var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
            if (Native.GetMonitorInfoW(mon, ref mi))
            {
                var scale = Native.GetDpiForMonitor(mon, 0, out var dx, out _) == 0 ? dx / 96.0 : 1.0;
                list.Add(new(PixelRect.From(mi.rcMonitor), PixelRect.From(mi.rcWork), scale, (mi.dwFlags & 1) != 0));
            }
            return true;
        }, 0);
        return new VirtualDesktop(list);
    }
}

public static class Dpi
{
    /// <summary>程序启动时最先调用。清单已声明 PerMonitorV2 时会失败，属于正常。</summary>
    public static void EnsureProcess() => Native.SetProcessDpiAwarenessContext(Native.PerMonitorV2);

    /// <summary>读写屏幕坐标的线程都要先调用，保证拿到物理像素。</summary>
    public static void EnsureThread() => Native.SetThreadDpiAwarenessContext(Native.PerMonitorV2);
}
