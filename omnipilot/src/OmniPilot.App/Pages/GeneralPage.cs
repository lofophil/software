using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OmniPilot.Assist;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.UI;

namespace OmniPilot.App.Pages;

/// <summary>常规：快捷键、语言、颜色、启动和关闭。</summary>
internal sealed class GeneralPage : SettingsPage
{
    private readonly AppHost _host;
    private readonly HotkeyRow[] _keys;
    private readonly TextBlock _blocked = Form.Note();
    private readonly Border _language, _theme;
    private readonly CheckBox _auto, _tray;
    private ISettings S => _host.Core.Settings;

    public GeneralPage(AppHost host)
    {
        _host = host;
        _keys =
        [
            new(this, "app.hotkey.bar", UiServices.HotkeySetting, UiServices.DefaultHotkey, false),
            new(this, "app.hotkey.talk", AssistKeys.TalkHotkey, AssistKeys.DefaultTalkHotkey, true),
            new(this, "app.hotkey.translate", AssistKeys.TranslateHotkey, AssistKeys.DefaultTranslateHotkey, true),
        ];
        Add(Form.Head("app.hotkey", true));
        Add(_keys);
        Add(Form.Note("app.hotkey.note"));

        _language = Form.Segments("app.language", [("zh", "app.language.zh"), ("en", "app.language.en")], () => S.Get(SettingKeys.Language, "zh"), v => S.Set(SettingKeys.Language, v), 120);
        _theme = Form.Segments("app.theme", [("system", "app.theme.system"), ("light", "app.theme.light"), ("dark", "app.theme.dark")], Theme, v => S.Set(SettingKeys.Theme, v), 120);
        Add(Form.Head("app.look"), Form.Row("app.language", 190, _language), Form.Row("app.theme", 190, _theme));

        _auto = Form.Switch("app.autostart", () => host.AutoStart.Enabled, v => { host.AutoStart.Enabled = v; Refresh(); });
        _tray = Form.Switch("app.tray_stay", () => S.Get(AppKeys.StayInTray, true), v => S.Set(AppKeys.StayInTray, v));
        Add(Form.Head("app.start"), Form.Row("app.autostart", 260, _auto), _blocked.Color(ThemeKeys.Warning), Form.Row("app.tray_stay", 260, _tray), Form.Note("app.tray_note"));
        _blocked.SetBinding(TextBlock.TextProperty, Form.Text("app.autostart.blocked"));
    }

    private string Theme() => S.Get(SettingKeys.Theme, "system") is "light" or "dark" ? S.Get(SettingKeys.Theme, "system") : "system";

    public override void Refresh()
    {
        foreach (var k in _keys) k.Refresh();
        Form.Select(_language, S.Get(SettingKeys.Language, "zh") == "en" ? "en" : "zh");
        Form.Select(_theme, Theme());
        (_auto.IsChecked, _tray.IsChecked) = (_host.AutoStart.Enabled, S.Get(AppKeys.StayInTray, true));
        _blocked.Show(_host.AutoStart.Blocked);
    }

    /// <summary>一个快捷键。点“更改”后按下新的组合；被别的软件占用时说明并保留原来的。</summary>
    internal sealed class HotkeyRow : StackPanel
    {
        [DllImport("user32", SetLastError = true)] private static extern int RegisterHotKey(nint h, int id, uint modifiers, uint key);
        [DllImport("user32")] private static extern int UnregisterHotKey(nint h, int id);

        private readonly GeneralPage _page;
        private readonly string _setting, _default;
        private readonly TextBlock _value = Form.Label(), _error = Form.Note();
        private readonly Border _box;
        private readonly Button _change;
        private readonly DispatcherTimer _wait;
        private bool _capturing, _held;
        /// <summary>按下 Ctrl、Alt 或 Win 后，这么久没有收到完整的组合就说明原因。</summary>
        internal static readonly TimeSpan WaitForKey = TimeSpan.FromSeconds(3);

