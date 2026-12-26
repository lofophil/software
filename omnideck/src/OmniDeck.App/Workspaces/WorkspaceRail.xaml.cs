using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Workspaces;

/// <summary>One workspace in the side rail.</summary>
public sealed record RailItem(long Id, string Name, bool IsCurrent, bool IsElsewhere)
{
    public string Letter => Name.Length > 0 ? StringInfo.GetNextTextElement(Name) : "";

    /// <summary>The full name, because the rail cuts long ones off.</summary>
    public string ToolTip => IsElsewhere ? Texts.Format("Workspace.Elsewhere", Name) : Name;

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Name;
}

/// <summary>The workspaces at the left edge of a window. The right mouse button offers rename, delete and a window of its own.</summary>
public partial class WorkspaceRail : UserControl
{
    private readonly WorkspaceManager _manager;
    private readonly WindowDecks _decks;

    internal WorkspaceRail(WorkspaceManager manager, WindowDecks decks)
    {
        InitializeComponent();
        _manager = manager;
        _decks = decks;
        manager.Changed += Show;
        decks.Window.Closed += (_, _) => manager.Changed -= Show;
        decks.Window.Loaded += (_, _) => Show();
    }

    private void Show() => Items.ItemsSource = _manager.Store.All().ConvertAll(w =>
        new RailItem(w.Id, w.Name, w.Id == _decks.Current.WorkspaceId, _manager.IsShownElsewhere(w.Id, _decks)));

    private async void OnOpen(object sender, RoutedEventArgs e) =>
        await _manager.ShowAsync(((RailItem)((Button)sender).DataContext).Id, _decks.Window);

    private void OnMenu(object sender, ContextMenuEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu = BuildMenu((RailItem)button.DataContext);
    }

    internal ContextMenu BuildMenu(RailItem item)
    {
        var window = ColumnView.MenuEntry("Workspace.OpenInWindow", "Icon.External", () => _ = _manager.OpenInNewWindowAsync(item.Id, _decks.Window));
        window.IsEnabled = !item.IsCurrent && !item.IsElsewhere;
        var delete = ColumnView.MenuEntry("Workspace.Delete", "Icon.Delete", () => Delete(item));
        delete.IsEnabled = _manager.Store.All().Count > 1;
        var menu = new ContextMenu
        {
            Items =
            {
                window,
                new Separator(),
                ColumnView.MenuEntry("Workspace.Rename", "Icon.Rename", () => Rename(item)),
                delete,
            },
        };
        if (_manager.Windows.Count > 1)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(ColumnView.MenuEntry("Workspace.CloseAll", "Icon.Close", _manager.CloseAllWindows));
        }
        return menu;
    }

    private async void OnNew(object sender, RoutedEventArgs e)
    {
        var dialog = new WorkspaceNameWindow("Workspace.NewTitle", "Workspace.Create", "", name => _manager.Store.CheckName(name)) { Owner = _decks.Window };
        if (dialog.ShowDialog() == true) await _manager.CreateAsync(dialog.WorkspaceName, _decks.Window);
    }

    private void Rename(RailItem item)
    {
        var dialog = new WorkspaceNameWindow("Workspace.RenameTitle", "Workspace.Rename", item.Name, name => _manager.Store.CheckName(name, item.Id))
        {
            Owner = _decks.Window,
        };
        if (dialog.ShowDialog() == true) _manager.Rename(item.Id, dialog.WorkspaceName);
    }

    private async void Delete(RailItem item)
    {
        if (new DeleteWorkspaceWindow(item.Name) { Owner = _decks.Window }.ShowDialog() == true) await _manager.DeleteAsync(item.Id);
    }
}
