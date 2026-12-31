using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using OmniPilot.App.Games;
using OmniPilot.Assist;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;
using OmniPilot.UI;

namespace OmniPilot.App.Pages;

/// <summary>语音：监听、来源和现在的状态。</summary>
internal sealed class VoicePage : SettingsPage
{
    private readonly AppHost _host;
    private readonly CheckBox _listen, _answers, _nameOnly;
    private readonly TextBox _names;
    private readonly TextBlock _latin = Form.Note();
    private readonly RadioButton[] _sources;
    private readonly TextBlock _ready = Form.Label("assist.voice.local.ready", bold: true, margin: new(0, 0, 0, 6)), _state = Form.Label(), _problem = Form.Label(size: 13);
    private readonly Border _problemBox;
    private readonly Button _retry;

    public VoicePage(AppHost host)
    {
        _host = host;
        var s = host.Core.Settings;
        _listen = Form.Switch("app.voice.listen", () => s.Get(AssistKeys.Listen, true), v => s.Set(AssistKeys.Listen, v));
        Add(Form.Head("app.voice.listen", true), Form.Row("app.voice.listen_on", 260, _listen), Form.Note("app.voice.listen_note", 0), Form.Note("app.voice.command_note"));
        _names = Form.Field("app.voice.names_field", 340, Names, v =>
        {
            // 写了内容但没有一个能用时不保存；清空表示不用名字
            var names = CallName.Parse(v);
            if (v.Length > 0 && names.Count == 0) return false;
            s.Set(AssistKeys.Names, string.Join('、', names));
            Refresh();
            return true;
        });
        _nameOnly = Form.Switch("app.voice.name_only", () => s.Get(AssistKeys.NameOnly, false), v => { s.Set(AssistKeys.NameOnly, v); Refresh(); });
        Add(Form.Head("app.voice.names"), Form.Row("app.voice.names_field", 260, _names), Form.Note("app.voice.names_note", 0), _latin,
            new Border { Height = 10 }, Form.Row("app.voice.name_only", 260, _nameOnly), Form.Note("app.voice.name_only_note", 0));
        _answers = Form.Switch("app.voice.answers_on", () => s.Get(AssistKeys.SpeakAnswers, true), v => s.Set(AssistKeys.SpeakAnswers, v));
        Add(Form.Head("app.voice.answers"), Form.Row("app.voice.answers_on", 260, _answers), Form.Note("app.voice.answers_note", 0));
        RadioButton Source(string id) => Form.Radio("voice", "app.voice." + id, $"app.voice.{id}_note", () => s.Get(AssistKeys.VoiceSource, "codex") == id, () => s.Set(AssistKeys.VoiceSource, id));
        _sources = [Source("codex"), Source("api"), Source("text")];
        Add(Form.Head("app.voice.source"));
        Add(_sources);
        Add(Form.Note("app.voice.source_note"), Form.Note("app.voice.local_note"));
        _problemBox = Form.Warning(_problem);
        _retry = Form.Button("app.voice.retry", host.Assist.Voice.Retry);
        Add(Form.Head("app.voice.state"), _ready, _state, _problemBox, Form.Buttons(Form.Button("app.voice.open", host.Assist.OpenVoice), _retry));
    }

    private string Names() => string.Join(T.English ? ", " : "、", AssistServices.Names(_host.Core.Settings));

    /// <summary>没有安装英文识别时，说明英文名字怎样叫，以及哪些听不出来。</summary>
    private static string Latin(IReadOnlyList<string> names)
    {
        var latin = names.Where(CallName.IsLatin).ToList();
        if (latin.Count == 0 || WindowsRecognizer.Hears(true)) return "";
        var can = latin.Where(n => CallName.InChinese(n).Count > 0).Select(n => T.English ? n : $"{n}（读“{CallName.InChinese(n)[0]}”）").ToList();
        var not = latin.Where(n => CallName.InChinese(n).Count == 0).ToList();
        var join = T.English ? ", " : "、";
        return T["app.voice.latin"] + (can.Count > 0 ? T.Format("app.voice.latin_can", string.Join(join, can)) : "") + (not.Count > 0 ? T.Format("app.voice.latin_not", string.Join(join, not)) : "") + T["app.voice.latin_how"];
    }

