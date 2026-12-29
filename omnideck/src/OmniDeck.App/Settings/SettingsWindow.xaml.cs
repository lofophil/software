using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Settings;

/// <summary>Every change takes effect and is saved at once; there is nothing to confirm.</summary>
public partial class SettingsWindow : Window
{
    public const string LicensesFile = "THIRD-PARTY-NOTICES.txt";
    private readonly AppServices _services;
    private readonly Preferences _preferences;

    public SettingsWindow(AppServices services)
    {
        InitializeComponent();
        _services = services;
        _preferences = Preferences.Of(services);

        // Small screens, or large scaling: the content scrolls.
        var area = SystemParameters.WorkArea;
        (MinWidth, Width) = (Math.Min(MinWidth, area.Width), Math.Min(Width, area.Width));
        Height = Math.Min(Height, area.Height);

        ChineseButton.IsChecked = _preferences.Language == (string)ChineseButton.Tag;
        EnglishButton.IsChecked = _preferences.Language == (string)EnglishButton.Tag;
        LightButton.IsChecked = _preferences.Theme == AppTheme.Light;
        DarkButton.IsChecked = _preferences.Theme == AppTheme.Dark;
        TraySwitch.IsChecked = _preferences.CloseToTray;
        CopySwitch.IsChecked = _preferences.CopiesWords;

        AccountsHost.Content = Accounts = new AccountsPanel(services);
        AiHost.Content = Ai = new AiPanel(services);
        Closing += (_, _) => Ai.Finish(); // the button that closes the window does not take the keyboard from a field
        // Described instead of written out, because the full path contains the name of the Windows user.
        PlaceText.SetResourceReference(TextBlock.TextProperty, services.Paths switch
        {
            { IsChosen: true } => "Settings.PlaceChosen",
            { IsPortable: true } => "Settings.PlacePortable",
            _ => "Settings.PlaceInstalled",
        });
        VersionText.Text = typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    internal AccountsPanel Accounts { get; }
    internal AiPanel Ai { get; }

    /// <summary>
    /// For the assistant. When it has a window of its own, these settings belong to that one: it can be on another screen
    /// than the main window, which may be minimised.
    /// </summary>
    public void ShowAi()
    {
        AiButton.IsChecked = true;
        if (!IsLoaded && Owner is MainWindow { Assistant.OwnWindow: { } own }) Owner = own;
    }

    /// <summary>Opens a folder or a text file with Windows. Tests replace it.</summary>
    internal Action<string> OpenPath { get; set; } = path =>
    {
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    };

    // Checked instead of Click: a screen reader changes these without clicking.
    // Filling the window raises it too, but a value that is already set changes nothing.
    private void OnLanguage(object sender, RoutedEventArgs e) => _preferences.SetLanguage((string)((RadioButton)sender).Tag);
    private void OnTheme(object sender, RoutedEventArgs e) => _preferences.SetTheme(sender == DarkButton ? AppTheme.Dark : AppTheme.Light);
    private void OnTray(object sender, RoutedEventArgs e) => _preferences.SetCloseToTray(TraySwitch.IsChecked == true);
    private void OnCopyWords(object sender, RoutedEventArgs e) => _preferences.CopiesWords = CopySwitch.IsChecked == true;
    private void OnFolder(object sender, RoutedEventArgs e) => OpenPath(_services.Paths.Root);
    private void OnLicenses(object sender, RoutedEventArgs e) => OpenPath(Path.Combine(AppContext.BaseDirectory, LicensesFile));
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
