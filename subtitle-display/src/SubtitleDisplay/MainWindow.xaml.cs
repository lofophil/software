using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Reader;
using SubtitleDisplay.Obs;
using System.Threading.Tasks;

namespace SubtitleDisplay
{
    public sealed record ScreenItem(string DeviceName, string Label);
    public sealed record LangItem(string Code, string Label);

    public sealed class ColorItem : INotifyPropertyChanged
    {
        public ColorItem(string key, string hex)
        {
            Key = key; Hex = hex;
            Brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
        public string Key { get; }
        public string Name => Loc.Get(Key);
        public string Hex { get; }
        public Brush Brush { get; }
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Re-read the name after a language switch (keeps the same item, so selection is untouched).</summary>
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
    }

    public partial class MainWindow : Window
    {
        readonly AppSettings _s;
        readonly OverlayWindow _overlay;
        readonly SunflowerReader _reader;
        readonly CaptionFeed _feed;
        TrayIcon? _tray;
        bool _exiting, _begun, _loadingLangs;
        readonly CaptionTimeline _enTime = new(), _trTime = new();
        readonly OutputController _output;
        readonly CaptionStream _english = new();
        readonly CaptionStream _translation = new();
        readonly DispatcherTimer _tick;
        readonly DispatcherTimer _saveTimer;
        double _previewUntil;
        double _lastStatusUi;
        bool _lastPreview, _forceRender = true;

        // YouTube caption colour choices (name resolved in the current UI language)
        static readonly (string Key, string Hex)[] PaletteDef =
        {
            ("C_White", "#FFFFFF"), ("C_Yellow", "#FFFF00"), ("C_Green", "#00FF00"), ("C_Cyan", "#00FFFF"),
            ("C_Blue", "#0000FF"), ("C_Magenta", "#FF00FF"), ("C_Red", "#FF0000"), ("C_Black", "#080808"),
        };

        static ColorItem[] BuildPalette() => PaletteDef.Select(p => new ColorItem(p.Key, p.Hex)).ToArray();

        static readonly string[] PreferredFonts =
        {
            "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "Arial", "Roboto", "SimHei", "DengXian", "KaiTi",
            "SimSun", "Microsoft JhengHei UI", "Malgun Gothic", "Tahoma", "Verdana", "Calibri",
        };

        public MainWindow() : this(null, null) { }

        internal MainWindow(Network.INetwork? network, Func<string, string, bool>? confirmLan)
        {
            _confirmLan = confirmLan ?? ((title, message) => Confirm(title, message, _lanYes));
            _s = AppSettings.Load();
            _s.UiLanguage = Loc.Resolve(_s.UiLanguage);
            Loc.Apply(_s.UiLanguage);
            InitializeComponent();
            AppVersion.Text = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            RoomBox.Text = _s.RoomCode;
            _roomDraft = false;
            var obs = SettingsStore.LoadObs();
            _layout = obs.Layout;
            _output = new OutputController(obs, Scene(), network);
            InitObs();

            // populate choices before binding
            foreach (var box in new[] { TextColorBox, TrColorBox, BgColorBox, EdgeColorBox }) box.ItemsSource = BuildPalette();
            EdgeColorBox.ItemsSource = BuildPalette().Append(new ColorItem("C_Black", "#000000")).ToArray();
            LinesBox.ItemsSource = new[] { 1, 2, 3, 4 };
            FontBox.ItemsSource = BuildFontList();
            LoadScreens();
            DataContext = _s;

            _overlay = new OverlayWindow(_s);
            _overlay.LayoutChanged += (_, _) => { _english.Invalidate(); _translation.Invalidate(); _forceRender = true; };
            _overlay.Moved += (_, _) => UpdateFontSizeLabel();
            _english.Wrap = _overlay.WrapEnglish;
            _translation.Wrap = _overlay.WrapTranslation;
            ApplyStreamSettings();

            var match = Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_URL_MATCH");
            _reader = new SunflowerReader(string.IsNullOrWhiteSpace(match) ? "sunflowerai.io" : match);

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _s.Save(); };
            _s.PropertyChanged += OnSettingChanged;

            _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
            _tick.Tick += OnTick;

