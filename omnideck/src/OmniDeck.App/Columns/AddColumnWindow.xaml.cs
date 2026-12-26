using System.Windows;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Columns;

public partial class AddColumnWindow : DialogWindow
{
    public AddColumnWindow(AddColumnModel model)
    {
        InitializeComponent();
        DataContext = model;
        Sites.SelectionChanged += (_, _) =>
        {
            if (model.IsCustom) Dispatcher.InvokeAsync(UrlBox.Focus);
        };
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
