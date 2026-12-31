using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Engine;
using OmniPilot.Engine.Secrets;
using OmniPilot.Engine.Sources;
using OmniPilot.UI;

namespace OmniPilot.App.Pages;

/// <summary>填写或更换 API 密钥。内容只交给凭据管理器，不显示、不记录；关闭时清空。</summary>
internal sealed class KeyWindow : ThemedWindow
{
    private readonly IKeyVault _vault;
    private readonly string _provider;
    private readonly TextBlock _error = Form.Note(top: 10);
    internal PasswordBox Box { get; } = new() { MaxLength = 1000 };

    public KeyWindow(IKeyVault vault, string provider)
    {
        (_vault, _provider) = (vault, provider);
        Box.SetResourceReference(StyleProperty, "Omni.Password");
        Box.SetBinding(AutomationProperties.NameProperty, Form.Text("app.key.title"));
        var name = Form.Label("app.api." + provider, bold: true, margin: new(0, 0, 0, 10));
        Form.Dialog(this, null, "app.key.title", 520, name, Box, Form.Note("app.api.keys_note", 10), _error.Color(ThemeKeys.Danger),
            Form.Buttons(Form.Button("app.save", () => Save(), "Omni.Primary"), Form.Button("ui.cancel", Close)));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _error.Show(false);
        Box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Save(); };
        Loaded += (_, _) => Box.Focus();
        Closed += (_, _) => Box.Clear();
    }

    internal bool Save()
    {
        try
        {
            _vault.Save(_provider, Box.Password);
            Box.Clear();
            Close();
            return true;
        }
        catch (ArgumentException) { _error.Text = Texts.Current["app.key.bad"]; }
        catch (Win32Exception e) { CoreLog.Error("不能保存密钥", e); _error.Text = Texts.Current["app.key.failed"]; }
        _error.Show(true);
        return false;
    }
}

/// <summary>价格表：软件自带的价格，和用户为其他模型填写的价格。</summary>
internal sealed class PriceWindow : ThemedWindow
{
    private readonly ISettings _settings;
    private readonly Grid _table = new();
    private readonly TextBox _model, _in, _cached, _out;
    private readonly ComboBox _provider;
    private readonly CheckBox _vision = new();
    private readonly TextBlock _error = Form.Note(top: 8);
    private string _chosen = "openai";
    private static Texts T => Texts.Current;

    public PriceWindow(ISettings settings, string provider = "openai", string model = "")
    {
        (_settings, _chosen) = (settings, provider);
        _provider = Form.Combo("app.price.provider", 120, v => _chosen = v);
        Form.Fill(_provider, QuotaPage.Providers.Select(p => new Form.Choice(p, T["app.api." + p])), provider);
        TextBox Box(string key, double width) { var b = new TextBox { Width = width, Margin = new(0, 0, 10, 0) }; b.Tag = T[key]; AutomationProperties.SetName(b, T[key]); return b; }
        (_model, _in, _cached, _out) = (Box("app.price.model", 220), Box("app.price.in", 90), Box("app.price.cached", 90), Box("app.price.out", 90));
        _model.Text = model;
        _vision.SetBinding(ContentControl.ContentProperty, Form.Text("app.price.vision"));
        var scroll = new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _table, Focusable = false };
        var note = Form.Note(top: 0);
        note.Text = T.Format("app.price.note", PriceTable.Date);
        note.Margin = new(0, 0, 0, 12);
        Form.Dialog(this, null, "app.prices", 860, note, scroll, Form.Label("app.price.add", bold: true, margin: new(0, 20, 0, 8)),
            new WrapPanel { Children = { _provider, _model, _in, _cached, _out, _vision } }, _error.Color(ThemeKeys.Danger),
            Form.Buttons(Form.Button("app.price.save", () => Save(), "Omni.Primary"), Form.Button("app.close", Close)));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _error.Show(false);
        Fill();
    }

    private Dictionary<string, Price> Own => _settings.Get(EngineKeys.Prices, new Dictionary<string, Price>());

    private void Fill()
    {
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        _table.ColumnDefinitions.Clear();
        foreach (var w in new[] { 2.6, 1, 1, 1, 1 }) _table.ColumnDefinitions.Add(new() { Width = new(w, GridUnitType.Star) });
        void Row(bool head, UIElement? last, params string[] cells)
        {
            int row = _table.RowDefinitions.Count;
            _table.RowDefinitions.Add(new() { MinHeight = 32 });
            for (int i = 0; i < cells.Length; i++)
            {
                var t = Form.Label(muted: head, size: head ? 13 : 14);
                t.Text = cells[i];
                Grid.SetRow(t, row); Grid.SetColumn(t, i);
                _table.Children.Add(t);
            }
            if (last is null) return;
            Grid.SetRow(last, row); Grid.SetColumn(last, 4);
            _table.Children.Add(last);
        }
        Row(true, null, T["app.price.model"], T["app.price.in"], T["app.price.cached"], T["app.price.out"]);
        string N(double v) => "$" + v.ToString("0.####", CultureInfo.InvariantCulture);
        var own = Own;
        foreach (var p in QuotaPage.Providers)
            foreach (var m in PriceTable.Models(p).Where(m => !own.ContainsKey(p + "/" + m)))
                if (PriceTable.Find(_settings, p, m) is { } x) Row(false, null, $"{T["app.api." + p]}  {m}", N(x.In), N(x.Cached), N(x.Out));
        foreach (var (key, x) in own)
        {
            var parts = key.Split('/', 2);
            Row(false, Form.Button("app.delete", () => { var o = Own; o.Remove(key); _settings.Set(EngineKeys.Prices, o); Fill(); }, "Omni.Soft", new(0, 2, 12, 2)), $"{T["app.api." + parts[0]]}  {parts[^1]}  {T["app.price.own"]}", N(x.In), N(x.Cached), N(x.Out));
        }
    }

    internal bool Save(string? model = null, string? @in = null, string? @out = null)
    {
        if (model is not null) (_model.Text, _in.Text, _out.Text) = (model, @in, @out);
        bool Read(TextBox b, double min, out double v) => double.TryParse(b.Text.Trim().TrimStart('$'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v) && v >= min && v <= 10000;
        // 输出价为 0 时费用上限不起作用，所以不接受；没有填缓存价时按输入价计算
        bool ok = Read(_in, 0, out var i) & Read(_out, 0.0001, out var o) && _model.Text.Trim() is { Length: > 0 and < 120 };
        double c = i;
        if (_cached.Text.Trim().Length > 0) ok &= Read(_cached, 0, out c);
        _error.Text = ok ? "" : T["app.price.bad"];
        _error.Show(!ok);
        if (!ok) return false;
        var own = Own;
        own[_chosen + "/" + _model.Text.Trim()] = new(i, c, o) { Vision = _vision.IsChecked == true };
        _settings.Set(EngineKeys.Prices, own);
        foreach (var b in new[] { _model, _in, _cached, _out }) b.Text = "";
        Fill();
        return true;
    }
}

