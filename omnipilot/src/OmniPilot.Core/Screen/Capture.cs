using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OmniPilot.Core.Interop;

namespace OmniPilot.Core.Screen;

/// <summary>32 位 BGRA 图像，Region 是它在虚拟桌面上的位置。</summary>
public sealed class RawImage(PixelRect region, byte[] pixels)
{
    public PixelRect Region { get; } = region;
    public byte[] Pixels { get; } = pixels;
    public int Width => Region.Width;
    public int Height => Region.Height;

    public void FillBlack(PixelRect screenRect)
    {
        var r = screenRect.Intersect(Region);
        for (int y = r.Y - Region.Y; y < r.Bottom - Region.Y; y++)
        {
            var row = MemoryMarshal.Cast<byte, uint>(Pixels.AsSpan((y * Width + r.X - Region.X) * 4, r.Width * 4));
            row.Fill(0xFF000000);
        }
    }

    /// <summary>把另一张图中同一位置的内容复制过来。</summary>
    public void CopyFrom(RawImage from, PixelRect screenRect)
    {
        var r = screenRect.Intersect(Region).Intersect(from.Region);
        for (int y = r.Y; y < r.Bottom; y++)
            from.Pixels.AsSpan(((y - from.Region.Y) * from.Width + r.X - from.Region.X) * 4, r.Width * 4)
                .CopyTo(Pixels.AsSpan(((y - Region.Y) * Width + r.X - Region.X) * 4));
    }

    /// <summary>按同一比例缩小横竖两个方向（区域平均），坐标可以用 ScaleMap 准确换回。</summary>
    public (byte[] Bgra, int Width, int Height) Scaled(double scale)
    {
        if (scale >= 1) return (Pixels, Width, Height);
        int w = Math.Max(1, (int)(Width * scale)), h = Math.Max(1, (int)(Height * scale));
        var dst = new byte[w * h * 4];
        Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = 4 }, y =>
        {
            int y0 = (int)(y / scale), y1 = Math.Clamp((int)((y + 1) / scale), y0 + 1, Height);
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)(x / scale), x1 = Math.Clamp((int)((x + 1) / scale), x0 + 1, Width);
                int b = 0, g = 0, r = 0, n = (x1 - x0) * (y1 - y0);
                for (int sy = y0; sy < y1; sy++)
                    for (int i = (sy * Width + x0) * 4, e = i + (x1 - x0) * 4; i < e; i += 4) { b += Pixels[i]; g += Pixels[i + 1]; r += Pixels[i + 2]; }
                int d = (y * w + x) * 4;
                dst[d] = (byte)(b / n); dst[d + 1] = (byte)(g / n); dst[d + 2] = (byte)(r / n); dst[d + 3] = 255;
            }
        });
        return (dst, w, h);
    }

    public byte[] ToPng(double scale)
    {
        var (px, w, h) = Scaled(scale);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// 明显变化的像素数，不计算 ignore 区域。大小不同时视为全部变化。
    /// </summary>
    public int DiffCount(RawImage o, PixelRect ignore = default)
    {
        if (o.Region != Region) return Width * Height;
        int count = 0;
        for (int y = 0; y < Height; y++)
        {
            bool rowIgnored = y + Region.Y >= ignore.Y && y + Region.Y < ignore.Bottom;
            for (int x = 0; x < Width; x++)
            {
                if (rowIgnored && x + Region.X >= ignore.X && x + Region.X < ignore.Right) continue;
                int i = (y * Width + x) * 4;
                if (Math.Abs(Pixels[i] - o.Pixels[i]) > 24 || Math.Abs(Pixels[i + 1] - o.Pixels[i + 1]) > 24
                    || Math.Abs(Pixels[i + 2] - o.Pixels[i + 2]) > 24) count++;
            }
        }
        return count;
    }

    /// <summary>变化的部分是否比 width 像素宽。光标闪烁只有很窄的一条。位置或大小不同时算变了。</summary>
    public bool ChangedWider(RawImage o, int width)
    {
        if (o.Region != Region) return true;
        int left = int.MaxValue, right = -1, stride = Width * 4;
        for (int y = 0; y < Height; y++)
        {
            ReadOnlySpan<byte> a = Pixels.AsSpan(y * stride, stride), b = o.Pixels.AsSpan(y * stride, stride);
            if (a.SequenceEqual(b)) continue;
            for (int x = 0; x < Width; x++)
            {
                int i = x * 4;
                if (Math.Abs(a[i] - b[i]) <= 24 && Math.Abs(a[i + 1] - b[i + 1]) <= 24 && Math.Abs(a[i + 2] - b[i + 2]) <= 24) continue;
                (left, right) = (Math.Min(left, x), Math.Max(right, x));
                if (right - left >= width) return true;
            }
        }
        return false;
    }
}

