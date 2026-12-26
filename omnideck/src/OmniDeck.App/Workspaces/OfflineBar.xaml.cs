using System.Windows;
using System.Windows.Controls;

namespace OmniDeck.App.Workspaces;

/// <summary>A strip above the columns while the computer is offline. It comes back at the next loss, even if closed once.</summary>
public partial class OfflineBar : UserControl
{
    private readonly NetworkState _network;

    public OfflineBar(NetworkState network)
    {
        InitializeComponent();
        _network = network;
        network.Changed += Show;
        Show();
    }

    private void Show() => Visibility = _network.IsOffline ? Visibility.Visible : Visibility.Collapsed;

    internal void Detach() => _network.Changed -= Show;

    private void OnClose(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;
}
