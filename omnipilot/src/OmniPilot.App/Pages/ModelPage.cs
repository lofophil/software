using System.Windows;
using System.Windows.Controls;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.UI;

namespace OmniPilot.App.Pages;

/// <summary>模型：快速和高级模型、思考强度、程序位置。</summary>
internal sealed class ModelPage : SettingsPage
{
    private readonly AppHost _host;
    private readonly List<(string Source, string Setting, string Default, ComboBox Box)> _subs = [];
    private readonly List<(string Setting, string Default, ComboBox Box)> _efforts = [];
    private readonly List<(string Provider, ModelTier Tier, TextBox Box)> _apis = [];
    private readonly TextBlock _unread = Form.Note("app.model.unread"), _noPrice = Form.Label(size: 13);
    private readonly Border _noPriceBox;
    private readonly CheckBox _fast;
    private ISettings S => _host.Core.Settings;

    public ModelPage(AppHost host)
    {
        _host = host;
        Add(Form.Head("app.model.sub", true), Form.Note("app.model.tiers", 0), Header());
        ComboBox Sub(string source, string setting, string def) { var c = Form.Combo(source == SourceIds.Codex ? "ui.source.codex" : "ui.source.claude", 230, v => S.Set(setting, v)); _subs.Add((source, setting, def, c)); return c; }
        ComboBox Effort(string setting, string def) { var c = Form.Combo("app.model.effort", 230, v => S.Set(setting, v)); _efforts.Add((setting, def, c)); return c; }
        Add(Form.Row("ui.source.codex", 150, Sub(SourceIds.Codex, EngineKeys.CodexFast, ""), Sub(SourceIds.Codex, EngineKeys.CodexStrong, "")),
            Form.Row("ui.source.claude", 150, Sub(SourceIds.ClaudeCode, EngineKeys.ClaudeFast, ""), Sub(SourceIds.ClaudeCode, EngineKeys.ClaudeStrong, "")),
            Form.Row("app.model.effort", 150, Effort(EngineKeys.EffortFast, "low"), Effort(EngineKeys.EffortStrong, "high")), _unread);
        _fast = Form.Switch("app.model.fast_mode", () => S.Get(EngineKeys.FastMode, false), v => S.Set(EngineKeys.FastMode, v));
        Add(Form.Row("app.model.fast_mode", 150, _fast), Form.Note("app.model.fast_note", 0));

        Add(Form.Head("app.model.api"), Form.Note("app.model.api_note", 0), Header());
        foreach (var p in QuotaPage.Providers)
        {
            TextBox Model(ModelTier tier)
            {
                var key = EngineKeys.ApiModel(p, tier);
                var f = Form.Field("app.api." + p, 230, () => S.Get(key, ""), v => { S.Set(key, v); Refresh(); return true; }, EngineKeys.DefaultApiModel(p, tier));
                f.ToolTip = string.Join("\n", PriceTable.Models(p));
                _apis.Add((p, tier, f));
                return f;
            }
            Add(Form.Row("app.api." + p, 150, Model(ModelTier.Fast), Model(ModelTier.Strong)));
        }
        _noPriceBox = Form.Warning(_noPrice);
        Add(_noPriceBox, Form.Buttons(Form.Button("app.prices", OpenPrices)));

        Add(Form.Head("app.model.path"), Form.Note("app.model.path_note", 0));
        foreach (var (id, key, name) in new[] { (SourceIds.Codex, EngineKeys.CodexPath, "ui.source.codex"), (SourceIds.ClaudeCode, EngineKeys.ClaudePath, "ui.source.claude") })
        {
            var f = Form.Field(name, 340, () => S.Get(key, ""), v => { _ = ChooseAsync(id, v); return true; }, hintKey: "app.model.auto");
            var clear = Form.Button("app.model.auto", () => _ = ChooseAsync(id, ""), margin: new(0));
            Add(Form.Row(name, 150, f, Form.Button("app.browse_folder", () =>
            {
                var d = new Microsoft.Win32.OpenFolderDialog();
                if (d.ShowDialog(Owner) == true) _ = ChooseAsync(id, d.FolderName);
            }), Form.Button("app.browse", () =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "*.exe;*.cmd|*.exe;*.cmd", CheckFileExists = true };
                if (d.ShowDialog(Owner) == true) _ = ChooseAsync(id, d.FileName);
            }), clear));
            var p = _places[id] = new(key, f, clear, Form.Note(), Form.Note().Color(ThemeKeys.Danger));
            Add(p.Rejected, p.Used);
        }
    }

    private sealed record Place(string Setting, TextBox Box, Button Clear, TextBlock Used, TextBlock Rejected)
    {
        /// <summary>第几次选择。查找较慢时，后一次选择优先。</summary>
        public int Turn;
        public bool Searching;
        /// <summary>里面没有程序、所以没有保存的位置；没有时为空。</summary>
        public string Wrong = "";
        /// <summary>刚保存了新位置，引擎还没有给出新的检查结果；Before 是原来的结果。</summary>
        public bool Waiting;
        public SourceHealth? Before;
    }

    private readonly Dictionary<string, Place> _places = [];

    /// <summary>
    /// 选择程序的位置：文件夹、命令程序、桌面版的界面程序或 npm 脚本都可以，空白为自动查找。里面确实有程序才保存，引擎随后自己检查。
    /// </summary>
    internal async Task ChooseAsync(string id, string typed)
    {
        var p = _places[id];
        int turn = ++p.Turn;
        // 界面上显示的位置用变量代替用户文件夹，所以也接受这种写法
        var path = Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"').Trim());
        (p.Wrong, p.Searching) = ("", path.Length > 0);
        Refresh();
        if (path.Length > 0)
        {
            bool found = false;
            // 文件夹可能很大，不能在界面线程中查找
            try { found = Path.IsPathFullyQualified(path) && await Task.Run(() => (id == SourceIds.Codex ? ProgramLocator.Codex(path, _host.Engine.Places) : ProgramLocator.Claude(path, _host.Engine.Places)).Count > 0); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { CoreLog.Error("不能查看选择的位置", e); }
            if (turn != p.Turn || _host.Exiting) return;
            p.Searching = false;
            if (!found) p.Wrong = path;
        }
        if (p.Wrong.Length == 0 && S.Get(p.Setting, "") != path)
        {
            (p.Before, p.Waiting) = (_host.Engine.Router.Health(id), true);
            S.Set(p.Setting, path);
        }
        p.Box.Text = S.Get(p.Setting, "");
        Refresh();
    }

    /// <summary>正在使用哪一份程序。自动查找时用户看不到路径，要写出来；没有找到时写明怎么办。</summary>
    private string Used(string id, Place p, SourceHealth? h)
    {
        if (p.Searching) return T["app.model.path_searching"];
        if (p.Waiting || _host.IsChecking(id)) return T["app.model.program_checking"];
        if (h is null) return T["app.model.program_unread"];
        if (h.Program.Length > 0) return T.Format(h.Ready ? "app.model.program" : "app.model.program_bad", h.Program);
        // 只用另一种来源的人不需要安装它
        if (h.Problem == FailKind.NotFound && S.Get(p.Setting, "").Length == 0 && _host.Engine.Router.State.Selected != id) return T.Format("app.model.program_unneeded", _host.Engine.Router.Name(id));
        return h.Message.Length > 0 ? T.Again(h.Message) : T["app.model.program_none"];
    }

    /// <summary>两列的标题：快速模型、高级模型。</summary>
    private static Grid Header()
    {
        TextBlock H(string key) { var t = Form.Label(key, true, 13); t.Width = 240; return t; }
        var g = Form.Row(Form.Label(), 150, H("app.model.fast"), H("app.model.strong"));
        g.MinHeight = 22;
        g.Margin = new(0, 10, 0, 0);
        return g;
    }

    private IEnumerable<(string Provider, string Model)> WithoutPrice => _apis.Select(a => (a.Provider, Model: EngineKeys.ModelFor(S, a.Provider, a.Tier))).Where(a => PriceTable.Find(S, a.Provider, a.Model) is null).Distinct();

    private void OpenPrices()
    {
        var (p, m) = WithoutPrice.FirstOrDefault();
        new PriceWindow(S, p ?? "openai", m ?? "") { Owner = Owner }.ShowDialog();
        Refresh();
    }

    public override void Refresh()
    {
        var efforts = new List<string> { "low", "medium", "high" };
        foreach (var (source, setting, def, box) in _subs)
        {
            var models = _host.Engine.Router.Health(source)?.Models ?? [];
            efforts.AddRange(models.SelectMany(m => m.Efforts).Where(e => !efforts.Contains(e)).Distinct());
            box.IsEnabled = _host.Engine.Router.Health(source)?.Problem != FailKind.NotFound;
            Form.Fill(box, [new("", T["app.model.default"]), .. models.Select(m => new Form.Choice(m.Id, m.Name))], S.Get(setting, def));
        }
        foreach (var (setting, def, box) in _efforts) Form.Fill(box, efforts.Select(e => new Form.Choice(e, e is "low" or "medium" or "high" ? T["app.effort." + e] : e)), S.Get(setting, def));
        // 没有安装的来源，不用提醒去读它的模型
        _unread.Show(SourceIds.Subscriptions.Select(_host.Engine.Router.Health).Any(h => h?.Problem != FailKind.NotFound && (h?.Models.Count ?? 0) == 0));
        foreach (var (source, p) in _places)
        {
            var h = _host.Engine.Router.Health(source);
            if (p.Waiting && !ReferenceEquals(h, p.Before)) (p.Waiting, p.Before) = (false, null);
            p.Used.Text = Used(source, p, h);
            p.Rejected.Text = p.Wrong.Length > 0 ? T.Format("app.model.path_wrong", ProgramLocator.Short(p.Wrong), _host.Engine.Router.Name(source)) : "";
            p.Rejected.Show(p.Wrong.Length > 0);
            p.Clear.Show(S.Get(p.Setting, "").Length > 0);
        }
        _fast.IsChecked = S.Get(EngineKeys.FastMode, false);
        var missing = WithoutPrice.Select(a => a.Model).ToList();
        _noPrice.Text = T.Format("app.model.no_price", string.Join(T.English ? ", " : "、", missing));
        _noPriceBox.Show(missing.Count > 0);
    }
}