public static class ScreenGrabber
{
    public static RawImage Grab(PixelRect region) => Draw(region, (dc, screen) =>
        Native.BitBlt(dc, 0, 0, region.Width, region.Height, screen, region.X, region.Y, Native.SRCCOPY | Native.CAPTUREBLT))
        ?? throw new InvalidOperationException("截图失败，可能已锁屏");

    /// <summary>
    /// 只取一个窗口自己的画面，被别的窗口挡住的部分也有。窗口没有响应、画不出来，
    /// 或由系统放大显示（位置对不上）时返回 null。刚输入或刚改变大小时，对方可能还没有画完：
    /// 请它重画，等到没有要画的部分，并且连续两次的画面相同才算完整。Complete 为 false 表示等不到。
    /// </summary>
    internal static async Task<(RawImage? Image, bool Complete)> GrabWindowAsync(WindowRef w, CancellationToken ct)
    {
        Native.RedrawWindow(w.Hwnd, 0, 0, 0x481); // INVALIDATE | ALLCHILDREN | FRAME，不等待
        RawImage? last = null;
        for (long end = Environment.TickCount64 + DrawWithin; ;)
        {
            await Task.Delay(40, ct).ConfigureAwait(false);
            bool drawn = Drawn(w.Hwnd);
            bool late = Environment.TickCount64 >= end;
            if (!drawn && !late) { last = null; continue; }
            if (await OnceAsync(w, ct).ConfigureAwait(false) is not { } now) return (null, false);
            // 画的过程中取到的两张会不同；光标闪烁和小动画不算
            bool same = drawn && last is not null && now.DiffCount(last) <= now.Width * now.Height / 2000;
            if (same) return (now, true);
            if (late) { Store.CoreLog.Warn("窗口一直没有画完，取到的画面可能不完整"); return (now, false); }
            last = now;
        }
    }

    /// <summary>最多等对方画多久（毫秒）。</summary>
    private const int DrawWithin = 1500;

    /// <summary>窗口和它的子窗口都没有等着重画的部分，并且能处理消息。</summary>
    private static bool Drawn(nint h)
    {
        if (Native.SendMessageTimeoutW(h, 0, 0, 0, 2, 300, out _) == 0) return false; // WM_NULL；对方正忙
        bool pending = Native.GetUpdateRect(h, 0, false);
        if (!pending) Native.EnumChildWindows(h, (c, _) => !(pending = Native.IsWindowVisible(c) && Native.GetUpdateRect(c, 0, false)), 0);
        return !pending;
    }

    private static async Task<RawImage?> OnceAsync(WindowRef w, CancellationToken ct)
    {
        RawImage? One()
        {
            Dpi.EnsureThread();
            if (Native.IsHungAppWindow(w.Hwnd) || !Native.GetWindowRect(w.Hwnd, out var full)) return null;
            var region = PixelRect.From(full);
            if (region.IsEmpty || Math.Abs(Native.GetDpiForWindow(w.Hwnd) / 96.0 - VirtualDesktop.Current().MonitorOf(w.Bounds.Center).Scale) > 0.01) return null;
            var own = Draw(region, (dc, _) =>
            {
                nint from = Native.GetWindowDC(w.Hwnd);
                if (from == 0) return false;
                try { return Native.BitBlt(dc, 0, 0, region.Width, region.Height, from, 0, 0, Native.SRCCOPY); }
                finally { Native.ReleaseDC(w.Hwnd, from); }
            });
            var printed = Draw(region, (dc, _) => Native.PrintWindow(w.Hwnd, dc, Native.PW_RENDERFULLCONTENT));
            return printed is null || own is null ? printed : Fill(printed, own, Inside(w.Hwnd));
        }
        // 对方忙的时候，系统会一直等它画完
        try { return await Task.Run(One, ct).WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException) { Store.CoreLog.Warn("取不到窗口自己的画面：" + e.Message); return null; }
    }

    /// <summary>窗口的内容和菜单栏，不含标题栏和边框。</summary>
    private static PixelRect Inside(nint h)
    {
        var at = new Native.POINT();
        if (!Native.GetClientRect(h, out var c) || !Native.ClientToScreen(h, ref at)) return default;
        var r = new PixelRect(at.X, at.Y, c.Right, c.Bottom);
        var menu = new Native.MENUBARINFO { cbSize = Marshal.SizeOf<Native.MENUBARINFO>() };
        if (!Native.GetMenuBarInfo(h, -3, 0, ref menu)) return r; // OBJID_MENU
        var bar = PixelRect.From(menu.rcBar);
        return bar.IsEmpty || bar.Bottom > r.Y ? r : new(r.X, bar.Y, r.Width, r.Bottom - bar.Y);
    }