/// <summary>添加或修改一条软件规则。</summary>
internal sealed class RuleWindow : ThemedWindow
{
    private readonly IAppRules _rules;
    private readonly AppRule? _old;
    private readonly string _group;
    private readonly TextBlock _error = Form.Note(top: 8), _hint = Form.Note();
    internal TextBox Pattern { get; } = new();
    internal AppRuleKind Kind { get; set; }
    internal bool Allow { get; set; }

    /// <param name="old">要修改的规则；为 null 时添加。</param>
    public RuleWindow(IAppRules rules, AppRule? old, string group = "user", string pattern = "")
    {
        (_rules, _old, _group) = (rules, old, old?.Group ?? group);
        (Kind, Allow, Pattern.Text, Pattern.MaxLength) = (old?.Kind ?? AppRuleKind.Process, old?.Allow ?? false, old?.Pattern ?? pattern, 200);
        Pattern.SetBinding(AutomationProperties.NameProperty, Form.Text("app.rule.pattern"));
        var kind = Form.Segments("app.rule.kind", [("Process", "app.rule.process"), ("Title", "app.rule.title"), ("Url", "app.rule.url")], () => Kind.ToString(), v => { Kind = Enum.Parse<AppRuleKind>(v); Hint(); }, 126);
        var buttons = Form.Buttons(Form.Button("app.save", () => Save(), "Omni.Primary"), Form.Button("ui.cancel", Close));
        if (old is not null)
        {
            var delete = Form.Button("app.delete", () => Delete());
            delete.SetResourceReference(ForegroundProperty, ThemeKeys.Danger);
            buttons.Children.Add(delete);
        }
        Form.Dialog(this, null, old is null ? "app.rule.add" : "app.rule.edit", 560, Form.Row("app.rule.kind", 110, kind), Form.Label("app.rule.pattern", margin: new(0, 10, 0, 6)), Pattern, _hint,
            Form.Row("app.rule.rule", 110, Form.Segments("app.rule.rule", [("no", "app.rule.deny"), ("yes", "app.rule.allow")], () => Allow ? "yes" : "no", v => Allow = v == "yes", 104)),
            Form.Note("app.rule.allow_note", 2), _error.Color(ThemeKeys.Danger), buttons);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _error.Show(false);
        Hint();
        Loaded += (_, _) => Pattern.Focus();
    }

    private void Hint() => _hint.Text = Texts.Current["app.rule.hint_" + Kind.ToString().ToLowerInvariant()];

    internal bool Save()
    {
        var p = Pattern.Text.Trim();
        bool any = p.Trim('*', '?', '.', ' ').Length == 0;
        // “允许 *”会让按标题识别的保护全部失效
        if (any || Allow && Kind == AppRuleKind.Process && p.Contains('*') && p.Replace("*", "").Length < 3)
        {
            _error.Text = Texts.Current["app.rule.bad"];
            _error.Show(true);
            return false;
        }
        if (_old is null) _rules.Add(Kind, p, Allow, _group); else _rules.Update(_old with { Kind = Kind, Pattern = p, Allow = Allow });
        Close();
        return true;
    }

