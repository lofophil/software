using System.Reflection;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using SubtitleDisplay;
using SubtitleDisplay.Captions;
using SubtitleDisplay.Obs;

// Findings of the hands-on test: room box, assistive technology, number of rows, tray text.
internal partial class Program
{
    static void RoomTyping()
    {
        Check(!MainWindow.Typing(false, true, "") && !MainWindow.Typing(false, true, "  "), "room: the cursor in an empty box is no entry");
        Check(MainWindow.Typing(false, true, "ABC123") && MainWindow.Typing(true, false, "AB") && MainWindow.Typing(true, true, ""), "room: a code in the box, or a change, is");
        Check(!MainWindow.Typing(false, false, "ABC123"), "room: a box without cursor is not");
        // Cleared by hand to enter another code: still the user's turn until Enter, Esc or leaving the box.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var w = new MainWindow();
        var data = (AppSettings)w.DataContext;
        void Detect(string code) => typeof(MainWindow).GetMethod("DetectRoom", flags)!.Invoke(w, new object[] { "https://app.sunflowerai.io/speaker/" + code });
        try
        {
            Detect("ABC123");
            bool first = data.RoomCode == "ABC123" && w.RoomBox.Text == "ABC123";
            w.RoomBox.Text = ""; Detect("XYZ789");
            Check(first && data.RoomCode == "ABC123" && w.RoomBox.Text == "", "room: read at first start, not while it is being changed");
        }
        finally { ((OutputController)typeof(MainWindow).GetField("_output", flags)!.GetValue(w)!).Shutdown().GetAwaiter().GetResult(); }
    }

    /// <summary>The same actions a screen reader uses. None of them is a click.</summary>
    static void Assistive()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var sync = new ClickContext();
        var saved = SynchronizationContext.Current;
        var w = new MainWindow(new FakeNetwork(), (_, _) => false);
        var output = (OutputController)typeof(MainWindow).GetField("_output", flags)!.GetValue(w)!;
        try
        {
            SynchronizationContext.SetSynchronizationContext(sync);
            var toggle = (IToggleProvider)new CheckBoxAutomationPeer(w.ObsSwitch).GetPattern(PatternInterface.Toggle);
            toggle.Toggle(); sync.Until(() => w.ObsSwitch.IsEnabled && output.Settings.ObsEnabled);
            Check(output.Host != null && toggle.ToggleState == ToggleState.On, "assistive: toggle switches the OBS output on");
            toggle.Toggle(); sync.Until(() => w.ObsSwitch.IsEnabled && !output.Settings.ObsEnabled);
            Check(output.Host == null && toggle.ToggleState == ToggleState.Off, "assistive: and off");
            ISelectionItemProvider Radio(System.Windows.Controls.RadioButton b) => (ISelectionItemProvider)new RadioButtonAutomationPeer(b).GetPattern(PatternInterface.SelectionItem);
            Radio(w.LanButton).Select();
            bool lan = w.NetworkPanel.Visibility == System.Windows.Visibility.Visible && w.LanButton.IsChecked == true && output.Settings.Mode == ObsMode.Local;
            Radio(w.LocalButton).Select();
            Check(lan && w.NetworkPanel.Visibility == System.Windows.Visibility.Collapsed && w.LocalButton.IsChecked == true, "assistive: both uses can be selected");

            var tabs = w.Tabs.Items.OfType<System.Windows.Controls.TabItem>().ToArray();
            foreach (string language in new[] { "en", "zh" })
            {
                ((AppSettings)w.DataContext).UiLanguage = language;
                // Name as a screen reader gets it: TabItemAutomationPeer asks the container.
                var names = tabs.Select(t => new TabItemAutomationPeer(t, new TabControlAutomationPeer(w.Tabs)).GetName()).ToArray();
                Check(names.SequenceEqual(new[] { "Tab_Source", "Tab_Obs", "Tab_Desk", "Tab_Style" }.Select(Loc.Get)), $"assistive: tab names {language}: {string.Join(" | ", names)}");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); Loc.Apply("zh"); output.Shutdown().GetAwaiter().GetResult(); }
    }

    static void TrayText()
    {
        string[] sources = { "NoRuntime", "Silent", "Slow", "Failed", "Assumed", "Unconfirmed", "Fallback", "AllLost", "EnLost", "TrLost", "Live", "Joining", "NoRoom" };
        string[] states = { "Os_Code", "Os_LanAddress", "Os_Fail", "Os_LanFw", "Os_LanPublic", "Os_LanAdapter", "Os_Port", "Os_NewUrl", "Os_Lost", "Os_Other", "Os_On", "Os_Wait" };
        foreach (string language in new[] { "en", "zh" })
        {
            Loc.Apply(language);
            var texts = from a in sources from b in states.Select(s => Loc.Format(s, s == "Os_Port" ? "28150–28159" : 8)).Append(Loc.Get("Tab_Off")).Append(Loc.Get("Loading"))
                        select (Full: TrayIcon.Tip("△ " + Loc.Get("Ss_" + a), "△ " + b, int.MaxValue), Shown: TrayIcon.Tip("△ " + Loc.Get("Ss_" + a), "△ " + b));
            string longest = texts.MaxBy(t => t.Full.Length).Full;
            Check(texts.All(t => t.Full == t.Shown), $"tray: every text fits, longest {longest.Length} of 63: {longest}");
        }
        Loc.Apply("zh");
    }

    /// <summary>More rows never bring back a row that has already left the screen, in any state of the text.</summary>
    static void MoreRows()
    {
        int back = 0, changes = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var s = new CaptionStream { MaxLines = random.Next(1, 4), Wrap = text => TextUtil.Wrap(text, 5, part => part.Length) };
            string all = Letters(400);
            int length = random.Next(1, 30);
            long top = -1;
            double t = 0;
            for (int i = 0; i < 40; i++)
            {
                if (random.Next(3) > 0) length = Math.Min(all.Length, length + random.Next(0, 14));
                bool more = random.Next(4) == 0 && s.MaxLines < 4;
                if (more) { s.MaxLines++; s.Invalidate(); changes++; }
                for (int k = random.Next(1, 6); k > 0; k--, t += 25)
                {
                    s.Tick(new(all[..length], 1, 0, double.MaxValue), t);
                    long first = s.Rows().First().Id;
                    if (first < top) back++;
                    top = Math.Max(top, first);
                }
            }
        }
        Check(back == 0 && changes > 500, $"rows: {changes} times more rows, {back} rows came back");
        foreach (var (font, bottom) in new[] { (4d, .06), (6d, .06), (7d, .02) })
            Check(OverlayGrow.Steady(font, bottom, out string seen), $"rows: desktop window keeps its place, font={font} bottom={bottom}: {seen}");
    }
}
