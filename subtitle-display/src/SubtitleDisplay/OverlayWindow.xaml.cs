using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SubtitleDisplay.Captions;
using Forms = System.Windows.Forms;

namespace SubtitleDisplay
{
    /// <summary>Transparent, click-through, always-on-top subtitle window placed on the chosen screen.</summary>
    public partial class OverlayWindow : Window
    {
        readonly AppSettings _s;
        IntPtr _hwnd;
        bool _editing;
        readonly DispatcherTimer _topmostTimer;

        Typeface _typeface = new("Microsoft YaHei UI");
        double _fontEn = 40, _fontTr = 40, _pixelsPerDip = 1, _textMaxWidth = 800;
        Brush _fillEn = Brushes.White, _fillTr = Brushes.White, _bg = Brushes.Black;
        Color _edgeColor = Colors.Black;

        List<string> _lastTop = new(), _lastBottom = new();
        bool _lastTopIsEnglish = true, _lastBottomIsEnglish = false, _lastPreview;

        /// <summary>Raised after the user dragged the subtitles (settings already updated).</summary>
        public event EventHandler? Moved;
        /// <summary>Raised when fonts / widths changed and captions must be re-wrapped.</summary>
        public event EventHandler? LayoutChanged;

        public OverlayWindow(AppSettings settings)
        {
            _s = settings;
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
            DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(ApplySettings), DispatcherPriority.Background);
            EditFrame.MouseLeftButtonDown += OnFrameMouseDown;
            _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _topmostTimer.Tick += (_, _) => KeepOnTop();
            _topmostTimer.Start();

            // whenever any program comes to the front (e.g. a PowerPoint slide show starts), put the subtitles back on top
            _winEventProc = OnForegroundChanged;
            _hook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _winEventProc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
            Closed += (_, _) => StopTracking();
            Dispatcher.ShutdownStarted += (_, _) => StopTracking(); // a dispatcher shutdown destroys the window without raising Closed
        }

        readonly NativeMethods.WinEventDelegate _winEventProc; // keep alive for the native hook
        readonly IntPtr _hook;
        bool _ended;

        void StopTracking()
        {
            if (_ended) return;
            _ended = true; ShouldBeVisible = false;
            _topmostTimer.Stop();
            if (_hook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_hook);
        }

