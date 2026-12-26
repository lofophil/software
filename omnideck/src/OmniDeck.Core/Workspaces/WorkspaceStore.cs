using OmniDeck.Core.Data;

namespace OmniDeck.Core.Workspaces;

/// <summary>A window and the workspace it shows. The bounds are those of the window when it is not maximised.</summary>
public sealed record SavedWindow(long Id, long WorkspaceId, PixelRect Bounds, bool Maximized);

public enum WorkspaceNameProblem { None, Empty, TooLong, Used }

/// <summary>Names, layouts and windows of workspaces. Columns are handled by <see cref="ColumnStore"/>.</summary>
public sealed class WorkspaceStore(Database db)
{
    public const int MaxNameLength = 30;
    public const double MinRatio = 0.2;
    public const double MaxRatio = 0.8;

    private readonly ColumnStore _columns = new(db);

    public List<Workspace> All() => _columns.Workspaces();

    /// <param name="except">The workspace being renamed; it may keep its own name.</param>
    public WorkspaceNameProblem CheckName(string name, long? except = null)
    {
        name = name.Trim();
        if (name.Length == 0) return WorkspaceNameProblem.Empty;
        if (name.Length > MaxNameLength) return WorkspaceNameProblem.TooLong;
        return All().Exists(w => w.Id != except && string.Equals(w.Name, name, StringComparison.CurrentCultureIgnoreCase))
            ? WorkspaceNameProblem.Used
            : WorkspaceNameProblem.None;
    }

    public long Create(string name)
    {
        Require(name, null);
        return _columns.AddWorkspace(name.Trim());
    }

    public void Rename(long id, string name)
    {
        Require(name, id);
        db.Execute("UPDATE workspaces SET name=$n WHERE id=$id", ("$n", name.Trim()), ("$id", id));
    }

    private void Require(string name, long? except)
    {
        if (CheckName(name, except) is var problem and not WorkspaceNameProblem.None)
            throw new ArgumentException($"Unusable workspace name: {problem}", nameof(name));
    }

    /// <summary>Deletes the workspace with its columns and window. Accounts and favourites stay. The last one is kept.</summary>
    /// <returns>False when it is the only workspace.</returns>
    public bool Delete(long id)
    {
        var deleted = false;
        db.InTransaction(() =>
        {
            if (db.Scalar<long>("SELECT COUNT(*) FROM workspaces") > 1)
                deleted = db.Execute("DELETE FROM workspaces WHERE id=$id", ("$id", id)) > 0;
        });
        return deleted;
    }

    /// <summary>An unknown name, for example from a later version, falls back to columns.</summary>
    public static LayoutKind ParseLayout(string name) =>
        Enum.TryParse<LayoutKind>(name, ignoreCase: true, out var kind) && Enum.IsDefined(kind) ? kind : LayoutKind.Columns;

    public static double ClampRatio(double ratio) =>
        double.IsFinite(ratio) ? Math.Clamp(ratio, MinRatio, MaxRatio) : 0.45;

    public void SaveLayout(long id, LayoutKind layout, double mainRatio) =>
        db.Execute("UPDATE workspaces SET layout=$l, main_ratio=$r WHERE id=$id",
            ("$l", layout.ToString().ToLowerInvariant()), ("$r", ClampRatio(mainRatio)), ("$id", id));

    // ---- Windows ----

    /// <summary>The windows to open at the next start, oldest first. A workspace never appears twice.</summary>
    public List<SavedWindow> Windows() => db.Query(
        "SELECT id, workspace_id, x, y, w, h, maximized FROM windows ORDER BY id",
        r => new SavedWindow(r.GetInt64(0), r.GetInt64(1),
            new PixelRect(r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5)), r.GetInt64(6) != 0))
        .DistinctBy(w => w.WorkspaceId).ToList();

    public long AddWindow(long workspaceId, PixelRect bounds, bool maximized) => db.Insert(
        "INSERT INTO windows(workspace_id, x, y, w, h, maximized) VALUES($s, $x, $y, $w, $h, $m)",
        ("$s", workspaceId), ("$x", bounds.X), ("$y", bounds.Y), ("$w", bounds.Width), ("$h", bounds.Height), ("$m", maximized ? 1 : 0));

    public void SaveWindow(SavedWindow window) => db.Execute(
        "UPDATE windows SET workspace_id=$s, x=$x, y=$y, w=$w, h=$h, maximized=$m WHERE id=$id",
        ("$s", window.WorkspaceId), ("$x", window.Bounds.X), ("$y", window.Bounds.Y),
        ("$w", window.Bounds.Width), ("$h", window.Bounds.Height), ("$m", window.Maximized ? 1 : 0), ("$id", window.Id));

    public void RemoveWindow(long id) => db.Execute("DELETE FROM windows WHERE id=$id", ("$id", id));
}