    public override void Refresh()
    {
        var s = _host.Core.Settings;
        if (!_names.IsKeyboardFocused) _names.Text = Names();
        _nameOnly.IsChecked = s.Get(AssistKeys.NameOnly, false);
        _latin.Text = Latin(AssistServices.Names(s));
        _latin.Show(_latin.Text.Length > 0);
        _listen.IsChecked = s.Get(AssistKeys.Listen, true);
        _answers.IsChecked = s.Get(AssistKeys.SpeakAnswers, true);
        var now = s.Get(AssistKeys.VoiceSource, "codex");
        _sources[now switch { "api" => 1, "text" => 2, _ => 0 }].IsChecked = true;
        var v = _host.Assist.Voice;
        bool local = v.Basic && v.State is (VoiceState.Standby or VoiceState.Live);
        _state.Text = T["app.voice.state." + v.State.ToString().ToLowerInvariant() + (v.Waiting && v.State == VoiceState.Standby ? "_named" : local ? "_local" : "")];
        // 没有 Codex 时先写明还能用什么，再写麦克风的状态
        _ready.Show(v.LocalReady);
        // 改由这台电脑识别时，写明能做什么和原因；Problem 只在语音完全不能用时才有
        var limited = v.LocalReady ? v.Limited?.Message ?? _host.Engine.Router.Health(SourceIds.Codex)?.Message : null;
        _problem.Text = limited is null ? T.Again(v.Problem?.Message ?? "")
            : T[_host.Engine.Router.Usable ? "assist.voice.local.with_model" : "assist.voice.local.basic"] + "\n" + T.Format("assist.voice.local.why", T.Again(limited));
        if (v.NameBlocked && s.Get(AssistKeys.Listen, true)) _problem.Text = T["app.voice.name_blocked"];
        _problemBox.Show(_problem.Text.Length > 0);
        _retry.Show(v.State == VoiceState.Blocked || limited is not null);
    }
}

/// <summary>权限和软件名单。</summary>
internal sealed class PermissionPage : SettingsPage
{
    private readonly AppHost _host;
    private readonly RadioButton[] _modes;
    private readonly CheckBox _screen;
    private readonly TextBlock _screenState = Form.Note(top: 0);
    private readonly StackPanel _list = new();
    private IAppRules Rules => _host.Core.AppRules;

    public PermissionPage(AppHost host)
    {
        _host = host;
        RadioButton Mode(PermissionMode m, string key) => Form.Radio("permission", "ui.permission." + key, "app.permission." + key, () => host.Core.Permission == m, () => host.Core.Permission = m);
        _modes = [Mode(PermissionMode.ViewOnly, "view_only"), Mode(PermissionMode.AskEach, "ask_each"), Mode(PermissionMode.Auto, "auto")];
        _screen = Form.Switch("app.screen.on", () => host.Core.ScreenAccess == ScreenAccess.Allowed, v => { host.Core.SetScreenAccess(v); Refresh(); });
        Add(Form.Head("app.screen", true), Form.Row("app.screen.on", 260, _screen), _screenState, Form.Note("app.screen.note"));
        Add(Form.Head("ui.permission"));
        Add(_modes);
        Add(new Border { Height = 12 }, Form.Row(Form.Label("app.permission.always", bold: true), 150, Form.Label("app.permission.always_list")), Form.Row(Form.Label("app.permission.self", bold: true), 150, Form.Label("app.permission.self_list")), Form.Note("app.permission.fixed", 0));

        var pick = Form.Button("app.rule.pick", Pick);
        var add = Form.Button("app.rule.add", () => Edit(null), margin: new(0));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, 8), Children = { pick, add } };
        DockPanel.SetDock(buttons, Dock.Right);
        Add(new DockPanel { Children = { buttons, Form.Head("app.rules") } }, Form.Note("app.rules.note", 0), new Border { Height = 10 }, Form.Line(), _list, Form.Note("app.rules.other", 12));
    }

    private void Edit(AppRule? r, string pattern = "") { new RuleWindow(Rules, r, pattern: pattern) { Owner = Owner }.ShowDialog(); Refresh(); }
    private void Pick() { var p = new PickWindow { Owner = Owner }; if (p.ShowDialog() == true && p.Process is { } name) Edit(null, name); }

    public override void Refresh()
    {
        _screen.IsChecked = _host.Core.ScreenAccess == ScreenAccess.Allowed;
        _screenState.Text = T["app.screen." + _host.Core.ScreenAccess switch { ScreenAccess.Allowed => "allowed", ScreenAccess.Off => "off", _ => "not_asked" }];
        _modes[(int)_host.Core.Permission].IsChecked = true;
        _list.Children.Clear();
        foreach (var group in new[] { "wechat", "password", "bank" })
        {
            var of = Rules.All.Where(r => r.Group == group).ToList();
            var kinds = string.Join(T.English ? ", " : "、", of.Select(r => r.Kind).Distinct().Order().Select(k => T["app.rule." + k.ToString().ToLowerInvariant()]));
            _list.Children.Add(RuleGroupWindow.RuleRow(T.Format("app.rule.count", T["app.rule.group." + group], of.Count), null, () => { new RuleGroupWindow(Rules, group) { Owner = Owner }.ShowDialog(); Refresh(); }, kinds));
        }
        _list.Children.Add(RuleGroupWindow.RuleRow(T["app.rule.own"], null, null, T["app.rule.own_kind"]));
        foreach (var r in Rules.All.Where(r => r.Group is not ("wechat" or "password" or "bank")))
        {
            var name = r.Pattern.ToLowerInvariant() switch { "notepad" => T["app.rule.notepad"], "calc" or "win32calc" or "calculatorapp" or "calculator" => T["app.rule.calc"], _ => "" };
            _list.Children.Add(RuleGroupWindow.RuleRow(name.Length > 0 ? $"{name}（{r.Pattern}）" : r.Pattern, r, () => Edit(r)));
        }
    }
}

