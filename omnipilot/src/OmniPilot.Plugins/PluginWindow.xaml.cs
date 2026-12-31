using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OmniPilot.Core;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;
using OmniPilot.UI;

namespace OmniPilot.Plugins;

public sealed record PluginRow(long Id, string Name, string Summary, string State, string Color, bool On, string Enable)
{
    public override string ToString() => Texts.Current.Join(Name, Summary, State);
}
public sealed record ToolRow(string Name, string Text, string Tag, string Back, string Fore, bool Changed)
{
    public override string ToString() => Texts.Current.Join(Name, Tag, Text);
}

/// <summary>插件窗口。</summary>
public partial class PluginWindow : ThemedWindow
{
    private readonly PluginManager _plugins;
    private readonly CoreServices _core;
    private CancellationTokenSource? _reading;
    private PluginPreview? _preview;
    private bool _updating, _adding;

    private static Texts T => Texts.Current;

    internal PluginWindow(PluginManager plugins, CoreServices core)
    {
        (_plugins, _core) = (plugins, core);
        InitializeComponent();
        plugins.Changed += OnChanged;
        T.Changed += Refresh;
        Closed += (_, _) => { plugins.Changed -= OnChanged; T.Changed -= Refresh; _reading?.Cancel(); };
        KindChanged(this, new());
        Refresh();
        if (plugins.All.Count == 0) Add(this, new()); else List.SelectedIndex = 0;
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);
    private long SelectedId => List.SelectedItem is PluginRow r ? r.Id : 0;

    internal void Reveal(long id) => List.SelectedItem = List.Items.OfType<PluginRow>().FirstOrDefault(r => r.Id == id);

    internal void Refresh()
    {
        long selected = SelectedId;
        _updating = true;
        List.ItemsSource = _plugins.All.Select(p => new PluginRow(p.Record.Id, p.Record.Source.Name,
            $"{(p.Record.Version.Length > 0 ? p.Record.Version : T["plug.unknown"])}{(T.English ? ", " : "，")}{T[p.Record.Source.Transport == PluginTransport.Http ? "plug.http_short" : "plug.stdio_short"]}",
            T["plug.state." + p.State.ToString().ToLowerInvariant()],
            p.State switch { PluginState.Ready => ThemeKeys.Success, PluginState.Failed => ThemeKeys.Danger, PluginState.NeedsReview => ThemeKeys.Warning, _ => ThemeKeys.TextMuted },
            p.Record.Enabled, T.Format("plug.enable", p.Record.Source.Name))).ToList();
        Reveal(selected);
        _updating = false;
        Empty.Visibility = List.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        KindChanged(this, new());
        FormError.Text = T.Again(FormError.Text);
        if (_preview is not null) ShowPreview(_preview);
        else if (!_adding) ShowInstalled();
    }

    // ---------- 第一步 ----------

    private void Add(object s, RoutedEventArgs e)
    {
        _reading?.Cancel();
        (_adding, _preview) = (true, null);
        List.SelectedItem = null;
        FormError.Text = "";
        (Form.Visibility, Info.Visibility) = (Visibility.Visible, Visibility.Collapsed);
        PluginName.Focus();
    }

    private void KindChanged(object s, RoutedEventArgs e)
    {
        if (RunNote is null) return; // 窗口还没有建好
        bool http = Http.IsChecked == true;
        TargetLabel.Text = T[http ? "plug.form.url" : "plug.form.command"];
        Target.Tag = T[http ? "plug.form.url_hint" : "plug.form.command_hint"];
        AutomationProperties.SetName(Target, TargetLabel.Text);
        RunNote.Text = T[http ? "plug.form.connect" : "plug.form.run"];
        Go.Content = T[_reading is not null ? "plug.form.working" : http ? "plug.form.go_http" : "plug.form.go"];
    }

    private async void Inspect(object s, RoutedEventArgs e) => await InspectAsync();

