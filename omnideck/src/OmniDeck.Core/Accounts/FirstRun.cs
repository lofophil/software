using OmniDeck.Core.Data;

namespace OmniDeck.Core.Accounts;

public static class FirstRun
{
    /// <summary>Creates the first workspace with one column per platform. Does nothing if any workspace exists.</summary>
    public static void EnsureDefaults(Database db, string workspaceName, string accountName)
    {
        var columns = new ColumnStore(db);
        if (columns.Workspaces().Count > 0) return;
        var accounts = new AccountStore(db);
        db.InTransaction(() =>
        {
            var workspace = columns.AddWorkspace(workspaceName);
            foreach (var platform in Platform.All)
            {
                var account = accounts.ForSite(platform.Site).FirstOrDefault() ?? accounts.Create(platform.Site, accountName);
                columns.Add(workspace, account.Id, platform.HomeUrl);
            }
        });
    }
}