/// <summary>游戏：说明能做什么，管理允许按键的游戏。</summary>
internal sealed class GamePage : SettingsPage
{
    private readonly GameTool _games;
    private readonly StackPanel _list = new();

    public GamePage(AppHost host)
    {
        _games = host.Games;
        Add(Form.Head("app.game.can", true), Form.Label("app.game.can_1"), Form.Label("app.game.can_2", margin: new(0, 8, 0, 0)), Form.Label("app.game.can_3", margin: new(0, 8, 0, 0)));
        Add(Form.Warning(Form.Label("app.game.limits")));
        Add(Form.Head("app.game.allowed"), Form.Note("app.game.allowed_note", 0), _list);
    }

    public override void Refresh()
    {
        _list.Children.Clear();
        foreach (var g in _games.Allowed)
        {
            var name = Form.Label();
            name.Text = g;
            _list.Children.Add(Form.Row(name, 260, Form.Button("app.game.forget", () => { _games.Forget(g); Refresh(); }, "Omni.Soft")));
        }
        if (_list.Children.Count == 0) _list.Children.Add(Form.Note("app.game.none", 12));
    }
}

/// <summary>隐私：说明保存什么，历史的保留和删除。</summary>
internal sealed class PrivacyPage : SettingsPage
{
    private readonly AppHost _host;
    private readonly Border _days;
    private readonly TextBlock _where = Form.Note();

    public PrivacyPage(AppHost host)
    {
        _host = host;
        var s = host.Core.Settings;
        Add(Form.Head("app.privacy.data", true));
        for (int i = 1; i <= 5; i++) Add(Form.Label("app.privacy." + i, margin: new(0, 0, 0, 8)));
        _days = Form.Segments("app.privacy.keep", [("0", "app.privacy.forever"), ("30", "app.privacy.30"), ("90", "app.privacy.90"), ("365", "app.privacy.365")],
            () => s.Get(AppKeys.HistoryDays, 0).ToString(), v => s.Set(AppKeys.HistoryDays, int.Parse(v)), 104);
        var delete = Form.Button("ui.history.delete_all", DeleteAll);
        delete.SetResourceReference(Control.ForegroundProperty, ThemeKeys.Danger);
        Add(Form.Head("ui.history"), Form.Row("app.privacy.keep", 150, _days), Form.Note("app.privacy.keep_note", 0), Form.Buttons(Form.Button("app.privacy.view", host.Ui.ShowHistory), delete));
        Add(Form.Head("app.privacy.folder"), _where, Form.Buttons(Form.Button("app.privacy.open", () => Process.Start(new ProcessStartInfo(host.Core.Db.DataDir) { UseShellExecute = true })?.Dispose())));
    }

    private void DeleteAll()
    {
        if (Owner is { } w && AskWindow.Ask(w, T["ui.history.ask_all"], T["ui.history.ask_text"], T["ui.history.delete_all"])) _host.Core.History.DeleteBefore(DateTimeOffset.UtcNow.AddMinutes(1));
    }

    public override void Refresh()
    {
        Form.Select(_days, _host.Core.Settings.Get(AppKeys.HistoryDays, 0).ToString());
        _where.Text = _host.Core.Db.DataDir;
    }
}

internal sealed class AboutPage : SettingsPage
{
    private readonly TextBlock _version = Form.Label();

    public AboutPage(AppHost host)
    {
        var name = Form.Label(size: 24, bold: true);
        name.Text = "OmniPilot";
        void File(string file, string key) => new TextWindow(key, Read(file)) { Owner = Owner }.Show();
        Add(name, _version, Form.Label("app.about.what", margin: new(0, 14, 0, 0)), Form.Label("app.about.license", margin: new(0, 14, 0, 0)), Form.Note("app.about.not"),
            Form.Buttons(Form.Button("app.about.mit", () => File("LICENSE.txt", "app.about.mit")), Form.Button("app.about.third", () => File("THIRD-PARTY-NOTICES.txt", "app.about.third"))));
    }

    internal static string Read(string file) => System.IO.File.Exists(Path.Combine(AppContext.BaseDirectory, file)) ? System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)) : T.Format("app.about.missing", file);

    public override void Refresh() => _version.Text = T.Format("app.about.version", typeof(AppHost).Assembly.GetName().Version!.ToString(3));
}
