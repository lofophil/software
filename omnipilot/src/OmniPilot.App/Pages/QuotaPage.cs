using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Quota;
using OmniPilot.Engine.Sources;
using OmniPilot.UI;

namespace OmniPilot.App.Pages;

/// <summary>额度和费用。</summary>
internal sealed class QuotaPage : SettingsPage
{
    internal static readonly string[] Providers = ["openai", "claude", "qwen", "deepseek"];

    private readonly AppHost _host;
    private readonly Border _source, _provider;
    private readonly Dictionary<string, (TextBlock State, StackPanel Limits, Button Check)> _subs = [];
    private readonly Dictionary<string, (TextBlock State, Button Set, Button Delete)> _apis = [];
    private readonly TextBlock _now = Form.Note(), _day = Form.Label(), _month = Form.Label();
    private readonly CheckBox _backup;
    private readonly Grid _region;
    private EngineServices E => _host.Engine;
    private ISettings S => _host.Core.Settings;

    public QuotaPage(AppHost host)
    {
        _host = host;
        _source = Form.Segments("app.quota.first", [("codex", "ui.source.codex"), ("claude_code", "ui.source.claude"), ("api", "ui.source.api")], () => S.Get(EngineKeys.Source, SourceIds.Codex), v => S.Set(EngineKeys.Source, v), 130);
        Add(Form.Head("app.quota.first", true), _source, _now, Form.Note("app.quota.one_is_enough", 2));

        foreach (var id in SourceIds.Subscriptions)
        {
            var state = Form.Label();
            var limits = new StackPanel { Margin = new(0, 6, 0, 0) };
            var check = Form.Button("ui.quota.recheck", () => _ = _host.CheckSourcesAsync(id, true), margin: new(0));
            DockPanel.SetDock(check, Dock.Right);
            var title = Form.Head();
            title.SetBinding(TextBlock.TextProperty, Form.Text(id == SourceIds.Codex ? "app.quota.codex" : "app.quota.claude"));
            Add(new DockPanel { Children = { check, title } }, state, limits);
            check.VerticalAlignment = VerticalAlignment.Bottom;
            check.Margin = new(0, 0, 0, 8);
            _subs[id] = (state, limits, check);
        }
        Add(Form.Note("app.quota.account_note", 12));
        Add(new Border { Height = 16 }, Form.Row("app.quota.reserve", 150, Form.Number("app.quota.reserve", 90, () => S.Get(EngineKeys.Reserve, 0.0), v => S.Set(EngineKeys.Reserve, v), 100, "0.#"), Form.Label("app.quota.percent")), Form.Note("app.quota.reserve_note", 0));

        _backup = Form.Switch("app.api.backup", () => S.Get(EngineKeys.ApiEnabled, true), v => S.Set(EngineKeys.ApiEnabled, v));
        _provider = Form.Segments("app.api.use", [("openai", "app.api.openai"), ("claude", "app.api.claude"), ("qwen", "app.api.qwen"), ("deepseek", "app.api.deepseek")],
            () => S.Get(EngineKeys.ApiProvider, "openai"), v => S.Set(EngineKeys.ApiProvider, v));
        Add(Form.Head("app.api"), Form.Row("app.api.backup", 260, _backup), Form.Row("app.api.use", 150, _provider));
        Add(Form.Label("app.api.keys", bold: true, margin: new(0, 14, 0, 4)));
        foreach (var p in Providers)
        {
            var state = Form.Label(muted: true);
            state.Width = 250;
            var set = Form.Button(null, () => { new KeyWindow(E.Vault, p) { Owner = Owner }.ShowDialog(); Refresh(); });
            var delete = Form.Button("app.delete", () => DeleteKey(p));
            Add(Form.Row("app.api." + p, 150, state, set, delete));
            _apis[p] = (state, set, delete);
        }
        Add(Form.Note("app.api.keys_note", 2));
        var region = Form.Segments("app.qwen.region", [("beijing", "app.qwen.beijing"), ("singapore", "app.qwen.singapore")], () => S.Get(EngineKeys.QwenRegion, "beijing"), v => S.Set(EngineKeys.QwenRegion, v));
        _region = Form.Row("app.qwen.region", 150, region, new Border { Width = 14 }, Form.Field("app.qwen.workspace", 220, () => S.Get(EngineKeys.QwenWorkspace, ""), v => { S.Set(EngineKeys.QwenWorkspace, v); return true; }, hintKey: "app.qwen.workspace"));
        Add(_region);

        TextBlock Of(string key) => Form.Label(key, true, 13, margin: new(0, 0, 8, 0));
        TextBox Limit(string name, string key, double def) => Form.Number(name, 90, () => S.Get(key, def), v => S.Set(key, v), 100000, "0.00");
        Add(Form.Row("app.limit", 150, Of("app.limit.task"), Limit("app.limit.task", EngineKeys.LimitTask, 1), Of("app.limit.day"), Limit("app.limit.day", EngineKeys.LimitDay, 5), Of("app.limit.month"), Limit("app.limit.month", EngineKeys.LimitMonth, 0)),
            Form.Note("app.limit.note", 0));

        Add(Form.Head("app.spent"), Form.Row("app.spent.day", 150, _day), Form.Row("app.spent.month", 150, _month, new Border { Width = 24 }, Form.Button("app.prices", () => new PriceWindow(S) { Owner = Owner }.ShowDialog())));
        Add(Form.Head("app.switch"), Form.Note("app.switch.1", 0), Form.Note("app.switch.2"), Form.Note("app.switch.3"));
    }

