using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Data.Sqlite;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.Core.Library;

/// <param name="Url">Empty for a text that comes from no web page.</param>
/// <param name="Text">Words the user had selected on the page. Empty for a saved page or link.</param>
/// <param name="Tags">Separated by single spaces.</param>
/// <param name="AccountId">The account it was seen with, or null when that is unknown or the account is gone.</param>
/// <param name="DeletedAt">Set while the favourite is in the recycle bin.</param>
public sealed record Favorite(
    long Id, string Url, string Title, string Note, string Tags, string Text,
    string Site, long? AccountId, DateTimeOffset CreatedAt, DateTimeOffset? DeletedAt)
{
    public IReadOnlyList<string> TagList => Tags.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Which addresses can be saved: web pages without a user name or password in the address, and no sign-in pages,
    /// whose addresses can hold one-time codes. Favourites are stored and exported as plain text.
    /// </summary>
    public static bool TryParseUrl(string? text, [NotNullWhen(true)] out Uri? url) =>
        Uri.TryCreate(text, UriKind.Absolute, out url)
        && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
        && url.Host.Length > 0 && url.UserInfo.Length == 0 && !SignInPages.Contains(url);

    /// <summary>
    /// One space between tags, no repeats. Commas and the Chinese "、" separate too. Hashtags lose their signs,
    /// also in the way of Weibo, "#one##two#". A sign after a word stays, as in "C#".
    /// </summary>
    public static string CleanTags(string? tags) => string.Join(' ',
        new string((tags ?? "").Select(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ',' or '，' or '、' ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(t => t[0] is '#' or '＃' ? t.Split(['#', '＃'], StringSplitOptions.RemoveEmptyEntries) : [t])
            .Distinct(StringComparer.OrdinalIgnoreCase));
}

/// <summary>Saved pages, links and texts, and the recycle bin. Every change is written at once.</summary>
public sealed class FavoriteStore(Database db, TimeProvider? clock = null)
{
    internal const string Select =
        "SELECT id, url, title, note, tags, text, site, account_id, created_at, deleted_at FROM favorites ";
    internal const string NewestFirst = " ORDER BY created_at DESC, id DESC";

    // Always UTC and the same length, so that sorting the text sorts the times.
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Favorite? Get(long id) => db.Query(Select + "WHERE id=$id", Read, ("$id", id)).FirstOrDefault();

    /// <summary>Everything that is not in the recycle bin, newest first.</summary>
    public List<Favorite> All() => db.Query(Select + "WHERE deleted_at IS NULL" + NewestFirst, Read);

    /// <summary>The recycle bin, last deleted first.</summary>
    public List<Favorite> Trash() => db.Query(Select + "WHERE deleted_at IS NOT NULL ORDER BY deleted_at DESC, id DESC", Read);

    public int Count() => (int)db.Scalar<long>("SELECT COUNT(*) FROM favorites WHERE deleted_at IS NULL");

    public int TrashCount() => (int)db.Scalar<long>("SELECT COUNT(*) FROM favorites WHERE deleted_at IS NOT NULL");

    /// <summary>The favourite for a page or link, if this address is saved. Texts taken from the page do not count.</summary>
    public Favorite? FindPage(string url) =>
        Favorite.TryParseUrl(url, out var parsed) && Find(parsed.AbsoluteUri, "") is { DeletedAt: null } found ? found : null;

    /// <summary>
    /// Saves a page, a link, or a text selected on a page. The same page or text is never saved twice:
    /// the existing favourite is returned, and is taken out of the recycle bin if it was there.
    /// </summary>
    /// <param name="title">The address is used when this is blank.</param>
    /// <param name="site">Where the user has it from, when that is not the site of the address.</param>
    public Favorite Save(Uri url, string? title, long? accountId, string text = "", string? site = null)
    {
        var address = url.AbsoluteUri;
        if (!Favorite.TryParseUrl(address, out _)) throw new ArgumentException("Only plain web addresses can be saved", nameof(url));
        return Save(address, site ?? Platform.SiteOf(url), title, accountId, text.Trim());
    }

    /// <summary>Saves a text that comes from no web page, for example from a chat. Its address stays empty.</summary>
    public Favorite SaveText(string site, string title, string text)
    {
        text = text.Trim();
        if (text.Length == 0) throw new ArgumentException("There is nothing to save", nameof(text));
        return Save("", site, title, null, text);
    }

    private Favorite Save(string address, string site, string? title, long? accountId, string text)
    {
        title = string.Join(' ', (title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        long id = 0;
        db.InTransaction(() =>
        {
            var existing = Find(address, text);
            if (existing is null)
                id = db.Insert(
                    "INSERT INTO favorites(url, title, text, site, account_id, created_at) VALUES($u, $t, $x, $s, $a, $c)",
                    ("$u", address), ("$t", title.Length > 0 ? title : address), ("$x", text),
                    ("$s", site), ("$a", accountId), ("$c", Now()));
            else
            {
                id = existing.Id;
                // Saved again on purpose, so it belongs at the top again. Tags and note are kept.
                if (existing.DeletedAt is not null)
                    db.Execute("UPDATE favorites SET deleted_at=NULL, created_at=$c WHERE id=$id", ("$c", Now()), ("$id", id));
            }
        });
        return Get(id)!;
    }

    /// <summary>Changes the words the user can edit. A blank title leaves the old one.</summary>
    public void Edit(long id, string title, string tags, string note) => db.Execute(
        "UPDATE favorites SET title=CASE WHEN $t='' THEN title ELSE $t END, tags=$g, note=$n WHERE id=$id",
        ("$t", title.Trim()), ("$g", Favorite.CleanTags(tags)), ("$n", note.Trim()), ("$id", id));

    public void MoveToTrash(long id) =>
        db.Execute("UPDATE favorites SET deleted_at=$d WHERE id=$id AND deleted_at IS NULL", ("$d", Now()), ("$id", id));

    public void Restore(long id) => db.Execute("UPDATE favorites SET deleted_at=NULL WHERE id=$id", ("$id", id));

    /// <summary>Removes one favourite for good. Only works from the recycle bin.</summary>
    public void DeleteForever(long id) => db.Execute("DELETE FROM favorites WHERE id=$id AND deleted_at IS NOT NULL", ("$id", id));

    public void EmptyTrash() => db.Execute("DELETE FROM favorites WHERE deleted_at IS NOT NULL");

    private Favorite? Find(string address, string text) => db.Query(
        Select + "WHERE url=$u AND text=$x ORDER BY deleted_at IS NOT NULL, id DESC LIMIT 1", Read, ("$u", address), ("$x", text)).FirstOrDefault();

    private string Now() => _clock.GetUtcNow().UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    internal static Favorite Read(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetInt64(7), Time(r.GetString(8)), r.IsDBNull(9) ? null : Time(r.GetString(9)));
}
