using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SubtitleDisplay
{
    public enum DisplayMode { English = 0, Translation = 1, Both = 2 }
    public enum EdgeStyle { None = 0, DropShadow = 1, Raised = 2, Depressed = 3, Outline = 4 }

    /// <summary>User settings (saved as JSON in %AppData%\SubtitleDisplay\settings.json).</summary>
    public sealed class AppSettings : INotifyPropertyChanged
    {
        public static string DataDirectory
        {
            get
            {
                // SUBTITLE_DISPLAY_DATA lets the developer keep test data out of %AppData%
                var dir = Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_DATA");
                if (string.IsNullOrWhiteSpace(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SubtitleDisplay");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>Machine-local cache folder (WebView2 profile). Same as DataDirectory during development.</summary>
        public static string LocalDataDirectory
        {
            get
            {
                var dir = Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_DATA");
                if (string.IsNullOrWhiteSpace(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SubtitleDisplay");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        static string FilePath => Path.Combine(DataDirectory, "settings.json");

        public event PropertyChangedEventHandler? PropertyChanged;

        bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }

        // ---- interface ----
        string _uiLanguage = "";
        /// <summary>"zh" or "en" ("" = decide from installer choice / Windows language).</summary>
        public string UiLanguage { get => _uiLanguage; set => Set(ref _uiLanguage, value ?? ""); }

        // ---- Sunflower source ----
        bool _useFeed = true;
        /// <summary>Read Sunflower's live caption feed directly (works while the browser is minimized / tab in background).</summary>
        public bool UseCaptionFeed { get => _useFeed; set => Set(ref _useFeed, value); }

        string _roomCode = "";
        /// <summary>Sunflower room code (detected from the browser address /speaker/XXXX, or typed in).</summary>
        public string RoomCode { get => _roomCode; set => Set(ref _roomCode, (value ?? "").Trim().ToUpperInvariant()); }

        string _translationLang = "zh-Hans";
        /// <summary>Sunflower language code of the translation to show (caption feed mode).</summary>
        public string TranslationLang { get => _translationLang; set => Set(ref _translationLang, string.IsNullOrWhiteSpace(value) ? "zh-Hans" : value.Trim()); }

        bool _trayTipShown;
        public bool TrayTipShown { get => _trayTipShown; set => Set(ref _trayTipShown, value); }

        // ---- display ----
        bool _enabled = true;
        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

        int _displayMode = (int)DisplayMode.Both;
        /// <summary>0 = English only, 1 = translation only, 2 = both.</summary>
        public int Mode { get => _displayMode; set => Set(ref _displayMode, Math.Clamp(value, 0, 2)); }

        int _order;
        /// <summary>0 = English on top, 1 = translation on top.</summary>
        public int Order { get => _order; set => Set(ref _order, Math.Clamp(value, 0, 1)); }

        string _screen = "";
        public string ScreenDeviceName { get => _screen; set => Set(ref _screen, value ?? ""); }

        string _screenBounds = "";
        /// <summary>"x,y,w,h" of the chosen screen — used when Windows renames displays (e.g. \\.\DISPLAY1 → \\.\DISPLAY5).</summary>
        public string ScreenBounds { get => _screenBounds; set => Set(ref _screenBounds, value ?? ""); }

        double _posX = 0.5;
        /// <summary>Horizontal centre of the subtitles, fraction of screen width.</summary>
        public double PosX { get => _posX; set => Set(ref _posX, Math.Clamp(value, 0, 1)); }

        double _posBottom = 0.06;
        /// <summary>Distance from the screen bottom to the subtitle bottom, fraction of screen height.</summary>
        public double PosBottom { get => _posBottom; set => Set(ref _posBottom, Math.Clamp(value, 0, 0.95)); }

        double _widthPercent = 80;
        public double WidthPercent { get => _widthPercent; set => Set(ref _widthPercent, Math.Clamp(value, 20, 100)); }

        int _maxLines = 2;
        public int MaxLines { get => _maxLines; set => Set(ref _maxLines, Math.Clamp(value, 1, 4)); }

        double _holdSeconds = 2.0;
        public double HoldSeconds { get => _holdSeconds; set => Set(ref _holdSeconds, Math.Clamp(value, 0.5, 15)); }

        // ---- style (modelled on YouTube caption options) ----
        string _fontFamily = "Microsoft YaHei UI";
        public string FontFamily { get => _fontFamily; set => Set(ref _fontFamily, string.IsNullOrWhiteSpace(value) ? "Microsoft YaHei UI" : value); }

        double _fontSizePercent = 4.0;
        /// <summary>Font size as percent of the screen height (YouTube scales captions with the player).</summary>
        public double FontSizePercent { get => _fontSizePercent; set => Set(ref _fontSizePercent, Math.Clamp(value, 1.5, 12)); }

        double _translationScale = 100;
        /// <summary>Translation font size relative to the English size, percent.</summary>
        public double TranslationScale { get => _translationScale; set => Set(ref _translationScale, Math.Clamp(value, 50, 200)); }

        bool _bold;
        public bool Bold { get => _bold; set => Set(ref _bold, value); }

        string _textColor = "#FFFFFF";
        public string TextColor { get => _textColor; set => Set(ref _textColor, value ?? "#FFFFFF"); }

        string _translationColor = "#FFFFFF";
        public string TranslationColor { get => _translationColor; set => Set(ref _translationColor, value ?? "#FFFFFF"); }

        double _textOpacity = 100;
        public double TextOpacity { get => _textOpacity; set => Set(ref _textOpacity, Math.Clamp(value, 0, 100)); }

        string _backgroundColor = "#080808";
        public string BackgroundColor { get => _backgroundColor; set => Set(ref _backgroundColor, value ?? "#080808"); }

        double _backgroundOpacity = 75;
        public double BackgroundOpacity { get => _backgroundOpacity; set => Set(ref _backgroundOpacity, Math.Clamp(value, 0, 100)); }

        int _edgeStyle = (int)SubtitleDisplay.EdgeStyle.None;
        public int Edge { get => _edgeStyle; set => Set(ref _edgeStyle, Math.Clamp(value, 0, 4)); }

        string _edgeColor = "#000000";
        public string EdgeColor { get => _edgeColor; set => Set(ref _edgeColor, value ?? "#000000"); }

        [JsonIgnore] public DisplayMode DisplayModeValue => (DisplayMode)Mode;
        [JsonIgnore] public EdgeStyle EdgeValue => (EdgeStyle)Edge;

        /// <summary>Restore YouTube's default caption look (keeps screen/position).</summary>
        public void ApplyYouTubeDefaults()
        {
            FontFamily = "Microsoft YaHei UI";
            FontSizePercent = 4.0;
            TranslationScale = 100;
            Bold = false;
            TextColor = "#FFFFFF";
            TranslationColor = "#FFFFFF";
            TextOpacity = 100;
            BackgroundColor = "#080808";
            BackgroundOpacity = 75;
            Edge = (int)SubtitleDisplay.EdgeStyle.None;
            EdgeColor = "#000000";
            MaxLines = 2;
            HoldSeconds = 2.0;
            WidthPercent = 80;
        }

        public void ResetPosition()
        {
            PosX = 0.5;
            PosBottom = 0.06;
        }

        public int SchemaVersion => 1;
        public RoomSource RoomSource { get; set; }
        public static AppSettings Load() => SettingsStore.LoadApp();
        public System.Threading.Tasks.Task<bool> Save() => SettingsStore.Save(this);
    }
}
