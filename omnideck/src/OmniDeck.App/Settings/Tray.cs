using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using OmniDeck.App.Shell;
using OmniDeck.App.Workspaces;
using Forms = System.Windows.Forms;

namespace OmniDeck.App.Settings;

/// <summary>
/// The icon in the notification area. While the setting is on, closing the last window only hides it, so its
/// pages keep their place and are paused like those of any hidden window. There is one per <see cref="AppServices"/>.
/// </summary>
public sealed class Tray
{
    private static readonly ConditionalWeakTable<AppServices, Tray> All = [];
    private readonly Preferences _preferences;
    private readonly WorkspaceManager _workspaces;
    private Forms.NotifyIcon? _icon;
    private bool _exiting;

    private Tray(AppServices services)
    {
        _preferences = Preferences.Of(services);
        _workspaces = WorkspaceManager.Of(services);
        _preferences.CloseToTrayChanged += ShowIcon;
        Application.Current.SessionEnding += OnSessionEnding;
        ShowIcon();
    }

    public static Tray Of(AppServices services) => All.GetValue(services, s => new Tray(s));

    /// <summary>All windows are hidden and only the icon is left.</summary>
    public bool IsInTray { get; private set; }

    internal Forms.NotifyIcon? Icon => _icon;

    /// <summary>Called by every main window when it is made.</summary>
    public void Attach(MainWindow window)
    {
        window.Closing += OnClosing;
        window.Closed += (_, _) =>
        {
            if (_workspaces.Windows.Count == 0) End();
        };
    }

    /// <summary>Shows the program again, from the icon or because it was started a second time.</summary>
    public async Task OpenAsync()
    {
        _workspaces.BringForward();
        if (!IsInTray) return;
        IsInTray = false;
        await _workspaces.OpenOtherWindowsAsync(); // those closed together with the last one
    }

    /// <summary>Really ends the program. Every window comes back at the next start.</summary>
    public void Exit()
    {
        _exiting = true;
        _workspaces.CloseAllWindows();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting || !_preferences.CloseToTray || _workspaces.Windows.Count > 1) return;
        e.Cancel = true;
        IsInTray = true;
        _workspaces.KeepClosedWindows();
        var window = (MainWindow)sender!;
        // A window cannot be hidden before its closing event is over.
        window.Dispatcher.InvokeAsync(() =>
        {
            if (!IsInTray) return;
            foreach (var owned in window.OwnedWindows.Cast<Window>().ToList()) owned.Close(); // sign-in windows
            window.Hide();
        });
    }

    /// <summary>Signing out of Windows must not be held up.</summary>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => _exiting = true;

    private void ShowIcon()
    {
        if (!_preferences.CloseToTray)
        {
            RemoveIcon();
            return;
        }
        if (_icon is not null) return;

        // The menu is over before anything happens, because Exit removes the icon together with its menu.
        var dispatcher = Application.Current.Dispatcher;
        var open = new Forms.ToolStripMenuItem();
        open.Click += (_, _) => dispatcher.InvokeAsync(OpenAsync);
        var exit = new Forms.ToolStripMenuItem();
        exit.Click += (_, _) => dispatcher.InvokeAsync(Exit);
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false, Items = { open, exit } };
        menu.Opening += (_, _) => Name();
        Name();

        using var picture = Application.GetResourceStream(new Uri("/OmniDeck;component/Themes/OmniDeck.ico", UriKind.Relative)).Stream;
        _icon = new Forms.NotifyIcon
        {
            Text = "OmniDeck",
            Icon = new System.Drawing.Icon(picture, Forms.SystemInformation.SmallIconSize),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) dispatcher.InvokeAsync(OpenAsync);
        };

        void Name()
        {
            open.Text = Texts.Get("Tray.Open");
            exit.Text = Texts.Get("Tray.Exit");
        }
    }

    private void End()
    {
        _preferences.CloseToTrayChanged -= ShowIcon;
        Application.Current.SessionEnding -= OnSessionEnding;
        RemoveIcon();
    }

    /// <summary>Without this the icon stays visible until the mouse passes over it.</summary>
    private void RemoveIcon()
    {
        if (_icon is not { } icon) return;
        _icon = null;
        icon.Visible = false;
        icon.ContextMenuStrip?.Dispose();
        icon.Icon?.Dispose();
        icon.Dispose();
    }
}
