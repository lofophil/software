using System.Windows;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Columns;

public partial class ClearAccountWindow : DialogWindow
{
    public ClearAccountWindow(string accountTitle)
    {
        InitializeComponent();
        Title = Texts.Format("Clear.Title", accountTitle);
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
