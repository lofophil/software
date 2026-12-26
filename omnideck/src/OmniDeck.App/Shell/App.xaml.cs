using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Themes;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Shell;

public partial class App : Application
{
    /// <summary>
    /// WPF shows a tooltip "for ever", which is a timer of 24.8 days, the largest number it can count to. When a tooltip opens
    /// just while another timer is due, WPF takes the 24.8 days for the earlier time, and the other timer stands still until
    /// a new one is started. That stopped the search now and then. With an ordinary number this cannot happen.
    /// </summary>
    private static readonly TimeSpan LongestTooltip = TimeSpan.FromHours(1);

    static App()
    {
        ToolTipService.ShowDurationProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata((int)LongestTooltip.TotalMilliseconds));
        SteadyPress.TurnOn();
    }

    /// <summary>Theme, texts and last-resort error handling. Called once, after InitializeComponent.</summary>
    public void Prepare(AppLog log)
    {
        ThemeSwitch.ShowWindows(dark: false);
        Texts.Apply(Texts.DefaultLanguage);

        DispatcherUnhandledException += (_, e) =>
        {
            log.Write("unhandled-ui", error: e.Exception);
            e.Handled = true;
            MessageBox.Show(Texts.Get("Error.Unexpected"), "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write("unhandled-fatal", error: e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Write("unobserved-task", error: e.Exception);
            e.SetObserved();
        };
    }
}
