using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SubtitleDisplay;
using SubtitleDisplay.Captions;

/// <summary>
/// The real desktop subtitle window on the real desktop: raises and lowers the number of rows while subtitles are shown and
/// looks at the screen all the time. The rows must stay where they are. Usage: overlay-grow
/// Exit code 2: the screen cannot be read in this session, nothing was checked. The unit checks cover the window size only.
/// </summary>
internal static class OverlayGrow
{
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, uint op);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref Header info, uint use, out IntPtr bits, IntPtr section, uint offset);
    [StructLayout(LayoutKind.Sequential)]
    struct Header { public int Size, Width, Height; public short Planes, Bits; public int Compression, Image, X, Y, Used, Important; }

    /// <summary>The window must keep its place and size, whatever the number of rows. Works without a display.</summary>
    public static bool Steady(double font, double bottom, out string seen)
    {
        var s = new AppSettings { MaxLines = 1, FontSizePercent = font, PosBottom = bottom };
        var window = new OverlayWindow(s);
        var handle = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        var rects = new List<string>();
        var screen = OverlayWindow.FindScreen("").Bounds;
        bool inside = true;
        foreach (int lines in new[] { 1, 2, 3, 4, 2 })
        {
            s.MaxLines = lines; window.ApplySettings();
            NativeMethods.GetWindowRect(handle, out var r);
            rects.Add($"{r.Left},{r.Top},{r.Right},{r.Bottom}");
            inside &= r.Top >= screen.Top && r.Bottom <= screen.Bottom;
        }
        window.ShouldBeVisible = false; window.Close();
        seen = string.Join(" ", rects.Distinct());
        return inside && rects.Distinct().Count() == 1;
    }

    static bool blind;
    public static int Run() { int result = Look(); return blind ? 2 : result; }
    static int Look() => Pump.Run(async () =>
    {
        // A background colour that nothing else on the desktop has. The column looked at is in the middle of the rows.
        var s = new AppSettings { BackgroundColor = "#FE01FD", BackgroundOpacity = 100, TextColor = "#FE01FD", TranslationColor = "#FE01FD", MaxLines = 2 };
        var window = new OverlayWindow(s);
        CaptionStream en = new() { Wrap = window.WrapEnglish }, tr = new() { Wrap = window.WrapTranslation };
        window.LayoutChanged += (_, _) => { en.Invalidate(); tr.Invalidate(); };
        window.Show(); window.ApplySettings();
        string text = string.Join(" ", Enumerable.Repeat("The rows of this caption stay where they are.", 12));
        string cn = string.Concat(Enumerable.Repeat("这一段字幕应当留在原来的位置。", 16));
        void Draw()
        {
            en.MaxLines = tr.MaxLines = s.MaxLines;
            en.Tick(new(text, 1, 0, double.MaxValue), Clock.Now); tr.Tick(new(cn, 1, 0, double.MaxValue), Clock.Now);
            window.Render(en.VisibleLines, true, tr.VisibleLines, false, false);
        }
        for (int i = 0; i < 40; i++) { Draw(); await Task.Delay(25); }

        var screen = OverlayWindow.FindScreen("").Bounds;
        var looks = new List<(double At, int Top, int Bottom, int Rows)>();
        bool stop = false;
        var eye = new Thread(() =>
        {
            IntPtr dc = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(dc);
            var info = new Header { Size = 40, Width = 1, Height = -screen.Height, Planes = 1, Bits = 32 };
            IntPtr bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0), old = SelectObject(memory, bitmap);
            var column = new int[screen.Height];
            while (!Volatile.Read(ref stop))
            {
                BitBlt(memory, 0, 0, 1, screen.Height, dc, screen.X + screen.Width / 2, screen.Y, 0x00CC0020);
                Marshal.Copy(bits, column, 0, column.Length);
                int top = -1, bottom = -1, rows = 0;
                for (int y = 0; y < column.Length; y++)
                    if ((column[y] & 0xFFFFFF) == 0xFE01FD) { if (top < 0) top = y; bottom = y; rows++; }
                lock (looks) looks.Add((Clock.Now, top, bottom, rows));
            }
            SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, dc);
        }) { IsBackground = true };
        eye.Start();
        await Task.Delay(200);
        bool ok = true;
        lock (looks) blind = looks[^1].Top < 0;
        if (blind) { Console.WriteLine("NOT CHECKED: this session has no screen that can be read"); Volatile.Write(ref stop, true); window.ShouldBeVisible = false; window.Close(); return false; }
        foreach (int lines in new[] { 3, 4, 2, 4, 1, 2, 3 })
        {
            (double At, int Top, int Bottom, int Rows) before;
            lock (looks) { before = looks[^1]; looks.Clear(); }
            s.MaxLines = lines; window.ApplySettings();                       // as MainWindow.OnSettingChanged
            await Task.Delay(25); Draw();
            for (int i = 0; i < 16; i++) { await Task.Delay(25); Draw(); }
            lock (looks)
            {
                // Rows that are taken away on purpose go at once and for good.
                int top = Math.Max(before.Top, looks[^1].Top);
                var wrong = looks.Where(l => l.Top < 0 || l.Top < before.Top - 1 || l.Bottom != before.Bottom || l.Top > top + 1).ToArray();
                bool good = before.Top >= 0 && wrong.Length == 0;
                ok &= good;
                Console.WriteLine($"{(good ? "PASS" : "FAIL")} rows={lines} top={before.Top}->{looks[^1].Top} bottom={before.Bottom} looks={looks.Count} wrong={wrong.Length} {string.Join(" ", wrong.Take(4).Select(w => $"{w.Top}-{w.Bottom}/{w.Rows}"))}");
            }
        }
        Volatile.Write(ref stop, true); eye.Join(1000);
        window.ShouldBeVisible = false; window.Close();
        return ok;
    });
}
