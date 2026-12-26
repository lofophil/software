using System.Windows;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Workspaces;

public partial class DeleteWorkspaceWindow : DialogWindow
{
    public DeleteWorkspaceWindow(string workspaceName)
    {
        InitializeComponent();
        Title = Texts.Format("Workspace.DeleteTitle", workspaceName);
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