    private void Delete()
    {
        if (_old is null) return;
        if (!_old.Allow && !AskWindow.Ask(this, Texts.Current.Format("app.rule.delete_ask", _old.Pattern), Texts.Current["app.rule.delete_text"], Texts.Current["app.delete"])) return;
        _rules.Delete(_old.Id);
        Close();
    }
}

/// <summary>一组规则，例如全部银行和支付软件。</summary>
internal sealed class RuleGroupWindow : ThemedWindow
{
    private readonly IAppRules _rules;
    private readonly string _group;
    private readonly StackPanel _list = new();

    public RuleGroupWindow(IAppRules rules, string group)
    {
        (_rules, _group) = (rules, group);
        Form.Dialog(this, null, "app.rule.group." + group, 620, new ScrollViewer { MaxHeight = 460, Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false },
            Form.Buttons(Form.Button("app.rule.add", () => Edit(null)), Form.Button("app.close", Close, "Omni.Primary")));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Fill();
    }

    private void Edit(AppRule? r) { new RuleWindow(_rules, r, _group) { Owner = this }.ShowDialog(); Fill(); }

    private void Fill()
    {
        _list.Children.Clear();
        foreach (var r in _rules.All.Where(r => r.Group == _group)) _list.Children.Add(RuleRow(r.Pattern, r, () => Edit(r)));
    }

    /// <summary>名称、识别方式、规则和“修改”。r 为 null 表示固定的一行。</summary>
    internal static Grid RuleRow(string name, AppRule? r, Action? edit, string? kinds = null)
    {
        var t = Texts.Current;
        var g = new Grid { MinHeight = 44, ColumnDefinitions = { new() { Width = new(5, GridUnitType.Star) }, new() { Width = new(3, GridUnitType.Star) }, new() { Width = new(76) }, new() { Width = GridLength.Auto, MinWidth = 90 } } };
        var n = Form.Label();
        n.Text = name;
        var k = Form.Label(muted: true, size: 13, margin: new(8, 4, 16, 4)); // 英文较长，和右边的标记留出距离
        k.Text = kinds ?? t["app.rule." + r!.Kind.ToString().ToLowerInvariant()];
        bool allow = r?.Allow ?? false;
        var tag = Form.Tag(t[allow ? "app.rule.allow" : "app.rule.deny"], allow ? ThemeKeys.Success : ThemeKeys.Danger, allow ? ThemeKeys.AccentSoft : ThemeKeys.DangerSoft);
        UIElement last;
        if (edit is null) { var f = Form.Label("app.rule.fixed", true, 13); f.HorizontalAlignment = HorizontalAlignment.Right; last = f; }
        else { var b = Form.Button("app.edit", edit, "Omni.Soft", new(0)); b.HorizontalAlignment = HorizontalAlignment.Right; AutomationProperties.SetName(b, $"{t["app.edit"]} {name}"); last = b; }
        Grid.SetColumn(k, 1); Grid.SetColumn(tag, 2); Grid.SetColumn(last, 3);
        var line = Form.Line();
        line.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumnSpan(line, 4);
        foreach (var e in new[] { n, k, tag, last, line }) g.Children.Add(e);
        return g;
    }
}

/// <summary>从打开的窗口中选择一个软件。</summary>
internal sealed class PickWindow : ThemedWindow
{
    private sealed record Item(string Process, string Text) { public override string ToString() => Text; }
    private readonly ListBox _list = new() { MaxHeight = 420 };
    public string? Process { get; private set; }

    public PickWindow()
    {
        _list.ItemsSource = WindowService.TopLevel().Where(w => !w.IsOwn && w.Title.Length > 0 && w.Process.Length > 0 && !WindowService.IsShell(w)).DistinctBy(w => w.Process)
            .Select(w => new Item(w.Process, $"{w.Process}  {(w.Title.Length > 50 ? w.Title[..50] + "…" : w.Title)}")).ToList();
        _list.SetBinding(AutomationProperties.NameProperty, Form.Text("app.rule.pick"));
        _list.MouseDoubleClick += (_, _) => Choose();
        Form.Dialog(this, null, "app.rule.pick", 620, _list, Form.Buttons(Form.Button("app.choose", Choose, "Omni.Primary"), Form.Button("ui.cancel", Close)));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    private void Choose()
    {
        if (_list.SelectedItem is not Item i) return;
        Process = i.Process;
        DialogResult = true;
    }
}

/// <summary>显示许可文字。</summary>
internal sealed class TextWindow : ThemedWindow
{
    public TextWindow(string titleKey, string text)
    {
        SetBinding(TitleProperty, Form.Text(titleKey));
        (Width, Height, MinWidth, MinHeight, WindowStartupLocation) = (820, 640, 420, 300, WindowStartupLocation.CenterOwner);
        var box = new TextBox { Text = text, FontSize = 13, Margin = new(24, 20, 16, 20) };
        box.SetResourceReference(StyleProperty, "Omni.Reading");
        box.SetBinding(AutomationProperties.NameProperty, Form.Text(titleKey));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = box, Focusable = false };
    }
}
