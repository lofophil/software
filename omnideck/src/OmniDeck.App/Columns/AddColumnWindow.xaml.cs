using System.Windows;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Columns;

public partial class AddColumnWindow : DialogWindow
{
    public AddColumnWindow(AddColumnModel model)
    {
        InitializeComponent();
        DataContext = model;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Docks)) NameButton(model);
        };
        NameButton(model);
        Sites.SelectionChanged += (_, _) =>
        {
            if (model.IsCustom) Dispatcher.InvokeAsync(UrlBox.Focus);
        };
    }

    private void NameButton(AddColumnModel model) =>
        ConfirmButton.SetResourceReference(ContentProperty, model.Docks ? "Add.DockConfirm" : "Add.Confirm");

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