            _feed = new CaptionFeed(Dispatcher);
            _feed.Changed += (_, _) => OnTick(null, EventArgs.Empty);   // new words: show them immediately
            _feed.LanguagesChanged += (_, _) => RefreshLanguageList();
            RefreshLanguageList();

            StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) HideToTray(); };
            Closing += OnClosing;
        }

        /// <summary>Start everything (called once by App, whether or not the window is shown).</summary>
        public void Begin()
        {
            if (_begun) return;
            _begun = true;
            DesktopVisibility();
            _overlay.ApplySettings();
            _reader.Start();
            _tick.Start();
            UpdateFontSizeLabel();
            UpdateValueLabels();
            AutoStartBox.IsChecked = AutoStart.IsEnabled;

            _tray = new TrayIcon();
            _tray.OpenRequested += (_, _) => ShowFromTray();
            _tray.ToggleSubtitlesRequested += (_, _) => _s.Enabled = !_s.Enabled;
            _tray.ToggleAutoStartRequested += (_, _) => { AutoStart.Set(!AutoStart.IsEnabled); AutoStartBox.IsChecked = AutoStart.IsEnabled; RefreshTray(); };
            _tray.ToggleObs += (_, _) => ToggleOutput(!_output.Settings.ObsEnabled);
            _tray.NoticeClicked += (_, _) => { ShowFromTray(); Tabs.SelectedIndex = 1; };
            _tray.ExitRequested += (_, _) =>
            {
                if (_output.Host?.Connected.Any(x => x.Obs) != true || Confirm("Dg_ExitTitle", Loc.Get("Dg_ExitText"), "Dg_ExitAnyway", "Dg_KeepRunning")) ExitApp();
            };
            if (_output.Settings.ObsEnabled) ToggleOutput(true, true);
            RefreshTray();
            StartFeed();
        }

        // ---------------- window / tray ----------------

        void HideToTray()
        {
            EditToggle.IsChecked = false; Mask(); Hide();
            WindowState = WindowState.Normal;
            if (!_s.TrayTipShown && _tray != null)
            {
                _tray.ShowTip(Loc.Get("Tray_TipTitle"), Loc.Get("Tray_TipText"));
                _s.TrayTipShown = true;
            }
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false; // bring to front
        }

        internal void EndSession()
        {
            _exiting = true;
            _output.Host?.Revoke();
            _ = _s.Save();
        }
        internal async void ExitApp()
        {
            if (_exiting) return;
            _exiting = true; _tick.Stop(); _saveTimer.Stop(); EditToggle.IsChecked = false;
            IsEnabled = false;
            _feed.Dispose();
            await SaveLayout();
            await Task.WhenAll(_output.Shutdown(), _s.Save(), Task.Run(() => _reader.Dispose()));
            await TimingTrace.FlushAsync();
            Close();
        }
        void RefreshTray() => _tray?.RefreshTexts(_s.Enabled, AutoStart.IsEnabled, SourceBadge.Text, ObsBadge.Text, _output.Settings.ObsEnabled);
        void DesktopVisibility()
        {
            _overlay.ShouldBeVisible = _s.Enabled;
            if (_s.Enabled) _overlay.Show();
            else
            {
                _previewUntil = 0; EditToggle.IsChecked = false;
                _overlay.Render(new(), true, new(), false, false); _overlay.Hide();
            }
        }

        void AutoStart_Changed(object sender, RoutedEventArgs e)
        {
            if ((AutoStartBox.IsChecked == true) == AutoStart.IsEnabled) return;     // set by the program itself
            AutoStart.Set(AutoStartBox.IsChecked == true);
            AutoStartBox.IsChecked = AutoStart.IsEnabled;
            RefreshTray();
        }

        bool _roomDraft, _badRoom;
        string? _candidate;
        double _connecting;
        void RoomEdit(object sender, TextChangedEventArgs e) { _roomDraft = true; _badRoom = false; }
        void RoomLost(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) => CommitRoom();
        void RoomBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) { CommitRoom(); e.Handled = true; }
            if (e.Key == System.Windows.Input.Key.Escape) { RoomBox.Text = _s.RoomCode; _roomDraft = _badRoom = false; e.Handled = true; }
        }
        void CommitRoom()
        {
            if (!_roomDraft) return;
            var value = RoomBox.Text.Trim().ToUpperInvariant();
            if (!RoomUrl.Valid(value)) { _badRoom = true; RoomHint.Text = Loc.Get("St_RoomBad"); return; }
            _s.RoomSource = RoomSource.Manual;
            _s.RoomCode = value; RoomBox.Text = value; _roomDraft = _badRoom = false; _ = _s.Save();
        }
        void UseBrowser(object sender, RoutedEventArgs e)
        {
            if (_candidate == null) return;
            _s.RoomSource = RoomSource.Auto; _s.RoomCode = _candidate; RoomBox.Text = _candidate; _roomDraft = _badRoom = false; _ = _s.Save();
        }
        /// <summary>The browser must not change a code that is being entered. The cursor alone in an empty box, as at the first start, is no entry.</summary>
        internal static bool Typing(bool draft, bool focus, string text) => draft || focus && text.Trim().Length > 0;
        void DetectRoom(string url)
        {
            _candidate = RoomUrl.Parse(url);
            var room = RoomUrl.Resolve(_s, _candidate, Typing(_roomDraft, RoomBox.IsKeyboardFocusWithin, RoomBox.Text));
            if (room != _s.RoomCode) { _s.RoomCode = room; RoomBox.Text = room; _roomDraft = false; }
        }
        void RetryFeed(object sender, RoutedEventArgs e) 
        {
            _connecting = Clock.Now; _feed.Retry();
            // connected but silent: only opening the page again can help
            if (_sources.English.Silent) _feed.English.Reopen(_connecting, true);
            if (_sources.Translation.Silent) _feed.Translation.Reopen(_connecting, true);
        }
        void StartFeed()
        {
            _connecting = Clock.Now;
            if (!_begun || !_s.UseCaptionFeed || !_feed.RuntimeAvailable || !RoomUrl.Valid(_s.RoomCode)) { _feed.Stop(); return; }
            _ = _feed.StartAsync(_s.RoomCode, _s.TranslationLang);
        }
        readonly SourceSelector _sources = new();
        SourceChoice Choice(ReaderStatus st)
        {
            bool valid = _s.UseCaptionFeed && _feed.Started && _feed.Room == _s.RoomCode;
            double now = Clock.Now;
            var choice = _sources.Look(_s.DisplayModeValue, valid && _feed.English.Joined, valid && _feed.Translation.Joined, _feed.English.Delivered, _feed.Translation.Delivered,
                st.Connected && RoomUrl.Parse(st.Url) == _s.RoomCode, st.Transcript.Found ? st.Transcript.Text : null, st.Translation.Found ? st.Translation.Text : null, now);
            if (valid && _sources.English.Silent) _feed.English.Reopen(now);
            if (valid && _sources.Translation.Silent) _feed.Translation.Reopen(now);
            return choice;
        }
        static string LangLabel(string code)
        {
            try
            {
                var ci = CultureInfo.GetCultureInfo(code);
                if (!ci.EnglishName.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase))
                    return ci.EnglishName == ci.NativeName ? $"{ci.EnglishName}   [{code}]" : $"{ci.EnglishName} · {ci.NativeName}   [{code}]";
            }
            catch { }
            return code;
        }

        void RefreshLanguageList()
        {
            string current = _s.TranslationLang;
            var codes = _feed.TargetLanguages.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (codes.Count > 0 && !codes.Contains(current, StringComparer.OrdinalIgnoreCase))
                current = codes.FirstOrDefault(c => c.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase)) ?? codes[0];
            if (!codes.Contains(current, StringComparer.OrdinalIgnoreCase)) codes.Insert(0, current);
            _loadingLangs = true;
            TrLangBox.ItemsSource = codes.Select(c => new LangItem(c, LangLabel(c))).ToList();
            _loadingLangs = false;
            _s.TranslationLang = current;
            TrLangBox.SelectedValue = current;
            _feed.SetTranslationLanguage(current);
        }

        // ---------------- setup helpers ----------------

        List<string> BuildFontList()
        {
            var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
            var list = PreferredFonts.Where(installed.Contains).ToList();
            foreach (var f in installed.OrderBy(x => x, StringComparer.CurrentCulture))
                if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);
            if (!list.Contains(_s.FontFamily, StringComparer.OrdinalIgnoreCase)) list.Insert(0, _s.FontFamily);
            return list;
        }

        void RelabelScreens() => LoadScreens();

        bool _loadingScreens;

        void LoadScreens()
        {
            // replacing ItemsSource clears the selection, which the binding would write back as "" -> remember it
            string current = _s.ScreenDeviceName;
            _loadingScreens = true;
            var screens = OverlayWindow.OrderedScreens();
            var items = new List<ScreenItem>();
            for (int i = 0; i < screens.Length; i++)
            {
                var sc = screens[i];
                string label = Loc.Format(sc.Primary ? "D_ScreenPrimary" : "D_ScreenSecondary", i + 1) + $"   {sc.Bounds.Width}×{sc.Bounds.Height}";
                items.Add(new ScreenItem(sc.DeviceName, label));
            }
            ScreenBox.ItemsSource = items;
            if (!items.Any(it => string.Equals(it.DeviceName, current, StringComparison.OrdinalIgnoreCase)))
                current = OverlayWindow.FindScreen(current, _s.ScreenBounds).DeviceName; // renamed display -> same position, else primary
            _s.ScreenDeviceName = current;
            ScreenBox.SelectedValue = current;
            _loadingScreens = false;
        }

        void ApplyStreamSettings()
        {
            foreach (var st in new[] { _english, _translation })
            {
                st.MaxLines = _s.MaxLines;
                st.Hold = TimeSpan.FromSeconds(_s.HoldSeconds);
                st.Invalidate();
            }
        }

        void UpdateFontSizeLabel()
        {
            var sc = OverlayWindow.FindScreen(_s.ScreenDeviceName, _s.ScreenBounds);
            int px = (int)Math.Round(sc.Bounds.Height * _s.FontSizePercent / 100.0);
            FontSizeLabel.Text = Loc.Format("S_SizeValue", _s.FontSizePercent, px);
        }

        void UpdateValueLabels()
        {
            HoldLabel.Text = Loc.Format("D_HoldValue", _s.HoldSeconds);
            WidthLabel.Text = Loc.Format("D_WidthValue", _s.WidthPercent);
        }

        /// <summary>Switch the interface language (XAML texts update through DynamicResource).</summary>
        void ApplyLanguage()
        {
            Loc.Apply(_s.UiLanguage);
            foreach (var box in new[] { TextColorBox, TrColorBox, BgColorBox, EdgeColorBox })
                foreach (ColorItem item in box.Items) item.Refresh();
            RelabelScreens();
            UpdateFontSizeLabel();
            UpdateValueLabels();
            EditToggle.Content = Loc.Get(EditToggle.IsChecked == true ? "D_EditDone" : "D_Edit");
            _overlay.RefreshTexts();
            Feedback.Text = ""; UpdateStatus(_reader.Status, Choice(_reader.Status)); UpdateObs();
            RefreshTray();
        }

        // ---------------- events ----------------

        static readonly HashSet<string> NoPreviewProps = new()
        {
            nameof(AppSettings.Enabled), nameof(AppSettings.HoldSeconds), nameof(AppSettings.RoomCode), nameof(AppSettings.TranslationLang),
            nameof(AppSettings.UseCaptionFeed), nameof(AppSettings.TrayTipShown), nameof(AppSettings.ScreenBounds),
        };

        void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(AppSettings.RoomCode):
                case nameof(AppSettings.UseCaptionFeed):
                    _enTime.Reset(); _trTime.Reset(); _sources.Reset();
                    _forceRender = true;
                    StartFeed();
                    _ = _s.Save();
                    _saveTimer.Stop(); _saveTimer.Start();
                    return;
                case nameof(AppSettings.TranslationLang):
                    if (_loadingLangs) return;
                    _trTime.Reset(); _sources.Translation.Reset();
                    _feed.SetTranslationLanguage(_s.TranslationLang);
                    _saveTimer.Stop(); _saveTimer.Start();
                    return;
                case nameof(AppSettings.Mode):
                    if (_s.DisplayModeValue == DisplayMode.Translation) _enTime.Reset();
                    if (_s.DisplayModeValue == DisplayMode.English) _trTime.Reset();
                    break;
                case nameof(AppSettings.TrayTipShown):
                case nameof(AppSettings.ScreenBounds):
                    _saveTimer.Stop(); _saveTimer.Start();
                    return;
                case nameof(AppSettings.Enabled):
                    DesktopVisibility(); _ = _s.Save();
                    RefreshTray();
                    break;
                case nameof(AppSettings.ScreenDeviceName):
                    if (!_loadingScreens) _s.ScreenBounds = OverlayWindow.BoundsKey(OverlayWindow.FindScreen(_s.ScreenDeviceName));
                    break;
            }
            if (e.PropertyName == nameof(AppSettings.UiLanguage))
            {
                ApplyLanguage();
                _saveTimer.Stop();
                _saveTimer.Start();
                return;
            }
            if (_loadingScreens) return; // transient value while the screen list is rebuilt
            UpdateValueLabels();
            _overlay.ApplySettings();
            ApplyStreamSettings();
            UpdateFontSizeLabel();
            if (!NoPreviewProps.Contains(e.PropertyName ?? "")) _previewUntil = Clock.Now + 3000;
            _forceRender = true;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        Scene Scene() => new(_enTime.Current, _trTime.Current, Obs.Style.Read(_s, _layout), _s.Order, _s.MaxLines, _s.HoldSeconds);
        bool _ticking;
        void OnTick(object? sender, EventArgs e)
        {
            if (_ticking || _exiting || !_begun) return;
            _ticking = true;
            try
            {
                double now = Clock.Now;
                var st = _reader.Status;
                DetectRoom(st.Url);
                var choice = Choice(st);
                void Read(CaptionTimeline timeline, FeedChannel feed, bool direct, PanelSnapshot fallback, bool enabled)
                {
                    if (!enabled) { if (timeline.Current.Text.Length > 0) timeline.Reset(); return; }
                    var snap = direct ? feed.Snapshot : choice.Browser ? fallback : PanelSnapshot.Empty;
                    string? key = snap.Found ? (direct ? "feed" + feed.Generation : "browser") : null;
                    timeline.Update(key, snap.Text, direct ? feed.Language : snap.Language, now, _s.HoldSeconds * 1000,
                        direct ? feed.Received : now, direct ? feed.Policy.JoinedAt : null, snap.Added);
                }
                Read(_enTime, _feed.English, choice.English, st.Transcript, _s.DisplayModeValue != DisplayMode.Translation);
                Read(_trTime, _feed.Translation, choice.Translation, st.Translation, _s.DisplayModeValue != DisplayMode.English);
                bool changed = _english.Tick(_enTime.Current, now) | _translation.Tick(_trTime.Current, now);
                bool preview = now < _previewUntil;
                if (_s.Enabled && (changed || preview != _lastPreview || _forceRender))
                {
                    _forceRender = false; _lastPreview = preview; RenderOverlay(preview);
                }
                try
                {
                    if (_output.Settings.ObsEnabled) _output.Hub.Post(Scene());
                    if (now - _lastStatusUi >= 400)
                    {
                        _lastStatusUi = now; UpdateStatus(st, choice); UpdateObs(); RefreshTray();
                    }
                }
                catch { Log.Event(LogCode.Host); }
            }
            finally { _ticking = false; }
        }
        void RenderOverlay(bool preview)
        {
            var empty = new List<string>();
            if (!_s.Enabled)
            {
                _overlay.Render(empty, true, empty, false, preview);
                return;
            }
            var en = _english.VisibleLines;
            var tr = _translation.VisibleLines;
            switch (_s.DisplayModeValue)
            {
                case DisplayMode.English:
                    _overlay.Render(en, true, empty, false, preview);
                    break;
                case DisplayMode.Translation:
                    _overlay.Render(tr, false, empty, false, preview);
                    break;
                default:
                    if (_s.Order == 0) _overlay.Render(en, true, tr, false, preview);
                    else _overlay.Render(tr, false, en, true, preview);
                    break;
            }
        }

        void UpdateStatus(ReaderStatus st, SourceChoice choice)
        {
            var en = _feed.English.Policy; var tr = _feed.Translation.Policy;
            bool useEn = _s.DisplayModeValue != DisplayMode.Translation, useTr = _s.DisplayModeValue != DisplayMode.English;
            var required = new[] { useEn ? en : null, useTr ? tr : null }.OfType<JoinPolicy>().ToArray();
            bool Has(ChannelState state) => required.Any(p => p.State == state);
            bool lost = Has(ChannelState.Lost) || Has(ChannelState.Failed) || _feed.InitializationFailures > 0;
            string state = !RoomUrl.Valid(_s.RoomCode) ? "NoRoom" : choice.Browser ? "Fallback" : !_feed.RuntimeAvailable ? "NoRuntime" :
                choice.Healthy ? _sources.Silent ? "Silent" : Has(ChannelState.Assumed) ? "Assumed" : "Live" : choice.English ? "TrLost" : choice.Translation ? "EnLost" :
                Has(ChannelState.Unconfirmed) ? "Unconfirmed" : Has(ChannelState.Slow) ? "Slow" :
                required.Any(p => p.Attempts >= 3) || (!lost || required.All(p => p.Duration == null)) && Clock.Now - _connecting > 60000 ? "Failed" :
                lost ? "AllLost" : "Joining";
            string summary = Loc.Get("Ss_" + state);
            StatusText.Text = summary; SourceBadge.Text = (state == "Live" ? "✓ " : state is "Failed" or "Slow" or "NoRuntime" ? "✕ " : "△ ") + summary;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, state == "Live" ? "StateOk" : state is "Failed" or "Slow" or "NoRuntime" ? "StateError" : "StateWarn");
            SourceText.Text = state switch
            {
                "Live" => Loc.Format("Src_Feed", _s.RoomCode),
                "Joining" => Loc.Get("Msg_FeedJoining"),
                "Fallback" => Loc.Format(_sources.Silent ? "Sf_SilentFallback" : "Sf_Fallback", st.Browser),
                "NoRuntime" => Loc.Get("Src_NoRuntime"),
                "Slow" => Loc.Format("Sf_Slow", (int)(required.Max(p => p.Waited(Clock.Now)) / 1000)),
                "TrLost" => Loc.Format("Sf_TrLost", 1 + tr.Attempts),
                "EnLost" => Loc.Format("Sf_EnLost", 1 + en.Attempts),
                "AllLost" => Loc.Format("Sf_AllLost", 1 + Math.Max(_feed.InitializationFailures, Math.Max(tr.Attempts, en.Attempts))),
                _ => Loc.Get("Sf_" + state)
            };
            string Channel(FeedChannel feed, JoinPolicy p, bool used, bool silent) => !used || !_s.UseCaptionFeed || _s.RoomCode.Length == 0 ? Loc.Get("St_NotUsed") :
                Loc.Get(p.State switch
                {
                    ChannelState.Joined when silent => "Ss_Silent",
                    ChannelState.Joined => "Ss_Live",
                    ChannelState.Assumed => "Ss_Assumed",
                    ChannelState.Unconfirmed => "Ss_Unconfirmed",
                    ChannelState.Lost => "Ss_AllLost",
                    ChannelState.Slow => "Ss_Slow",
                    ChannelState.Failed => "Ss_Failed",
                    _ => "Ss_Joining"
                }) +
                (p.Live && !silent ? " · " + (double.IsFinite(feed.Delivered) ? Loc.Format("St_WordsAt", Math.Max(0, (int)((Clock.Now - feed.Delivered) / 1000))) : Loc.Get("St_NoWords")) : "") +
                (p.Duration is double ms ? " · " + Loc.Format("St_JoinTime", ms / 1000) : "");
            EnState.Text = _feed.English.Language + "   " + Channel(_feed.English, en, useEn, _sources.English.Silent);
            TrState.Text = _s.TranslationLang + "   " + Channel(_feed.Translation, tr, useTr, _sources.Translation.Silent);
            RetryButton.IsEnabled = (!choice.Healthy || _sources.Silent) && _s.RoomCode != "";
            RoomHint.Text = Loc.Get(_badRoom ? "St_RoomBad" : _s.RoomSource == RoomSource.Auto ? "St_RoomAuto" : "St_RoomManual");
            bool diff = _candidate != null && _candidate != _s.RoomCode;
            RoomDiff.Text = diff ? Loc.Format("St_RoomDiff", _candidate!) : "";
            RoomDiff.Visibility = UseBrowserButton.Visibility = diff ? Visibility.Visible : Visibility.Collapsed;
            PageText.Text = _candidate == null ? "—" : st.Browser + " · " + _candidate;
            LangText.Text = _s.RoomCode.Length == 0 ? "" : choice.Browser ? Loc.Format("Lang_FollowPage", st.Translation.Language) : Loc.Get("Lang_FromRoom");
            EnText.Text = Tail(choice.Browser ? st.Transcript.Text : _feed.English.RawText);
            TrText.Text = Tail(choice.Browser ? st.Translation.Text : _feed.Translation.RawText);
        }
        static string Tail(string s)
        {
            if (string.IsNullOrEmpty(s)) return "—";
            return s.Length > 90 ? "…" + s.Substring(s.Length - 90) : s;
        }

        void EditToggle_Changed(object sender, RoutedEventArgs e)
        {
            bool on = EditToggle.IsChecked == true;
            _overlay.SetEditMode(on);
            EditToggle.Content = Loc.Get(on ? "D_EditDone" : "D_Edit");
            _forceRender = true;
        }

        void ResetPosition_Click(object sender, RoutedEventArgs e) => _s.ResetPosition();

        void YouTubeDefaults_Click(object sender, RoutedEventArgs e) => _s.ApplyYouTubeDefaults();

        void PresetYellow_Click(object sender, RoutedEventArgs e)
        {
            _s.FontSizePercent = 5.5;
            _s.Bold = true;
            _s.TextColor = "#FFFF00";
            _s.TranslationColor = "#FFFF00";
            _s.TextOpacity = 100;
            _s.BackgroundColor = "#080808";
            _s.BackgroundOpacity = 60;
            _s.Edge = (int)EdgeStyle.Outline;
            _s.EdgeColor = "#080808";
        }

        void Preview_Click(object sender, RoutedEventArgs e)
        {
            _previewUntil = Clock.Now + 5000;
            _forceRender = true;
        }

        void RefreshScreens_Click(object sender, RoutedEventArgs e)
        {
            LoadScreens();
            _overlay.ApplySettings();
            UpdateFontSizeLabel();
        }

        void Identify_Click(object sender, RoutedEventArgs e)
        {
            var screens = OverlayWindow.OrderedScreens();
            for (int i = 0; i < screens.Length; i++)
            {
                var b = screens[i].Bounds;
                var w = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = new SolidColorBrush(Color.FromArgb(200, 17, 24, 39)),
                    Topmost = true,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    ResizeMode = ResizeMode.NoResize,
                    Width = 300,
                    Height = 300,
                    Content = new TextBlock
                    {
                        Text = (i + 1).ToString(),
                        FontSize = 180,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x00)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                int size = 320;
                w.SourceInitialized += (_, _) =>
                {
                    var h = new WindowInteropHelper(w).Handle;
                    NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, b.X + (b.Width - size) / 2, b.Y + (b.Height - size) / 2, size, size, NativeMethods.SWP_NOACTIVATE);
                };
                w.DpiChanged += (_, _) =>
                {
                    var h = new WindowInteropHelper(w).Handle;
                    NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, b.X + (b.Width - size) / 2, b.Y + (b.Height - size) / 2, size, size, NativeMethods.SWP_NOACTIVATE);
                };
                w.Show();
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                t.Tick += (_, _) => { t.Stop(); w.Close(); };
                t.Start();
            }
        }

        void OnClosing(object? sender, CancelEventArgs e)
        {
            if (!_exiting)
            {
                // closing the window only hides it: the subtitles keep running from the tray
                e.Cancel = true;
                HideToTray();
                return;
            }

            _tray?.Dispose();
            _saveTimer.Stop();

            _overlay.ShouldBeVisible = false; _overlay.Close();
        }
    }
}
