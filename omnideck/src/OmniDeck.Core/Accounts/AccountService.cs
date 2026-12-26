using System.Text.RegularExpressions;
using OmniDeck.Core.Data;

namespace OmniDeck.Core.Accounts;

/// <summary>Deletes a WebView2 profile while the browser is running.</summary>
public interface IProfileEraser
{
    Task EraseAsync(string profile);
}

public enum ClearResult { Cleared, FinishesOnNextStart }

/// <summary>Removes all login data of one account and leaves every other account alone.</summary>
public sealed partial class AccountService(Database db, AccountStore accounts, string webViewFolder, AppLog log)
{
    public string ProfileFolder(string profile) => Path.Combine(webViewFolder, "EBWebView", "WV2Profile_" + profile);

    /// <summary>
    /// The account moves to a fresh profile before anything is deleted, so an interruption at any
    /// point can leave files behind but can never bring the old login back.
    /// The caller must have closed the account's pages, and reopens them afterwards.
    /// </summary>
    public async Task<ClearResult> ClearAsync(long accountId, IProfileEraser eraser)
    {
        var old = accounts.Find(accountId) ?? throw new ArgumentException("Unknown account", nameof(accountId));
        db.InTransaction(() =>
        {
            db.Execute("INSERT OR IGNORE INTO pending_delete(profile) VALUES($p)", ("$p", old.Profile));
            db.Execute("UPDATE accounts SET profile=$p WHERE id=$id", ("$p", AccountStore.NewProfileName()), ("$id", accountId));
        });

        if (Directory.Exists(ProfileFolder(old.Profile)))
        {
            try
            {
                await eraser.EraseAsync(old.Profile);
            }
            catch (Exception e)
            {
                log.Write("account-erase-failed", error: e); // the profile stays in pending_delete
            }
        }
        return Confirm(old.Profile) ? ClearResult.Cleared : ClearResult.FinishesOnNextStart;
    }

    public List<string> Pending() => db.Query("SELECT profile FROM pending_delete ORDER BY profile", r => r.GetString(0));

    /// <summary>Finishes interrupted deletions. Call before the browser environment is created.</summary>
    public void PurgePending()
    {
        foreach (var profile in Pending())
        {
            if (!ProfilePattern().IsMatch(profile))
            {
                // Never build a delete path from a name this app could not have written.
                log.Write("account-purge-bad-name");
                continue;
            }
            try
            {
                var folder = ProfileFolder(profile);
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Write("account-purge-failed", error: e);
            }
            Confirm(profile);
        }
    }

    private bool Confirm(string profile)
    {
        if (Directory.Exists(ProfileFolder(profile))) return false;
        db.Execute("DELETE FROM pending_delete WHERE profile=$p", ("$p", profile));
        return true;
    }

    [GeneratedRegex("^acc-[0-9a-f]{16}$")]
    private static partial Regex ProfilePattern();
}
