using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Shell;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Workspaces;

/// <summary>Asks for the name of a new or renamed workspace.</summary>
public partial class WorkspaceNameWindow : DialogWindow
{
    private readonly Func<string, WorkspaceNameProblem> _check;

    /// <param name="title">Text key.</param>
    /// <param name="confirm">Text key of the button.</param>
    public WorkspaceNameWindow(string title, string confirm, string name, Func<string, WorkspaceNameProblem> check)
    {
        _check = check;
        InitializeComponent();
        SetResourceReference(TitleProperty, title);
        ConfirmButton.SetResourceReference(ContentProperty, confirm);
        NameBox.Text = name;
        NameBox.SelectAll();
        Check();
    }

    public string WorkspaceName => NameBox.Text.Trim();

    private void OnNameChanged(object sender, TextChangedEventArgs e) => Check();

    private void Check()
    {
        var problem = _check(NameBox.Text);
        ConfirmButton.IsEnabled = problem == WorkspaceNameProblem.None;
        ErrorText.Text = problem switch
        {
            // An empty box needs no complaint, the button is off.
            WorkspaceNameProblem.Used => Texts.Get("Workspace.NameUsed"),
            WorkspaceNameProblem.TooLong => Texts.Format("Workspace.NameTooLong", WorkspaceStore.MaxNameLength),
            _ => "",
        };
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
