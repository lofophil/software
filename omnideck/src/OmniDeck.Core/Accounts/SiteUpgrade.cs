using Microsoft.Data.Sqlite;
using OmniDeck.Core.Data;

namespace OmniDeck.Core.Accounts;

/// <summary>
/// A site that used to be a custom address can become a built-in platform in a new version, as YouTube did in 2.0.
/// Accounts and favourites saved under its domain move to the platform. Their logins and columns stay as they are.
/// </summary>
public static class SiteUpgrade
{
    /// <summary>Call at every start, before the first window. Does nothing when everything is up to date.</summary>
    public static void Apply(Database db, AppLog log)
    {
        var accounts = new AccountStore(db);
        var moving = accounts.All().FindAll(a => PlatformFor(a.Site) is not null);
        var sites = db.Query("SELECT DISTINCT site FROM favorites", r => r.GetString(0)).FindAll(s => PlatformFor(s) is not null);
        if (moving.Count == 0 && sites.Count == 0) return;
        try
        {
            db.BackUp();
            db.InTransaction(() =>
            {
                foreach (var account in moving)
                {
                    var site = PlatformFor(account.Site)!;
                    db.Execute("UPDATE accounts SET site=$s, name=$n WHERE id=$id",
                        ("$s", site), ("$n", FreeName(accounts, site, account.Name)), ("$id", account.Id));
                }
                foreach (var site in sites)
                    db.Execute("UPDATE favorites SET site=$new WHERE site=$old", ("$new", PlatformFor(site)), ("$old", site));
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Nothing has changed. The accounts still work under their domain, and the next start tries again.
            log.Write("site-upgrade-failed", error: e);
        }
    }

    /// <summary>
    /// The platform a saved domain belongs to now, or null when nothing has to change. Sogou stays a custom address where it was one: the
    /// user has added a search engine, and the articles of WeChat are only a part of it.
    /// </summary>
    private static string? PlatformFor(string site)
    {
        if (Platform.BySite(site) is not null || !Uri.TryCreate($"https://{site}/", UriKind.Absolute, out var uri)) return null;
        return Platform.BySite(Platform.SiteOf(uri)) is { HasSignIn: true } platform ? platform.Site : null;
    }

    /// <summary>Two domains can become one platform, and both may have an account of the same name.</summary>
    private static string FreeName(AccountStore accounts, string site, string name)
    {
        var free = name;
        for (var n = 2; accounts.NameExists(site, free); n++)
        {
            var suffix = $" ({n})";
            free = name[..Math.Min(name.Length, AccountStore.MaxNameLength - suffix.Length)] + suffix;
        }
        return free;
    }
}
