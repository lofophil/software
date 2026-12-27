using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OmniDeck.App.Shell;

/// <summary>
/// An ordinary window for one part of the app, for example a side panel or a diagram: it can be moved to another screen,
/// resized and maximised. It is not kept in front of the main window, but it is hidden and closed together with it.
/// </summary>
public sealed class PanelWindow : Window
{
    private readonly MainWindow _main;

    /// <param name="title">Key of the text in the title bar.</param>
    /// <param name="size">What it had before, or null for a size that suits the main window.</param>
    public PanelWindow(MainWindow main, UIElement content, string title, Size? size = null)
    {
        _main = main;
        Content = content;
        (MinWidth, MinHeight) = (400, 360);
        (Width, Height) = size is { } known
            ? (known.Width, known.Height)
            : (Math.Clamp(main.ActualWidth * 0.8, 640, 1200), Math.Clamp(main.ActualHeight * 0.9, 420, 900));
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 13;
        SetResourceReference(TitleProperty, title);
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        main.IsVisibleChanged += OnMainVisible;
        main.Closed += OnMainClosed;
        Closed += (_, _) =>
        {
            main.IsVisibleChanged -= OnMainVisible;
            main.Closed -= OnMainClosed;
        };
    }

    /// <summary>Shows it in the middle of the main window, or brings it forward when it is already open.</summary>
    public void Present()
    {
        if (!IsLoaded)
        {
            // Only needed to find the place. An owned window could never go behind the main window.
            (Owner, WindowStartupLocation) = (_main, WindowStartupLocation.CenterOwner);
            Show();
            Owner = null;
            return;
        }
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    /// <summary>The main window can be hidden while only the icon in the notification area is left.</summary>
    private void OnMainVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_main.IsVisible) Show();
        else Hide();
    }

    private void OnMainClosed(object? sender, EventArgs e) => Close();
}
