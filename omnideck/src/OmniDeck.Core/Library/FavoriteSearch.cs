using OmniDeck.Core.Data;

namespace OmniDeck.Core.Library;

/// <summary>Searches titles, notes, tags and saved texts. The recycle bin is not searched.</summary>
public sealed class FavoriteSearch(Database db)
{
    /// <summary>The index holds groups of three characters, so it cannot find anything shorter.</summary>
    private const int IndexedLength = 3;

    /// <summary>
    /// Finds favourites that contain every word, each in any of the four fields, newest first.
    /// Words are separated by spaces. Without any word, everything is returned.
    /// </summary>
    public List<Favorite> Find(string? text)
    {
        var conditions = new List<string> { "deleted_at IS NULL" };
        var args = new List<(string, object?)>();
        var indexed = new List<string>();

        // A zero character would end the search text early inside SQLite.
        foreach (var word in (text ?? "").Replace('\0', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.EnumerateRunes().Count() >= IndexedLength)
            {
                indexed.Add($"\"{word.Replace("\"", "\"\"")}\"");
                continue;
            }
            var name = "$w" + args.Count;
            conditions.Add($@"(title LIKE {name} ESCAPE '\' OR note LIKE {name} ESCAPE '\' OR tags LIKE {name} ESCAPE '\' OR text LIKE {name} ESCAPE '\')");
            args.Add((name, $"%{word.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_")}%"));
        }
        if (indexed.Count > 0)
        {
            conditions.Add("id IN (SELECT rowid FROM favorites_fts WHERE favorites_fts MATCH $match)");
            args.Add(("$match", string.Join(" AND ", indexed)));
        }
        return db.Query(FavoriteStore.Select + "WHERE " + string.Join(" AND ", conditions) + FavoriteStore.NewestFirst,
            FavoriteStore.Read, args.ToArray());
    }
}