        void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            // Called by Windows: an exception that leaves this method ends the whole program.
            if (_ended) return;
            try
            {
                KeepOnTop();
                // some full-screen programs raise themselves again right after activation
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                t.Tick += (_, _) => { t.Stop(); KeepOnTop(); };
                t.Start();
            }
            catch (InvalidOperationException) { Log.Event(LogCode.Ui); }
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetExStyle(_hwnd);
            ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT;
            NativeMethods.SetExStyle(_hwnd, ex);
            ApplySettings();
        }

        /// <summary>Set by the main window: the overlay must stay shown until the program exits.</summary>
        public bool ShouldBeVisible { get; set; } = true;

        void KeepOnTop()
        {
            if (_ended || _hwnd == IntPtr.Zero || !ShouldBeVisible) return;
            if (ShouldBeVisible && !IsVisible) Show();                      // e.g. hidden by "Show desktop"
            if (NativeMethods.IsIconic(_hwnd)) NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            if (!IsVisible) return;
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        // ---------------- screens ----------------

        public static Forms.Screen[] OrderedScreens()
        {
            var list = new List<Forms.Screen>(Forms.Screen.AllScreens);
            list.Sort((a, b) => a.Bounds.X != b.Bounds.X ? a.Bounds.X.CompareTo(b.Bounds.X) : a.Bounds.Y.CompareTo(b.Bounds.Y));
            return list.ToArray();
        }

        /// <summary>Find the saved screen: by device name, else by position (Windows may rename displays), else the primary screen.</summary>
        public static Forms.Screen FindScreen(string deviceName, string bounds = "")
        {
            foreach (var s in Forms.Screen.AllScreens)
                if (string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) return s;
            if (!string.IsNullOrEmpty(bounds))
                foreach (var s in Forms.Screen.AllScreens)
                    if (BoundsKey(s) == bounds) return s;
            return Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        }

        public static string BoundsKey(Forms.Screen s) => $"{s.Bounds.X},{s.Bounds.Y},{s.Bounds.Width},{s.Bounds.Height}";

        static double ScaleOf(Forms.Screen screen)
        {
            var b = screen.Bounds;
            var mon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT(b.X + b.Width / 2, b.Y + b.Height / 2), NativeMethods.MONITOR_DEFAULTTONEAREST);
            return NativeMethods.GetMonitorScale(mon);
        }

        // ---------------- settings / layout ----------------

        public void ApplySettings()
        {
            var screen = FindScreen(_s.ScreenDeviceName, _s.ScreenBounds);
            var b = screen.Bounds;
            double scale = ScaleOf(screen);
            _pixelsPerDip = scale;
            double screenW = b.Width / scale, screenH = b.Height / scale;

            _typeface = new Typeface(new FontFamily(_s.FontFamily + ", Microsoft YaHei UI, Segoe UI"),
                FontStyles.Normal, _s.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
            _fontEn = Math.Max(8, _s.FontSizePercent / 100.0 * screenH);
            _fontTr = Math.Max(8, _fontEn * _s.TranslationScale / 100.0);
            _fillEn = MakeBrush(_s.TextColor, _s.TextOpacity);
            _fillTr = MakeBrush(_s.TranslationColor, _s.TextOpacity);
            _bg = MakeBrush(_s.BackgroundColor, _s.BackgroundOpacity);
            _edgeColor = ParseColor(_s.EdgeColor);

            double winW = Math.Round(screenW * _s.WidthPercent / 100.0);
            _textMaxWidth = Math.Max(50, winW - 2 * PadX(Math.Max(_fontEn, _fontTr)) - 8);

            bool both = _s.DisplayModeValue == DisplayMode.Both;
            double rowEn = LineBoxHeight(_fontEn), rowTr = LineBoxHeight(_fontTr);
            double HeightFor(int lines) => Math.Ceiling(_s.DisplayModeValue switch
            {
                DisplayMode.English => lines * rowEn,
                DisplayMode.Translation => lines * rowTr,
                _ => lines * (rowEn + rowTr) + Gap(),
            } + 30); // room for the edit hint
            double winH = HeightFor(_s.MaxLines);
            EditArea.Height = winH;
            BlockBottom.Margin = new Thickness(0, both ? Gap() : 0, 0, 0);

            int pw = (int)Math.Round(winW * scale), ph = (int)Math.Round(winH * scale);
            int cx = b.X + (int)Math.Round(_s.PosX * b.Width);
            int left = Math.Clamp(cx - pw / 2, b.X, Math.Max(b.X, b.Right - pw));
            int bottom = b.Bottom - (int)Math.Round(_s.PosBottom * b.Height);
            int top = Math.Clamp(bottom - ph, b.Y, Math.Max(b.Y, b.Bottom - ph));

            // When a window grows upwards, Windows keeps the old picture at the new top left corner until the next drawing:
            // the subtitles would jump up by a row. So it always has room for the largest number of rows, within the screen.
            // The rows stand at its lower edge.
            int foot = top + ph;
            top = Math.Min(top, Math.Max(b.Y, foot - (int)Math.Round(HeightFor(MostLines) * scale)));
            ph = foot - top;

            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, left, top, pw, ph, NativeMethods.SWP_NOACTIVATE);
            }
            LayoutChanged?.Invoke(this, EventArgs.Empty);
            Redraw();
        }

        const int MostLines = 4;     // AppSettings.MaxLines

        double PadX(double font) => Math.Round(font * 0.3);
        double PadY(double font) => Math.Round(font * 0.04);
        double Gap() => Math.Round(Math.Max(_fontEn, _fontTr) * 0.25);

        double LineBoxHeight(double font)
        {
            var ft = new FormattedText("Ág中", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface, font, Brushes.White, _pixelsPerDip);
            return Math.Ceiling(ft.Height) + 2 * PadY(font);
        }

        static Color ParseColor(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch { return Colors.White; }
        }

        static Brush MakeBrush(string hex, double opacityPercent)
        {
            var c = ParseColor(hex);
            c.A = (byte)Math.Round(255 * Math.Clamp(opacityPercent, 0, 100) / 100.0);
            var br = new SolidColorBrush(c);
            br.Freeze();
            return br;
        }

        // ---------------- wrapping (used by CaptionStream) ----------------

        public List<(int Start, int Length)> WrapEnglish(string text) => WrapWith(text, _fontEn);
        public List<(int Start, int Length)> WrapTranslation(string text) => WrapWith(text, _fontTr);

        List<(int Start, int Length)> WrapWith(string text, double font)
        {
            var flow = TextUtil.IsRtl(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            double edge = _s.EdgeValue == EdgeStyle.None ? 0 : Math.Max(1.0, font * 0.05) * 2;
            return TextUtil.Wrap(text, _textMaxWidth, s =>
                new FormattedText(s, CultureInfo.CurrentUICulture, flow, _typeface, font, Brushes.White, _pixelsPerDip).WidthIncludingTrailingWhitespace + edge);
        }

        // ---------------- rendering ----------------

        /// <summary>Show caption lines. Top / bottom blocks are already ordered by the caller.</summary>
        public void Render(List<string> top, bool topIsEnglish, List<string> bottom, bool bottomIsEnglish, bool preview)
        {
            _lastTop = top; _lastBottom = bottom;
            _lastTopIsEnglish = topIsEnglish; _lastBottomIsEnglish = bottomIsEnglish;
            _lastPreview = preview;
            Redraw();
        }

        void Redraw()
        {
            var top = _lastTop; var bottom = _lastBottom;
            bool showSample = _s.Enabled && (_lastPreview || _editing) && top.Count == 0 && bottom.Count == 0;
            if (showSample)
            {
                top = new List<string>(); bottom = new List<string>();
                var mode = _s.DisplayModeValue;
                bool enTop = _s.Order == 0;
                var en = new List<string> { "This is a preview of the subtitles.", "Drag the box to move it." };
                var tr = new List<string> { "这是字幕效果预览。", "可以拖动字幕框调整位置。" };
                if (_s.MaxLines == 1) { en.RemoveAt(0); tr.RemoveAt(0); }
                if (mode == DisplayMode.English) { top = en; _lastTopIsEnglish = true; }
                else if (mode == DisplayMode.Translation) { top = tr; _lastTopIsEnglish = false; }
                else
                {
                    top = enTop ? en : tr; bottom = enTop ? tr : en;
                    _lastTopIsEnglish = enTop; _lastBottomIsEnglish = !enTop;
                }
            }
            Fill(BlockTop, top, _lastTopIsEnglish);
            Fill(BlockBottom, bottom, _lastBottomIsEnglish);
            BlockBottom.Visibility = bottom.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Fill(StackPanel panel, List<string> lines, bool english)
        {
            panel.Children.Clear();
            double font = english ? _fontEn : _fontTr;
            var fill = english ? _fillEn : _fillTr;
            foreach (var line in lines)
            {
                var cl = new CaptionLine(line, _typeface, font, fill, _s.EdgeValue, _edgeColor, _pixelsPerDip);
                panel.Children.Add(new Border
                {
                    Background = _bg,
                    Padding = new Thickness(PadX(font), PadY(font), PadX(font), PadY(font)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = cl,
                });
            }
        }

        // ---------------- edit / drag mode ----------------

        public bool Editing => _editing;

        /// <summary>Called after the UI language changed (hint text updates via DynamicResource).</summary>
        public void RefreshTexts() => Redraw();

        public void SetEditMode(bool on)
        {
            _editing = on;
            EditFrame.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            EditHint.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (_hwnd != IntPtr.Zero)
            {
                long ex = NativeMethods.GetExStyle(_hwnd);
                ex = on ? ex & ~NativeMethods.WS_EX_TRANSPARENT : ex | NativeMethods.WS_EX_TRANSPARENT;
                NativeMethods.SetExStyle(_hwnd, ex);
            }
            Redraw();
        }

        void OnFrameMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_editing) return;
            try { DragMove(); } catch (InvalidOperationException) { return; }
            if (!NativeMethods.GetWindowRect(_hwnd, out var r)) return;
            // The screen with most of the visible box, not of the window: that one also reaches higher up.
            int box = Math.Min(r.Bottom - r.Top, (int)Math.Round(EditArea.Height * _pixelsPerDip));
            var screen = Forms.Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(r.Left, r.Bottom - box, r.Right, r.Bottom));
            var b = screen.Bounds;
            _s.ScreenDeviceName = screen.DeviceName;
            _s.ScreenBounds = BoundsKey(screen);
            _s.PosX = ((r.Left + r.Right) / 2.0 - b.X) / b.Width;
            _s.PosBottom = (b.Bottom - r.Bottom) / (double)b.Height;
            ApplySettings();
            Moved?.Invoke(this, EventArgs.Empty);
        }
    }
}