        public HotkeyRow(GeneralPage page, string nameKey, string setting, string @default, bool canClear)
        {
            (_page, _setting, _default) = (page, setting, @default);
            _box = new Border { Width = 230, Height = 34, CornerRadius = new(6), BorderThickness = new(1), Padding = new(12, 0, 12, 0), Margin = new(0, 0, 10, 0), Child = _value, Focusable = true };
            _box.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.Border);
            _box.SetBinding(AutomationProperties.NameProperty, Form.Text(nameKey));
            _box.PreviewKeyDown += OnKey;
            // 别的软件占用的组合，主键不会送到这里：只能看到 Ctrl、Alt 或 Win 按下又松开
            _box.PreviewKeyUp += (_, _) => { if (_capturing && _held && !Holding) Missed(); };
            _wait = new(WaitForKey, DispatcherPriority.Input, (_, _) => { _wait!.Stop(); if (_capturing) Missed(); }, Dispatcher);
            _wait.Stop();
            _box.LostKeyboardFocus += (_, _) =>
            {
                if (!_capturing) return;
                // 焦点到了别的软件，多半是它响应了这个组合；点设置中的其他地方只是取消
                if (_held || Window.GetWindow(this) is { IsActive: false }) Missed(); else Capture(false);
            };
            Unloaded += (_, _) => _wait.Stop();
            _change = Form.Button("app.change", () => Capture(!_capturing));
            _change.Focusable = false; // 点它时焦点留在按键框里
            var row = Form.Row(nameKey, 190, _box, _change);
            if (canClear) ((WrapPanel)row.Children[1]).Children.Add(Form.Button("app.hotkey.clear", () => { Capture(false); _page.S.Set(_setting, ""); Refresh(); }));
            Children.Add(row);
            _error.Margin = new(190, 0, 0, 6);
            Children.Add(_error.Color(ThemeKeys.Danger));
            Refresh();
        }

        public string Keys => _page.S.Get(_setting, _default);
        internal string Error => _error.Text;

        private void Capture(bool on)
        {
            (_capturing, _held) = (on, false);
            _wait.Stop();
            if (on) { _error.Text = ""; _box.Focus(); }
            _box.SetResourceReference(Border.BorderBrushProperty, on ? ThemeKeys.Accent : ThemeKeys.Border);
            Refresh();
        }

        public void Refresh()
        {
            _value.Text = _capturing ? T["app.hotkey.press"] : KeyChord.TryParse(Keys, out var k) ? k.ToString().Replace("+", " + ") : T["app.hotkey.none"];
            _error.Text = T.Again(_error.Text);
            _error.Show(_error.Text.Length > 0);
        }

        private static bool Holding => (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;

        /// <summary>没有收到完整的组合。原来的快捷键没有改动，继续有效。</summary>
        private void Missed()
        {
            _error.Text = T["app.hotkey.missed"];
            Capture(false);
        }

        private void OnKey(object s, KeyEventArgs e)
        {
            if (!_capturing)
            {
                // 只用键盘时，在框上按 Enter 开始更改
                if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Capture(true); }
                return;
            }
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            {
                if (!_held) { _held = true; _wait.Start(); }
                return;
            }
            if (key is Key.LeftShift or Key.RightShift) return;
            if (key == Key.Escape) { Capture(false); return; }
            var mods = new List<ushort>();
            var m = Keyboard.Modifiers;
            if (m.HasFlag(ModifierKeys.Control)) mods.Add(KeyChord.Ctrl);
            if (m.HasFlag(ModifierKeys.Alt)) mods.Add(KeyChord.Alt);
            if (m.HasFlag(ModifierKeys.Shift)) mods.Add(KeyChord.Shift);
            if (m.HasFlag(ModifierKeys.Windows)) mods.Add(KeyChord.Win);
            Try(new KeyChord(mods, (ushort)KeyInterop.VirtualKeyFromKey(key)).ToString());
        }

        /// <summary>检查并保存。先试着登记一次，马上知道有没有被占用。</summary>
        internal bool Try(string keys)
        {
            string? why = null;
            // 只有 Shift 的组合会影响正常打字；Esc 固定用来停止
            if (!KeyChord.TryParse(keys, out var k) || k.Main == KeyChord.Escape || !(k.Has(KeyChord.Ctrl) || k.Has(KeyChord.Alt) || k.Has(KeyChord.Win))) why = T["app.hotkey.bad"];
            else if (k.ToString() == (KeyChord.TryParse(Keys, out var now) ? now.ToString() : "")) { }
            else if (_page._keys.Any(o => o != this && KeyChord.TryParse(o.Keys, out var x) && x.ToString() == k.ToString())) why = T.Format("app.hotkey.own", k);
            else if (!Free(k) || _setting == UiServices.HotkeySetting && !_page._host.Ui.SetHotkey(k.ToString())) why = T.Format("app.hotkey.taken", k);
            else _page.S.Set(_setting, k.ToString());
            _error.Text = why ?? "";
            Capture(false);
            return why is null;
        }

        private static bool Free(KeyChord k)
        {
            const int id = 0x7001;
            uint mods = (uint)k.Modifiers.Sum(m => m switch { KeyChord.Alt => 1, KeyChord.Ctrl => 2, KeyChord.Shift => 4, _ => 8 });
            if (RegisterHotKey(0, id, mods | 0x4000, k.Main) == 0) return false;
            _ = UnregisterHotKey(0, id);
            return true;
        }
    }
}