    internal async Task InspectAsync()
    {
        using var cts = new CancellationTokenSource();
        _reading = cts;
        FormError.Text = "";
        Go.IsEnabled = false;
        KindChanged(this, new());
        try
        {
            var source = new PluginSource(PluginName.Text, Http.IsChecked == true ? PluginTransport.Http : PluginTransport.Stdio, Target.Text);
            var p = await Task.Run(() => _plugins.InspectAsync(source, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            ShowPreview(p);
        }
        catch (PluginException x) { FormError.Text = x.Message; }
        catch (OperationCanceledException) { } // 点了取消
        catch (Exception x) { CoreLog.Error("读取插件出错", x); FormError.Text = T.Format("plug.connect_failed", x.GetType().Name); }
        finally
        {
            if (_reading == cts) _reading = null;
            Go.IsEnabled = true;
            KindChanged(this, new());
        }
    }

    private void Cancel(object s, RoutedEventArgs e)
    {
        _reading?.Cancel();
        (_adding, _preview) = (false, null);
        (PluginName.Text, Target.Text) = ("", "");
        if (List.Items.Count > 0) List.SelectedIndex = 0;
        ShowInstalled();
    }

    // ---------- 第二步和已安装的插件 ----------

    private void ShowPreview(PluginPreview p)
    {
        _preview = p;
        Fill(p.Source, p.Origin, p.Version, p.License, p.Tools, []);
        InfoTitle.Text = T.Format("plug.preview.title", p.Source.Name);
        Buttons(T["plug.cancel"], T["plug.install"], false, false, "");
        DefaultOff.Visibility = Visibility.Visible;
    }

    private void ShowInstalled()
    {
        var p = _plugins.All.FirstOrDefault(x => x.Record.Id == SelectedId);
        Form.Visibility = Visibility.Collapsed;
        Info.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        if (p is null) return;
        var r = p.Record;
        if (p.Review is { } now)
        {
            Fill(now.Source, now.Origin, now.Version, now.License, now.Tools, r.Tools);
            InfoTitle.Text = T.Format("plug.preview.review", r.Source.Name);
            Buttons(null, T["plug.accept"], false, true, p.Message);
        }
        else
        {
            string origin;
            try { origin = _plugins.Describe(r.Source); }
            catch (PluginException) { origin = r.Source.Target; }
            Fill(r.Source, origin, r.Version, r.License, r.Tools, r.Tools);
            InfoTitle.Text = r.Source.Name;
            Buttons(null, null, p.State == PluginState.Failed, true, p.Message);
        }
        DefaultOff.Visibility = Visibility.Collapsed;
    }

    /// <summary>before 为安装时的功能，用来标出变化；空白表示第一次安装。</summary>
    private void Fill(PluginSource s, string origin, string version, string license, IReadOnlyList<PluginTool> tools, IReadOnlyList<PluginTool> before)
    {
        (Form.Visibility, Info.Visibility) = (Visibility.Collapsed, Visibility.Visible);
        bool http = s.Transport == PluginTransport.Http;
        string Or(string v) => v.Length > 0 ? v : T["plug.unknown"];
        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        void Row(string key, string value)
        {
            int row = Facts.RowDefinitions.Count;
            Facts.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var k = new TextBlock { Text = T[key], Margin = new(0, 0, 0, 11) };
            k.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextMuted);
            var v = new TextBox { Text = value, Margin = new(0, 0, 0, 11) };
            v.SetResourceReference(StyleProperty, "Omni.Reading");
            AutomationProperties.SetName(v, T[key]);
            Grid.SetRow(k, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            Facts.Children.Add(k); Facts.Children.Add(v);
        }
        Row("plug.origin", origin);
        Row("plug.version", version.Length > 0 ? T.Format("plug.version_fixed", version) : Or(""));
        Row("plug.license", Or(license));
        Row("plug.form.kind", T[http ? "plug.http" : "plug.stdio"]);
        Row(http ? "plug.form.url" : "plug.form.command", s.Target);

        bool Same(PluginTool t) => before.FirstOrDefault(b => b.Name == t.Name) is { } b && b.Description == t.Description && b.ReadOnly == t.ReadOnly && b.Schema.GetRawText() == t.Schema.GetRawText();
        Tools.ItemsSource = tools.Select(t => new ToolRow(t.Name, t.Description, T[t.ReadOnly ? "plug.readonly" : "plug.confirm"],
            t.ReadOnly ? ThemeKeys.Track : ThemeKeys.DangerSoft, t.ReadOnly ? ThemeKeys.TextMuted : ThemeKeys.Danger, before.Count > 0 && !Same(t))).ToList();
        var gone = before.Where(b => tools.All(t => t.Name != b.Name)).Select(b => b.Name).ToList();
        Removed.Text = gone.Count == 0 ? "" : T.Format("plug.removed", string.Join(T.English ? ", " : "、", gone));
        Removed.Visibility = gone.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        WarningText.Text = T[http ? "plug.warning_http" : "plug.warning"];
        InfoError.Text = "";
    }

    private void Buttons(string? no, string? yes, bool retry, bool remove, string trouble)
    {
        static Visibility V(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        (No.Content, No.Visibility) = (no, V(no is not null));
        (Yes.Content, Yes.Visibility) = (yes, V(yes is not null));
        (Retry.Visibility, Remove.Visibility) = (V(retry), V(remove));
        (Trouble.Text, Trouble.Visibility) = (T.Again(trouble), V(trouble.Length > 0));
    }

    private void Selected(object s, SelectionChangedEventArgs e)
    {
        if (_updating || List.SelectedItem is null) return;
        _reading?.Cancel();
        (_adding, _preview) = (false, null);
        ShowInstalled();
    }

    private void Decline(object s, RoutedEventArgs e) => Cancel(s, e);

    private async void Accept(object s, RoutedEventArgs e) => await Guard(async () =>
    {
        if (_preview is { } p)
        {
            var r = _plugins.Install(p);
            (_adding, _preview) = (false, null);
            (PluginName.Text, Target.Text) = ("", "");
            Refresh();
            Reveal(r.Id);
        }
        else if (_plugins.All.FirstOrDefault(x => x.Record.Id == SelectedId) is { Review: { } now } old) await _plugins.AcceptAsync(old.Record.Id, now, CancellationToken.None);
    });

    private async void Reconnect(object s, RoutedEventArgs e) { long id = SelectedId; await Guard(() => _plugins.SetEnabledAsync(id, true, CancellationToken.None)); }

    /// <summary>开关的状态改变，不管是用鼠标、键盘还是辅助功能。和列表中的状态相同时是刷新引起的，不处理。</summary>
    private async void Toggle(object s, RoutedEventArgs e)
    {
        var box = (CheckBox)s;
        if (box.DataContext is not PluginRow row || box.IsChecked == row.On) return;
        List.SelectedItem = row;
        await Guard(() => _plugins.SetEnabledAsync(row.Id, box.IsChecked == true, CancellationToken.None));
        // 没有成功时，开关回到实际的状态
        if (_plugins.All.FirstOrDefault(p => p.Record.Id == row.Id) is { } now && now.Record.Enabled == row.On) box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, row.On);
    }

    private async void Delete(object s, RoutedEventArgs e)
    {
        if (_plugins.All.FirstOrDefault(x => x.Record.Id == SelectedId)?.Record is not { } r) return;
        if (!AskWindow.Ask(this, T.Format("plug.remove_ask", r.Source.Name), T["plug.remove_text"], T["plug.remove"])) return;
        await Guard(() => _plugins.RemoveAsync(r.Id));
        if (List.Items.Count > 0) List.SelectedIndex = 0;
    }

    private async Task Guard(Func<Task> run)
    {
        InfoError.Text = "";
        try { await run(); }
        catch (PluginException x) { InfoError.Text = x.Message; }
        catch (OperationCanceledException) { }
        catch (Exception x) { CoreLog.Error("插件操作出错", x); InfoError.Text = T.Format("plug.connect_failed", x.GetType().Name); }
    }
}
