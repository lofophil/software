using System;
using System.Drawing;
using Forms = System.Windows.Forms;

namespace SubtitleDisplay
{
    /// <summary>Notification-area (system tray) icon: the program keeps running there when its window is minimized or closed.</summary>
    public sealed class TrayIcon : IDisposable
    {
        readonly Forms.NotifyIcon _icon;
        readonly Forms.ToolStripMenuItem _source = new() { Enabled = false }, _status = new() { Enabled = false }, _obs = new();
        public event EventHandler? ToggleObs, NoticeClicked;
        readonly Forms.ToolStripMenuItem _open, _show, _autostart, _exit;

        public event EventHandler? OpenRequested;
        public event EventHandler? ToggleSubtitlesRequested;
        public event EventHandler? ToggleAutoStartRequested;
        public event EventHandler? ExitRequested;

        public TrayIcon()
        {
            Icon? ico = null;
            try { ico = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? ""); } catch { }
            _open = new Forms.ToolStripMenuItem("", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
            _open.Font = new Font(_open.Font, FontStyle.Bold);
            _show = new Forms.ToolStripMenuItem("", null, (_, _) => ToggleSubtitlesRequested?.Invoke(this, EventArgs.Empty));
            _autostart = new Forms.ToolStripMenuItem("", null, (_, _) => ToggleAutoStartRequested?.Invoke(this, EventArgs.Empty));
            _exit = new Forms.ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));
            var menu = new Forms.ContextMenuStrip();
            _obs.Click += (_, _) => ToggleObs?.Invoke(this, EventArgs.Empty);
            menu.Items.AddRange(new Forms.ToolStripItem[] { _source, _status, new Forms.ToolStripSeparator(), _open, _show, _obs, _autostart, new Forms.ToolStripSeparator(), _exit });
            _icon = new Forms.NotifyIcon
            {
                Icon = ico ?? SystemIcons.Application,
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.BalloonTipClicked += (_, _) => NoticeClicked?.Invoke(this, EventArgs.Empty);
            _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty); };
            RefreshTexts(true, false, "");
        }

        public void RefreshTexts(bool subtitlesOn, bool autoStart, string status, string obs = "", bool on = false)
        {
            _source.Text = "Sunflower · " + status; _status.Text = "OBS · " + obs;
            _obs.Checked = on; _obs.Text = Loc.Get("Tray_Obs");
            _open.Text = Loc.Get("Tray_Open");
            _show.Text = Loc.Get("Tray_Show");
            _show.Checked = subtitlesOn;
            _autostart.Text = Loc.Get("Tray_AutoStart");
            _autostart.Checked = autoStart;
            _exit.Text = Loc.Get("Tray_Exit");
            _icon.Text = Tip(status, obs);
        }

        /// <summary>NotifyIcon takes 63 characters. The texts are chosen so that nothing has to be cut.</summary>
        internal static string Tip(string status, string obs, int limit = 63)
        {
            string tip = Loc.Get("Hdr_Title") + (string.IsNullOrEmpty(status) ? "" : " – " + status) + " · OBS " + obs;
            return tip.Length > limit ? tip.Substring(0, limit) : tip;
        }

        public void ShowTip(string title, string text) =>
            _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
    }

    /// <summary>"Start with Windows" for the current user (HKCU Run key, starts minimized to the tray).</summary>
    public static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static string ValueName => "SubtitleDisplay" + Clock.Scope;

        static string Command => $"\"{Environment.ProcessPath}\" --tray";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                    return k?.GetValue(ValueName) is string v && string.Equals(v, Command, StringComparison.OrdinalIgnoreCase);
                }
                catch { return false; }
            }
        }

        public static void Set(bool on)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (on) k.SetValue(ValueName, Command);
                else if (IsEnabled) k.DeleteValue(ValueName);
            }
            catch { Log.Event(LogCode.Tray); }
        }
    }
}
