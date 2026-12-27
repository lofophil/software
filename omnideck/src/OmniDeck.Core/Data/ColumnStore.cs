using Microsoft.Data.Sqlite;

namespace OmniDeck.Core.Data;

/// <summary>Reads and writes the columns of a workspace. Every change is saved at once.</summary>
public sealed class ColumnStore(Database db)
{
    private const string Fields = "id, workspace_id, account_id, home_url, sort, width, zoom, sound, keep_alive";

    public List<Workspace> Workspaces() => db.Query(
        "SELECT id, name, sort, layout, main_ratio, active_column_id, maximized, scroll_index, row_ratio, grid_ratio FROM workspaces ORDER BY sort, id",
        r => new Workspace(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetDouble(4),
            NullableId(r, 5), NullableId(r, 6), r.GetInt32(7)) { RowRatio = r.GetDouble(8), GridRatio = r.GetDouble(9) });

    public Workspace? Workspace(long id) => Workspaces().Find(w => w.Id == id);

    public long AddWorkspace(string name) => db.Insert(
        "INSERT INTO workspaces(name, sort) VALUES($n, (SELECT COALESCE(MAX(sort), -1) + 1 FROM workspaces))", ("$n", name));

    /// <summary>Saves which column is current, which is maximised, and how far the deck is scrolled.</summary>
    public void SaveView(long workspaceId, long? activeColumnId, long? maximizedColumnId, int scrollIndex) => db.Execute(
        "UPDATE workspaces SET active_column_id=$a, maximized=$m, scroll_index=$s WHERE id=$id",
        ("$a", activeColumnId), ("$m", maximizedColumnId), ("$s", scrollIndex), ("$id", workspaceId));

    /// <summary>Saves where the lines between the pages of "main" and "grid" stand.</summary>
    public void SaveSplit(long workspaceId, double rowRatio, double gridRatio) => db.Execute(
        "UPDATE workspaces SET row_ratio=$r, grid_ratio=$g WHERE id=$id", ("$r", rowRatio), ("$g", gridRatio), ("$id", workspaceId));

    public List<DeckColumn> Columns(long workspaceId) => db.Query(
        $"SELECT {Fields} FROM columns WHERE workspace_id=$w ORDER BY sort, id", Read, ("$w", workspaceId));

    public DeckColumn? Column(long id) =>
        db.Query($"SELECT {Fields} FROM columns WHERE id=$id", Read, ("$id", id)).FirstOrDefault();

    /// <summary>Adds a column at <paramref name="index"/>, or at the end when it is null.</summary>
    public DeckColumn Add(long workspaceId, long accountId, string homeUrl, int? index = null)
    {
        long id = 0;
        db.InTransaction(() =>
        {
            var order = Columns(workspaceId).ConvertAll(c => c.Id);
            id = db.Insert("INSERT INTO columns(workspace_id, account_id, home_url, sort) VALUES($w, $a, $u, $s)",
                ("$w", workspaceId), ("$a", accountId), ("$u", homeUrl), ("$s", order.Count));
            order.Insert(Math.Clamp(index ?? order.Count, 0, order.Count), id);
            SaveOrder(order);
        });
        return Column(id)!;
    }

    public void Remove(long id) => db.Execute("DELETE FROM columns WHERE id=$id", ("$id", id));

    public void SaveOrder(IReadOnlyList<long> columnIds) => db.InTransaction(() =>
    {
        for (var i = 0; i < columnIds.Count; i++)
            db.Execute("UPDATE columns SET sort=$s WHERE id=$id", ("$s", i), ("$id", columnIds[i]));
    });

    /// <summary>Saves width, zoom, sound and keep-alive. Position changes go through <see cref="SaveOrder"/>.</summary>
    public void Update(DeckColumn c) => db.Execute(
        "UPDATE columns SET width=$w, zoom=$z, sound=$s, keep_alive=$k WHERE id=$id",
        ("$w", c.Width), ("$z", c.Zoom), ("$s", c.Sound.ToString().ToLowerInvariant()), ("$k", c.KeepAlive ? 1 : 0), ("$id", c.Id));

    private static long? NullableId(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    private static DeckColumn Read(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetInt32(4),
        Math.Max(DeckColumn.MinWidth, r.GetDouble(5)), DeckColumn.ClampZoom(r.GetDouble(6)),
        Enum.Parse<SoundMode>(r.GetString(7), ignoreCase: true), r.GetInt64(8) != 0);
}
