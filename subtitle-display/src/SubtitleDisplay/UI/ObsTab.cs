using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using SubtitleDisplay.Network;
using SubtitleDisplay.Obs;

namespace SubtitleDisplay;

public partial class MainWindow
{
    ObsLayoutSettings _layout = new();
    readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    bool _loadingLayout = true, _reveal, _busy, _monitor, _choosing, _notified;
    string? _notifiedAddress;
    Task _adapters = Task.CompletedTask;
    readonly Func<string, string, bool> _confirmLan;
    int _adapterRequest;
    string _lanYes = "Continue";
    double _feedbackUntil, _copyUntil, _lastCheck, _lastLayout;
    ObsSettings Desired => _output.Settings with { Layout = _layout };
    static string T(string key) => Loc.Get(key);
    static Visibility VisibleIf(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
    void InitObs()
    {
        if (SystemParameters.HighContrast)
        {
            Background = SystemColors.WindowBrush;
            Foreground = SystemColors.WindowTextBrush;
            CopyButton.ClearValue(StyleProperty); TestButton.ClearValue(StyleProperty);
            Resources["Muted"] = SystemColors.WindowTextBrush;
            foreach (string key in new[] { "CardBorder", "StateOk", "StateWarn", "StateError", "ErrorText" }) Resources[key] = SystemColors.WindowTextBrush;
        }
        foreach (var slider in new[] { ObsSize, ObsWidth, ObsBottom, ObsCenter }) slider.PreviewMouseLeftButtonUp += (_, _) => UpdateLayoutValues();
        _layoutTimer.Tick += async (_, _) => await SaveLayout();
        LoadSliders();
        SizeChanged += (_, _) => SubTitle.Visibility = VisibleIf(ActualWidth >= 680);
        Loaded += (_, _) => { if (_s.RoomCode.Length == 0) RoomBox.Focus(); };
        UpdateObs();
        if (Desired.Mode == ObsMode.Lan) RefreshAdapters(this, new());
    }
    void LoadSliders()
    {
        _loadingLayout = true;
        ObsSize.Value = _layout.FontPct; ObsWidth.Value = _layout.WidthPct; ObsCenter.Value = _layout.CenterXPct; ObsBottom.Value = _layout.BottomPct;
        _loadingLayout = false; Pixels();
    }
    void Pixels()
    {
        void Format(Slider slider, TextBlock label, double basis)
        {
            label.Text = $"{slider.Value:0.#}%  ·  {Math.Round(slider.Value * basis)} px";
            AutomationProperties.SetHelpText(slider, label.Text);
        }
        Format(ObsSize, PxSize, 10.8); Format(ObsWidth, PxWidth, 19.2); Format(ObsCenter, PxCenter, 19.2); Format(ObsBottom, PxBottom, 10.8);
    }
    void LayoutSlide(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingLayout) return;
        Pixels(); _layoutTimer.Stop(); _layoutTimer.Start();
        if (Clock.Now - _lastLayout >= 100) UpdateLayoutValues();
    }
    void UpdateLayoutValues()
    {
        _lastLayout = Clock.Now;
        _layout = new() { FontPct = ObsSize.Value, WidthPct = ObsWidth.Value, CenterXPct = ObsCenter.Value, BottomPct = ObsBottom.Value };
    }
    async Task SaveLayout()
    {
        if (!_layoutTimer.IsEnabled) return;
        _layoutTimer.Stop(); UpdateLayoutValues();
        if (!_busy) await _output.Apply(Desired);
        else if (!_exiting) _layoutTimer.Start();
    }
    void ResetLayout(object sender, RoutedEventArgs e) { _layout = new(); LoadSliders(); _layoutTimer.Start(); }
    void DeskOff(object sender, RoutedEventArgs e) => _s.Enabled = false;
    void Tabs_Changed(object sender, SelectionChangedEventArgs e) { if (e.Source == Tabs && Tabs.SelectedIndex != 1 && _begun) Mask(); }
    void Mask() { _reveal = false; if (_output != null) Url.Text = _output.Host?.Endpoint.Url() ?? T("Ob_UrlOff"); }
    void RevealClick(object sender, RoutedEventArgs e) { _reveal = !_reveal; UpdateObs(); }
    void CopyClick(object sender, RoutedEventArgs e)
    {
        if (_output.Host is not { } h) return;
        try { Clipboard.SetText(h.Endpoint.Url(true)); _copyUntil = Clock.Now + 2000; UpdateObs(); }
        catch { Say(T("Ob_CopyBusy")); }
    }
    void Say(string message) { Feedback.Text = message; _feedbackUntil = Clock.Now + 10000; }
    void TestClick(object sender, RoutedEventArgs e)
    {
        var peers = _output.Host?.Connected ?? Array.Empty<Session>();
        int count = peers.Count(x => x.Obs);
        Say(peers.Length == 0 ? T("Ob_TestNone") : !_output.Hub.SendTest() ? T("Ob_TestBusy") : count == 0 ?
            Loc.Format("Ob_TestOther", peers.Length) : Loc.Format("Ob_TestObs", count));
    }
    void UpdateObs()
    {
        double now = Clock.Now;
        var s = Desired; var h = _output.Host;
        bool running = h != null, lan = s.Mode == ObsMode.Lan;
        ObsSwitch.IsChecked = s.ObsEnabled;
        ObsSwitch.IsEnabled = !_busy;
        ModePanel.IsEnabled = !_busy;
        LanFont.Visibility = VisibleIf(lan);
        LanButton.IsChecked = lan || _choosing; LocalButton.IsChecked = !(lan || _choosing);
        Duplicate.Visibility = VisibleIf(_s.Enabled && s.ObsEnabled);
        LocalHint.Visibility = VisibleIf(!(lan || _choosing)); LanHint.Visibility = VisibleIf(lan || _choosing);
        NetworkPanel.Visibility = VisibleIf(lan || _choosing);
        NetworkPanel.IsEnabled = !_busy;
        ApplyAdapter.IsEnabled = s.ObsEnabled && !_busy;
        CodeButton.Visibility = VisibleIf(lan);
        DeleteButton.Visibility = VisibleIf(s.RulePort != null);
        DeleteButton.IsEnabled = !_busy;
        PortButton.IsEnabled = s.ObsEnabled && !_busy;
        CodeButton.IsEnabled = s.ObsEnabled && !_busy;
        PortLabel.Text = T("Ob_Port") + "  " + (s.Port?.ToString() ?? "—");
        RuleText.Text = lan && running ? Loc.Format("Ob_FwOk", s.Port!) : "";
        Url.Text = h?.Endpoint.Url(_reveal) ?? T("Ob_UrlOff");
        CopyButton.Content = T(now < _copyUntil ? "Ob_Copied" : "Ob_Copy");
        RevealButton.Content = T(_reveal ? "Ob_Hide" : "Ob_Show");
        RevealButton.Visibility = VisibleIf(lan && running);
        CopyButton.IsEnabled = TestButton.IsEnabled = running && !_busy;
        CheckButton.IsEnabled = s.ObsEnabled && !_busy;
        if (now >= _feedbackUntil) Feedback.Text = "";
        var peers = h?.Connected ?? Array.Empty<Session>(); var obs = peers.Where(p => p.Obs).ToArray();
        int count = obs.Length > 0 ? obs.Length : peers.Length;
        bool pending = h?.AddressPending == true;
        string state = _output.Error ?? (pending ? "Os_NewUrl" : obs.Length > 0 ? "Os_On" : peers.Length > 0 ? "Os_Other" : h?.EverObs == true ? "Os_Lost" : "Os_Wait");
        object value = state == "Os_Port" ? s.Port?.ToString() ?? "28150–28159" : count;
        string Small() => !s.ObsEnabled ? T("Tab_Off") : _busy ? T("Loading") : Loc.Format(state, value);
        bool failed = s.ObsEnabled && !_busy && _output.Error != null, lanFailed = failed && state.StartsWith("Os_Lan");
        FixNetwork.Visibility = VisibleIf(lanFailed && state is "Os_LanPublic" or "Os_LanAdapter" or "Os_LanAddress");
        FixSetup.Visibility = VisibleIf(lanFailed && state == "Os_LanFw");
        FixLocal.Visibility = VisibleIf(lanFailed);
        FixRetry.Visibility = VisibleIf(failed && state == "Os_Fail");
        ObsBadge.Text = (!s.ObsEnabled ? "○ " : _output.Error != null || pending ? "✕ " : state == "Os_On" ? "✓ " : "△ ") + Small();
        ObsStatus.Text = !s.ObsEnabled || _busy ? Small() : Loc.Format(state + "Long", value);
        if (h?.NeedsRefresh == true) ObsStatus.Text += " · " + T("Ob_Version");
        if (obs.Length > 0)
        {
            ObsStatus.Text += "\n" + T(obs.Any(x => x.Active == true) ? "Os_Active" : obs.All(x => x.Active == false) ? "Os_Inactive" : "Os_ActiveUnknown");
            if (lan) ObsStatus.Text += " · " + Loc.Format("Os_From", string.Join(", ", obs.Select(x => x.Remote).Distinct()));
        }
        Notice.Text = h?.BadCode is { } bad && (DateTime.Now - bad.At).TotalMinutes <= 5 ? Loc.Format("Os_BadCode", bad.Address, bad.At.ToString("T")) : "";
        if (pending && (!_notified || _notifiedAddress != s.LastIPv4))
        {
            _notified = true; _notifiedAddress = s.LastIPv4;
            Mask(); RefreshAdapters(this, new()); _tray?.ShowTip(T("Nt_NewUrl"), T("Nt_NewUrlLong"));
        }
        if (!pending && (running || !s.ObsEnabled)) _notified = false;
        DeskBadge.Text = _s.Enabled ? Loc.Format("Tab_ScreenN", Array.FindIndex(OverlayWindow.OrderedScreens(), x => x.DeviceName == _s.ScreenDeviceName) + 1) : T("Tab_Off");
        SaveWarning.Text = _output.RevokeUnsaved ? T("Ob_RevokeUnsaved") : SettingsStore.Damaged || SettingsStore.SaveFailed ? T("SaveError") : "";
        ContrastHint.Text = Contrast.Low(_s) ? T("Cs_LowContrast") : "";
        if (_begun && !_busy && !_monitor && now - _lastCheck > 2000 && (s.ObsEnabled && (lan || !running) || _output.RevokeUnsaved)) Monitor();
    }
    async void Monitor()
    {
        _monitor = true; _lastCheck = Clock.Now;
        try { await _output.Apply(Desired, true); } finally { _monitor = false; }
    }
    async Task<bool> Change(Func<Task<bool>> action)
    {
        if (_busy) return false;
        _busy = true; _choosing = false; _reveal = false; UpdateObs();
        try { return await action(); }
        catch { Say(T("Os_FailLong")); return false; }
        finally { _busy = false; UpdateObs(); RefreshTray(); }
    }
    // Checked and Unchecked instead of Click: assistive technology changes a switch without clicking it.
    // UpdateObs sets the controls to the present state, which is not a choice of the user.
    void ObsToggle(object sender, RoutedEventArgs e)
    {
        bool on = ObsSwitch.IsChecked == true;
        if (_output != null && on != Desired.ObsEnabled) ToggleOutput(on);
    }
    void LocalChecked(object sender, RoutedEventArgs e)
    {
        if (_output != null && (_choosing || Desired.Mode == ObsMode.Lan)) LocalClick(sender, e);
    }
    void LanChecked(object sender, RoutedEventArgs e)
    {
        if (_output != null && !_choosing && Desired.Mode != ObsMode.Lan) LanClick(sender, e);
    }
    async void ToggleOutput(bool on, bool startup = false)
    {
        // Only a LAN choice made while the output was off still needs the user's consent. LAN access that was
        // approved before starts again as saved, with the adapter and the rule checked before anything listens.
        bool lan = Desired.Mode == ObsMode.Lan;
        bool ask = _choosing || lan && AdapterBox.SelectedItem is Adapter { IsPrivate: true } picked && picked.Id != Desired.AdapterId;
        if (!on || startup || !ask)
        {
            if (await Change(() => _output.Apply(Desired with { ObsEnabled = on }))) return;
            if (startup) { _tray?.ShowTip(T("Nt_NoStart"), Loc.Format("Nt_NoStartLong", ObsStatus.Text)); return; }
            if (!on || _busy || _output.Error is not { } error) return;
            if (!lan || error is not ("Os_LanFw" or "Os_Code"))
            {
                Say(Loc.Format(error + "Long", Desired.Port?.ToString() ?? "28150–28159"));
                return;
            }
        }
        if (!IsVisible && _begun) { ShowFromTray(); Tabs.SelectedIndex = 1; }
        await EnableLan();
    }
    async void FixRetryClick(object sender, RoutedEventArgs e) => await Change(() => _output.Apply(Desired));
    async void FixSetupClick(object sender, RoutedEventArgs e) { RefreshAdapters(sender, e); await EnableLan(); }
    // Opens the Windows page only. Whether a network is private stays the user's decision.
    void FixNetworkClick(object sender, RoutedEventArgs e)
    {
        try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:network") { UseShellExecute = true }); }
        catch { Log.Event(LogCode.Ui); Say(T("Ob_NetworkSettingsFailed")); }
    }
    async void LocalClick(object sender, RoutedEventArgs e)
    {
        _choosing = false;
        if (Desired.Mode == ObsMode.Lan ? _output.Host?.Connected.Any(x => x.Obs) != true || Confirm("Ob_Local", T("Dg_ModeText")) : Desired.ObsEnabled && _output.Error != null)
            await Change(() => _output.Apply(Desired with { Mode = ObsMode.Local }));
        UpdateObs();
    }
    void LanClick(object sender, RoutedEventArgs e)
    {
        if (_choosing) return;     // Checked came first
        _choosing = true; UpdateObs(); RefreshAdapters(sender, e);
    }
    void RefreshAdapters(object sender, RoutedEventArgs e) => _adapters = LoadAdapters();
    async Task LoadAdapters()
    {
        int request = ++_adapterRequest;
        try
        {
            var list = await Task.Run(_output.Net.List);
            if (request != _adapterRequest) return;
            AdapterBox.ItemsSource = list;
            AdapterBox.SelectedItem = NetworkGuard.Select(list, Desired) ?? (list.Count(a => a.IsPrivate) == 1 ? list.First(a => a.IsPrivate) : null);
            if (!list.Any(a => a.IsPrivate)) Say(T("Ob_AdapterNone"));
        }
        catch
        {
            if (request != _adapterRequest) return;
            AdapterBox.ItemsSource = null;
            Say(T("Os_LanAdapterLong"));
        }
    }
    async void ChooseLan(object sender, RoutedEventArgs e)
    {
        if (Desired.ObsEnabled) await EnableLan();
    }
    async Task<bool> EnableLan()
    {
        if (_busy) return false;
        bool asked = false;
        bool enabled = await Change(async () =>
        {
            await _adapters;
            if (AdapterBox.SelectedItem is not Adapter a || !a.IsPrivate)
            {
                Say(T(AdapterBox.Items.OfType<Adapter>().Any(x => x.IsPrivate) ? "Ob_SelectAdapter" : "Ob_AdapterNone"));
                return false;
            }
            var net = _output.Net;
            var req = Desired;
            int port = req.Port ?? await Task.Run(PortPicker.First);
            if (port == 0) { Say(Loc.Format("Os_PortLong", "28150–28159")); return false; }
            var state = await Task.Run(() => net.Inspect(port));
            if (req.RulePort is int previous && previous != port) { Say(T("NewRule")); return false; }
            string add = WindowsNetwork.Command(port);
            string info = $"{a} · TCP {port}\n{T("Lw_Intro")}\n{T("Lw_Scope")}\n{T("Ob_Plain")}\n{T("Lw_Portable")}";
            if (state is Rule.OwnBlock or Rule.Ready or Rule.Missing) asked = true;
            if (state == Rule.OwnBlock)
            {
                string remove = WindowsNetwork.Command(port, "delete");
                if (!Confirm("Lw_Block", info + "\n" + Loc.Format("Lw_BlockHint", 1) + "\nnetsh.exe " + remove + "\nnetsh.exe " + add)) return false;
                await Task.Run(() => net.Run(remove)); state = await Task.Run(() => net.Inspect(port));
            }
            if (state is not (Rule.Ready or Rule.Missing)) { Say(T("Os_LanFwLong")); return false; }
            bool install = state == Rule.Missing;
            _lanYes = install ? "Continue" : "Lw_On";
            if (!_confirmLan("Lw_Title", info + "\n" + (install ? T("Lw_Uac") + "\nnetsh.exe " + add : T("Lw_RuleExists")))) return false;
            if (install)
            {
                try { await Task.Run(() => net.Run(add)); } catch { Log.Event(LogCode.Network); }
                if (await Task.Run(() => net.Inspect(port)) != Rule.Ready)
                {
                    if (await Task.Run(() => net.HasOwnRule(port))) { await Leftover(req, port, "Lw_Leftover"); return false; }
                    if (!Confirm("Lw_Failed", T("Lw_FailedHint") + "\n" + T("Lw_Manual") + "\nnetsh.exe " + add, "Ob_Recheck", command: "netsh.exe " + add) ||
                        await Task.Run(() => net.Inspect(port)) != Rule.Ready) { Say(T("Lw_NotFound")); return false; }
                }
            }
            string? auth;
            try { auth = await Task.Run(() => SecretBox.Open(req.ProtectedAccessCode) != null ? req.ProtectedAccessCode : SecretBox.Protect(SecretBox.Generate())); }
            catch { if (install) await _output.Apply(req with { RulePort = port }); Say(T("Os_CodeLong")); return false; }
            var next = req with { ObsEnabled = true, Port = port, Mode = ObsMode.Lan, AdapterId = a.Id, LastIPv4 = a.IP.ToString(), ProtectedAccessCode = auth, RulePort = port, AccessGeneration = Math.Max(1, req.AccessGeneration) };
            if (await _output.Apply(next)) { Say(T("Lw_DoneHint")); return true; }
            if (install) await Leftover(req, port, "Lw_Leftover");
            return false;
        });
        // Declined or failed after the question: back to "this computer". A missing adapter keeps the saved choice.
        if (!enabled && asked && !Desired.ObsEnabled && Desired.Mode == ObsMode.Lan)
            await Change(() => _output.Apply(Desired with { Mode = ObsMode.Local }));
        return enabled;
    }
    /// <summary>Removes the rule added by this program, and only that. False: it is still there.</summary>
    async Task<bool> RemoveRule(int port)
    {
        var net = _output.Net;
        try
        {
            if (await Task.Run(() => net.HasOwnRule(port))) await Task.Run(() => net.Run(WindowsNetwork.Command(port, "delete")));
            return !await Task.Run(() => net.HasOwnRule(port));
        }
        catch { Log.Event(LogCode.Network); return false; }
    }
    /// <summary>The rule was added but LAN access did not start: say so and offer to delete it. Otherwise it stays on the list.</summary>
    async Task Leftover(ObsSettings before, int port, string text)
    {
        string remove = "netsh.exe " + WindowsNetwork.Command(port, "delete");
        if (Confirm("Lw_LeftoverTitle", T(text) + "\n" + WindowsNetwork.Name + " · TCP " + port + "\n" + remove, "Ob_FwDelete", "Lw_Keep", command: remove) && await RemoveRule(port))
        {
            Say(T("Lw_LeftoverGone")); return;
        }
        await _output.Apply(before with { RulePort = port });
        Say(T("Lw_LeftoverKept"));
    }
    async void Rotate(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Ob_CodeChange", T("Dg_CodeText"))) return;
        await Change(async () =>
        {
            var current = Desired;
            var next = current with { ProtectedAccessCode = await Task.Run(() => SecretBox.Protect(SecretBox.Generate())), AccessGeneration = current.AccessGeneration + 1 };
            if (await _output.Apply(next, rotate: true)) return true;
            // Back to this computer, with the new code: the old one must not come back when LAN is switched on again.
            await _output.Apply(next with { Mode = ObsMode.Local }); return false;
        });
    }
    async void ChangePort(object sender, RoutedEventArgs e)
    {
        var input = new TextBox { Text = Desired.Port?.ToString() ?? "", Padding = new Thickness(6), Margin = new Thickness(0, 8, 0, 8) };
        if (!Confirm("Ob_PortChange", T("Dg_PortText") + "\n" + T("Dg_PortRange"), "Dg_Change", "Cancel", input)) return;
        if (!int.TryParse(input.Text, out int port) || port is < 1024 or > 49151) { Say(T("Dg_PortRange")); return; }
        if (port == Desired.Port) return;
        await Change(async () =>
        {
            if (!await Task.Run(() => PortPicker.Available(port))) { Say(Loc.Format("Dg_PortBusy", port)); return false; }
            var prev = Desired;
            if (prev.Mode == ObsMode.Local) return await _output.Apply(prev with { Port = port });
            int old = prev.Port!.Value;
            var change = WindowsNetwork.Command(old, "set", port);
            if (!Confirm("Ob_PortChange", T("Lw_Uac") + "\nnetsh.exe " + change)) return false;
            if (await Task.Run(() => _output.Net.Inspect(old)) != Rule.Ready) return false;
            _output.Host?.Revoke();
            await Task.Run(() => _output.Net.Run(change));
            if (await Task.Run(() => _output.Net.Inspect(port)) != Rule.Ready) { Say(T("Os_LanFwLong")); return false; }
            if (await _output.Apply(prev with { Port = port, RulePort = port })) return true;
            await _output.Apply(prev with { Mode = ObsMode.Local, RulePort = port });
            Say(T("Ob_FwDelete")); return false;
        });
    }
    async void DeleteRule(object sender, RoutedEventArgs e)
    {
        if (Desired.RulePort is not int port) return;
        await Change(async () =>
        {
            string remove = WindowsNetwork.Command(port, "delete");
            if (!Confirm("Ob_FwDelete", T("Dg_FwText") + "\nnetsh.exe " + remove)) return false;
            if (Desired.Mode == ObsMode.Lan && !await _output.Apply(Desired with { Mode = ObsMode.Local })) return false;
            if (!await RemoveRule(port)) { Say(T("Lw_LeftoverKept")); return false; }
            return await _output.Apply(Desired with { RulePort = null });
        });
    }
    async void CheckClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var current = Desired;
            bool lan = current.Mode == ObsMode.Lan;
            string address = _output.Host?.Endpoint.Authority ?? T("Off");
            string peers = ObsStatus.Text;
            var summary = T("Host") + " · " + address + "\n";
            if (lan)
            {
                var check = await Task.Run(() =>
                {
                    var net = _output.Net;
                    var nic = NetworkGuard.Select(net.List(), current);
                    var fw = current.Port != null && net.Inspect(current.Port.Value) == Rule.Ready;
                    return T("Ob_Fw") + " · " + (fw ? Loc.Format("Ob_FwOk", current.Port!) : T("Os_LanFwLong")) + "\n" +
                        T("Ob_Adapter") + " · " + (nic == null ? T("Os_LanAdapterLong") : nic.IsPrivate ? T("Private") : T("Os_LanPublicLong"));
                });
                summary = T("CheckHint") + "\n" + summary + check + "\n";
            }
            Say(summary + peers);
        }
        catch { Say(T("Os_LanFwLong")); }
    }
    /// <summary>Why this port cannot be chosen, or null. The present port is used by this program itself.</summary>
    internal static string? PortProblem(string text, int? present) =>
        !int.TryParse(text, System.Globalization.NumberStyles.None, null, out int port) || port is < 1024 or > 49151 ? T("Dg_PortRange") :
        port != present && !PortPicker.Available(port) ? Loc.Format("Dg_PortBusy", port) : null;
    bool Confirm(string title, string message, string yes = "Continue", string no = "Cancel", TextBox? entry = null, string? command = null)
    {
        var dialog = new Window
        {
            Owner = this,
            Title = T(title),
            Width = Math.Min(500, ActualWidth),
            MaxHeight = SystemParameters.WorkArea.Height * .85,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = T(no), IsCancel = true };
        var okay = new Button { Content = T(yes) };
        okay.Click += (_, _) => dialog.DialogResult = true;
        if (command != null)
        {
            var copy = new Button { Content = T("Lw_CopyCommand") };
            copy.Click += (_, _) => { try { Clipboard.SetText(command); copy.Content = T("Ob_Copied"); } catch { copy.Content = T("Ob_CopyBusy"); } };
            buttons.Children.Add(copy);
        }
        buttons.Children.Add(cancel); buttons.Children.Add(okay);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBox { Text = message, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(0, 4, 0, 12) });
        if (entry != null)
        {
            var why = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (System.Windows.Media.Brush)FindResource("ErrorText"), Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetLiveSetting(why, AutomationLiveSetting.Polite);
            var find = new Button { Content = T("Dg_FindPort"), HorizontalAlignment = HorizontalAlignment.Left };
            find.Click += async (_, _) =>
            {
                find.IsEnabled = false;
                int free = await Task.Run(PortPicker.First);
                find.IsEnabled = true;
                if (free != 0) entry.Text = free.ToString(); else why.Text = Loc.Format("Dg_PortBusy", "28150–28159");
            };
            panel.Children.Add(entry); panel.Children.Add(why); panel.Children.Add(find);
            void Validate()
            {
                why.Text = PortProblem(entry.Text, Desired.Port) ?? "";
                okay.IsEnabled = why.Text == "" && entry.Text != Desired.Port?.ToString();
            }
            entry.TextChanged += (_, _) => Validate(); Validate();
        }
        panel.Children.Add(buttons);
        dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }
}
internal static class Contrast
{
    public static double Ratio(string fg, string bg, double alpha, double opacity, double backdrop)
    {
        double L(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        double Lum(bool ink)
        {
            double channel(int i)
            {
                double C(string hex) => Convert.ToInt32(hex.Substring(i, 2), 16) / 255d;
                var b = C(bg) * alpha + backdrop * (1 - alpha);
                return L(ink ? C(fg) * opacity + b * (1 - opacity) : b);
            }
            return .2126 * channel(1) + .7152 * channel(3) + .0722 * channel(5);
        }
        double a = Lum(true), b = Lum(false); return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }
    public static bool Low(AppSettings s) => s.Edge != 4 && new[] { s.TextColor, s.TranslationColor }.Any(c => new[] { 0d, 1d }.Any(b => Ratio(c, s.BackgroundColor, s.BackgroundOpacity / 100, s.TextOpacity / 100, b) < 4.5));
}