    /// <summary>
    /// PrintWindow 会让被挡住的窗口重画一遍，常常在画完之前就取走，例如记事本的状态栏只有白底。这时用窗口自己的缓冲区补上。
    /// 由显卡绘制的窗口（浏览器等）缓冲区是空的或旧的，不能用：只有两张大部分相同，并且不同的地方 PrintWindow 几乎只有一种颜色、
    /// 比缓冲区更单调时，才认为是没有画完。
    /// </summary>
    internal static RawImage Fill(RawImage printed, RawImage own, PixelRect inside)
    {
        int x0 = Math.Max(0, inside.X - printed.Region.X), y0 = Math.Max(0, inside.Y - printed.Region.Y);
        int x1 = Math.Min(printed.Width, inside.Right - printed.Region.X), y1 = Math.Min(printed.Height, inside.Bottom - printed.Region.Y);
        if (inside.IsEmpty || x1 <= x0 || y1 <= y0 || own.Region != printed.Region) return printed;
        Dictionary<int, int> a = [], b = [];
        int all = 0, off = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0 + y % 2; x < x1; x += 2, all++)
            {
                int i = (y * printed.Width + x) * 4;
                int p = BitConverter.ToInt32(printed.Pixels, i) & 0xFFFFFF, o = BitConverter.ToInt32(own.Pixels, i) & 0xFFFFFF;
                if (p == o) continue;
                off++;
                a[p] = a.GetValueOrDefault(p) + 1;
                b[o] = b.GetValueOrDefault(o) + 1;
            }
        if (off == 0 || off > all / 2) return printed;
        int flat = a.Values.Max();
        if (flat < off * 0.9 || flat <= b.Values.Max()) return printed;
        var px = (byte[])printed.Pixels.Clone();
        for (int y = y0; y < y1; y++) Buffer.BlockCopy(own.Pixels, (y * printed.Width + x0) * 4, px, (y * printed.Width + x0) * 4, (x1 - x0) * 4);
        return new(printed.Region, px);
    }

    private static unsafe RawImage? Draw(PixelRect region, Func<nint, nint, bool> paint)
    {
        Dpi.EnsureThread();
        if (region.IsEmpty) throw new ArgumentException("截图区域为空");
        nint screen = Native.GetDC(0), dc = Native.CreateCompatibleDC(screen), bmp = 0, old = 0;
        try
        {
            var bi = new Native.BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(Native.BITMAPINFOHEADER), biWidth = region.Width, biHeight = -region.Height, biPlanes = 1, biBitCount = 32,
            };
            bmp = Native.CreateDIBSection(dc, ref bi, 0, out var bits, 0, 0);
            if (bmp == 0) throw new InvalidOperationException("不能创建截图缓冲区");
            old = Native.SelectObject(dc, bmp);
            if (!paint(dc, screen)) return null;
            var px = new byte[region.Width * region.Height * 4];
            Marshal.Copy(bits, px, 0, px.Length);
            return new RawImage(region, px);
        }
        finally
        {
            if (old != 0) Native.SelectObject(dc, old);
            if (bmp != 0) Native.DeleteObject(bmp);
            Native.DeleteDC(dc);
            Native.ReleaseDC(0, screen);
        }
    }
}

public static class ScreenMask
{
    /// <summary>
    /// 算出需要涂黑的区域：禁止窗口看得见的部分。上面的窗口如果可能是半透明的，仍按看得见处理。
    /// zOrder 从最上层到最下层。
    /// </summary>
    public static List<PixelRect> Regions(IReadOnlyList<WindowRef> zOrder, PixelRect region, Func<WindowRef, bool> mustHide,
        Func<WindowRef, bool> isOpaque)
    {
        var result = new List<PixelRect>();
        for (int i = 0; i < zOrder.Count; i++)
        {
            if (zOrder[i].Minimized || !mustHide(zOrder[i])) continue;
            var visible = new List<PixelRect> { zOrder[i].Bounds.Intersect(region) };
            for (int j = 0; j < i && visible.Count > 0; j++)
            {
                var top = zOrder[j];
                if (top.Minimized || mustHide(top) || !isOpaque(top)) continue;
                visible = visible.SelectMany(v => v.Subtract(top.Bounds)).ToList();
            }
            result.AddRange(visible.Where(v => !v.IsEmpty));
        }
        return result;
    }

    public static bool IsOpaque(WindowRef w) =>
        (Native.GetWindowLongPtrW(w.Hwnd, Native.GWL_EXSTYLE) & (Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT)) == 0;
}
