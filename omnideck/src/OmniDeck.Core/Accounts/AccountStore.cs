using Microsoft.Data.Sqlite;
using OmniDeck.Core.Data;

namespace OmniDeck.Core.Accounts;

public sealed class AccountStore(Database db)
{
    public const int MaxNameLength = 40;
    private const string Select = "SELECT id, site, name, profile FROM accounts";

    public List<Account> All() => db.Query(Select + " ORDER BY id", Read);

    public List<Account> ForSite(string site) => db.Query(Select + " WHERE site=$s ORDER BY id", Read, ("$s", site));

    public Account? Find(long id) => db.Query(Select + " WHERE id=$id", Read, ("$id", id)).FirstOrDefault();

    public Account Create(string site, string name)
    {
        var id = db.Insert("INSERT INTO accounts(site, name, profile) VALUES($s, $n, $p)",
            ("$s", site), ("$n", name.Trim()), ("$p", NewProfileName()));
        return Find(id)!;
    }

    public bool NameExists(string site, string name) =>
        ForSite(site).Exists(a => string.Equals(a.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <param name="format">For example "账号 {0}".</param>
    public string SuggestName(string site, string format)
    {
        for (var n = ForSite(site).Count + 1; ; n++)
        {
            var name = string.Format(format, n);
            if (!NameExists(site, name)) return name;
        }
    }

    public int ColumnCount(long accountId) =>
        (int)db.Scalar<long>("SELECT COUNT(*) FROM columns WHERE account_id=$id", ("$id", accountId));

    internal static string NewProfileName() => "acc-" + Guid.NewGuid().ToString("N")[..16];

    private static Account Read(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3));
}