    private void DeleteKey(string provider)
    {
        if (Owner is not { } w || !AskWindow.Ask(w, T.Format("app.key.delete_ask", T["app.api." + provider]), T["app.key.delete_text"], T["app.delete"])) return;
        try { E.Vault.Delete(provider); }
        catch (Win32Exception e) { CoreLog.Error("不能删除密钥", e); }
        Refresh();
    }

    public override void Refresh()
    {
        var r = E.Router.State;
        Form.Select(_source, S.Get(EngineKeys.Source, SourceIds.Codex));
        Form.Select(_provider, S.Get(EngineKeys.ApiProvider, "openai"));
        _backup.IsChecked = S.Get(EngineKeys.ApiEnabled, true);
        _now.Text = r.Active.Length > 0 && !E.Router.Usable ? T.Format("ui.quota.unusable", E.Router.Name(r.Active)) + (T.English ? ". " : "。") + T["ui.quota.basics"]
            : r.Active.Length > 0 ? T.Format("ui.quota.now", E.Router.Name(r.Active)) : T[r.Waiting == WaitReason.NoKey ? "app.quota.no_key" : "app.quota.wait"];

        foreach (var (id, (state, limits, check)) in _subs)
        {
            var h = E.Router.Health(id);
            bool busy = _host.IsChecking(id);
            check.IsEnabled = !busy;
            state.Text = busy ? T["app.quota.checking"] : h switch
            {
                null => T["app.quota.unchecked"],
                { Ready: true, Note.Length: > 0 } => T.Again(h.Note),
                { Ready: true } => T.Format("app.quota.ready", h.Plan.Length > 0 ? h.Plan : "–", h.Models.Count),
                _ => T.Again(h.Message),
            };
            if (!busy && h is { Ready: true, Account.Length: > 0 }) state.Text += "\n" + T.Format("ui.quota.account", h.Account);
            // 没有选用的来源没有安装，不算出错
            state.Color(busy || h is null || h is { Ready: true, Note.Length: > 0 } || h.Problem == FailKind.NotFound && r.Selected != id ? ThemeKeys.TextMuted : h.Ready ? ThemeKeys.Success : ThemeKeys.Danger);
            limits.Children.Clear();
            foreach (var l in E.Router.Limits(id)) limits.Children.Add(LimitRow(l));
            if (limits.Children.Count == 0 && h is { Ready: true }) limits.Children.Add(Form.Note("ui.quota.unknown", 0));
        }

        foreach (var (p, (state, set, delete)) in _apis)
        {
            bool has;
            try { has = E.Vault.Has(p); }
            catch (Win32Exception e) { CoreLog.Error("不能读取凭据管理器", e); has = false; }
            state.Text = T[has ? "app.key.saved" : "app.key.none"];
            set.Content = T[has ? "app.key.replace" : "app.key.fill"];
            AutomationProperties.SetName(set, $"{set.Content} {T["app.api." + p]}");
            delete.Show(has);
        }
        _region.Show(S.Get(EngineKeys.ApiProvider, "openai") == "qwen");

        var b = E.Budget.Read(0);
        string Spent(double used, double limit) => Form.Money(used) + (limit > 0 ? T.Format("app.spent.limit", Form.Money(limit)) : T["app.spent.no_limit"]);
        (_day.Text, _month.Text) = (Spent(b.Day, b.DayLimit), Spent(b.Month, b.MonthLimit));
    }

    private static Grid LimitRow(LimitWindow l)
    {
        var name = Form.Label(l.Kind switch { "5h" => "ui.quota.5h", "week" => "ui.quota.week", _ => "ui.quota.other" });
        var bar = new ProgressBar { Width = 300, Value = l.RemainingPercent, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(bar, name.Text);
        var left = Form.Label(bold: true, margin: new(18, 0, 18, 0));
        left.Text = T.Format("ui.quota.left", Math.Floor(l.RemainingPercent));
        var reset = Form.Label(muted: true, size: 13);
        if (l.ResetsAt is { } at) reset.Text = T.Format("ui.quota.reset", at.ToLocalTime().ToString("MM-dd HH:mm"));
        var row = Form.Row(name, 150, bar, left, reset);
        row.MinHeight = 26;
        row.Margin = new(0, 2, 0, 2);
        return row;
    }
}
