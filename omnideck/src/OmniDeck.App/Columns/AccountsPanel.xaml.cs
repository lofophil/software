using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Columns;

public sealed record AccountRow(Account Account, string Title, string InUse)
{
    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Title;
}

public partial class AccountsPanel : UserControl
{
    private readonly AppServices _services;

    public AccountsPanel(AppServices services)
    {
        InitializeComponent();
        _services = services;
        Loaded += (_, _) =>
        {
            services.AccountsChanged += Fill;
            Fill();
        };
        Unloaded += (_, _) => services.AccountsChanged -= Fill;
    }

    private void Fill() => Rows.ItemsSource = _services.Accounts.All().ConvertAll(a => new AccountRow(
        a, $"{Platform.DisplayNameOf(a.Site)} · {a.Name}", Texts.Format("Accounts.InUse", _services.Accounts.ColumnCount(a.Id))));

    private async void OnClear(object sender, RoutedEventArgs e)
    {
        var row = (AccountRow)((FrameworkElement)sender).DataContext;
        if (new ClearAccountWindow(row.Title) { Owner = Window.GetWindow(this) }.ShowDialog() != true) return;
        IsEnabled = false;
        try
        {
            var result = await _services.ClearAccountAsync(row.Account.Id);
            PendingNote.Visibility = result == ClearResult.FinishesOnNextStart ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            IsEnabled = true;
        }
    }
}
