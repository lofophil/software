using System.Globalization;
using Microsoft.Data.Sqlite;

namespace OmniDeck.Core.Data;

public enum DatabaseOpenResult { Normal, RestoredFromBackup, CreatedAfterDamage }

/// <summary>The database was written by a newer OmniDeck. Opening it could lose data.</summary>
public sealed class DatabaseTooNewException : Exception;

/// <summary>Owns the single SQLite connection. All calls are serialised.</summary>
public sealed class Database : IDisposable
{
    /// <summary>Append only. Entry N upgrades the schema from version N to N + 1. Only a test replaces the list.</summary>
    internal static string[] Migrations { get; set; } =
    [
        """
        CREATE TABLE accounts(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            site TEXT NOT NULL,
            name TEXT NOT NULL,
            profile TEXT NOT NULL UNIQUE,
            UNIQUE(site, name));
        CREATE TABLE workspaces(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            sort INTEGER NOT NULL,
            layout TEXT NOT NULL DEFAULT 'columns',
            main_ratio REAL NOT NULL DEFAULT 0.45,
            active_column_id INTEGER,
            maximized INTEGER,
            scroll_index INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE columns(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id INTEGER NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
            account_id INTEGER NOT NULL REFERENCES accounts(id),
            home_url TEXT NOT NULL,
            sort INTEGER NOT NULL,
            width REAL NOT NULL DEFAULT 400,
            zoom REAL NOT NULL DEFAULT 1,
            sound TEXT NOT NULL DEFAULT 'auto' CHECK(sound IN ('auto', 'muted', 'on')),
            keep_alive INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX ix_columns_workspace ON columns(workspace_id, sort);
        CREATE INDEX ix_columns_account ON columns(account_id);
        CREATE TABLE windows(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id INTEGER NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
            x INTEGER NOT NULL, y INTEGER NOT NULL, w INTEGER NOT NULL, h INTEGER NOT NULL,
            maximized INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE favorites(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            url TEXT NOT NULL,
            title TEXT NOT NULL DEFAULT '',
            note TEXT NOT NULL DEFAULT '',
            tags TEXT NOT NULL DEFAULT '',
            text TEXT NOT NULL DEFAULT '',
            site TEXT NOT NULL,
            account_id INTEGER REFERENCES accounts(id) ON DELETE SET NULL,
            created_at TEXT NOT NULL,
            deleted_at TEXT);
        CREATE INDEX ix_favorites_url ON favorites(url);
        CREATE VIRTUAL TABLE favorites_fts USING fts5(
            title, note, tags, text, content='favorites', content_rowid='id', tokenize='trigram');
        CREATE TRIGGER favorites_ai AFTER INSERT ON favorites BEGIN
            INSERT INTO favorites_fts(rowid, title, note, tags, text)
            VALUES (new.id, new.title, new.note, new.tags, new.text);
        END;
        CREATE TRIGGER favorites_ad AFTER DELETE ON favorites BEGIN
            INSERT INTO favorites_fts(favorites_fts, rowid, title, note, tags, text)
            VALUES ('delete', old.id, old.title, old.note, old.tags, old.text);
        END;
        CREATE TRIGGER favorites_au AFTER UPDATE ON favorites BEGIN
            INSERT INTO favorites_fts(favorites_fts, rowid, title, note, tags, text)
            VALUES ('delete', old.id, old.title, old.note, old.tags, old.text);
            INSERT INTO favorites_fts(rowid, title, note, tags, text)
            VALUES (new.id, new.title, new.note, new.tags, new.text);
        END;
        CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE pending_delete(profile TEXT PRIMARY KEY);
        """,
        // The lines between the pages of "main" and "grid" can be dragged.
        """
        ALTER TABLE workspaces ADD COLUMN row_ratio REAL NOT NULL DEFAULT 0.5;
        ALTER TABLE workspaces ADD COLUMN grid_ratio REAL NOT NULL DEFAULT 0.5;
        """,
    ];

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;
    private SqliteTransaction? _transaction;

    private Database(string file)
    {
        FilePath = file;
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            ForeignKeys = true,
            Pooling = false,
        }.ToString());
    }

    public static int SchemaVersion => Migrations.Length;

    public string FilePath { get; }
    public DatabaseOpenResult OpenResult { get; private set; }

    public static string BackupOf(string file) => file + ".bak";

    /// <summary>Files in which SQLite keeps recent changes next to the database.</summary>
    private static readonly string[] Companions = ["-wal", "-shm"];

    /// <summary>
    /// Opens or creates the database. A damaged, empty or missing file is replaced by the last backup, or by an
    /// empty database when there is no usable one. What was there before is kept under a new name.
    /// When the backup cannot be read or put in place, this throws and leaves database and backup as they were.
    /// </summary>
    public static Database Open(string file, AppLog? log = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        // Checked before SQLite opens the file, because SQLite would create it and delete a leftover -wal.
        var isEmpty = !File.Exists(file) || new FileInfo(file).Length == 0;
        if (isEmpty && (File.Exists(BackupOf(file)) || Companions.Any(c => File.Exists(file + c)))) return Recover(file, log);
        try
        {
            return OpenChecked(file, log);
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            return Recover(file, log);
        }
    }

    private static bool IsDamage(SqliteException e) => e.SqliteErrorCode is 11 /* CORRUPT */ or 26 /* NOTADB */;

    private static Database Recover(string file, AppLog? log)
    {
        var aside = $"{file}.damaged-{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}";
        var moves = new List<(string From, string To)>();
        foreach (var suffix in Companions.Prepend(""))
            if (File.Exists(file + suffix)) moves.Add((file + suffix, aside + suffix));

        var backup = BackupOf(file);
        var copy = file + ".restore";
        var result = DatabaseOpenResult.CreatedAfterDamage;
        try
        {
            if (File.Exists(backup))
            {
                // Reading and checking the backup comes first, before any file is renamed.
                File.Copy(backup, copy, overwrite: true);
                File.SetAttributes(copy, FileAttributes.Normal);
                if (IsUsable(copy))
                {
                    moves.Add((copy, file));
                    result = DatabaseOpenResult.RestoredFromBackup;
                }
                else
                {
                    moves.Add((backup, aside + "-bak")); // otherwise the new database would replace it one day
                }
            }
            MoveAll(moves, log);
        }
        finally
        {
            File.Delete(copy);
        }

        var db = OpenChecked(file, log);
        db.OpenResult = result;
        return db;
    }

    /// <summary>Renames all files or none.</summary>
    private static void MoveAll(List<(string From, string To)> moves, AppLog? log)
    {
        var done = 0;
        try
        {
            for (; done < moves.Count; done++) File.Move(moves[done].From, moves[done].To);
        }
        catch
        {
            try
            {
                while (--done >= 0) File.Move(moves[done].To, moves[done].From);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log?.Write("database-restore-undo-failed", error: e); // the next start finds the backup and tries again
            }
            throw;
        }
    }

    /// <summary>Whether a copy of the backup is an undamaged database with tables in it.</summary>
    private static bool IsUsable(string copy)
    {
        using var db = new Database(copy);
        try
        {
            db._connection.Open();
            if (db.Scalar<string>("PRAGMA quick_check(1)") != "ok") return false;
            var version = db.Scalar<long>("PRAGMA user_version");
            return version <= Migrations.Length ? version > 0 : throw new DatabaseTooNewException();
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            return false;
        }
    }

    private static Database OpenChecked(string file, AppLog? log)
    {
        var db = new Database(file);
        try
        {
            db._connection.Open();
            if (db.Scalar<string>("PRAGMA quick_check(1)") != "ok")
                throw new SqliteException("quick_check failed", 11);
            // A database without tables cannot be the one the backup was made from, and must not replace it.
            if (db.Scalar<long>("PRAGMA user_version") == 0 && File.Exists(BackupOf(file)))
                throw new SqliteException("empty database beside a backup", 11);
            db.Scalar<string>("PRAGMA journal_mode=WAL");
            db.Execute("PRAGMA synchronous=NORMAL");
            db.Migrate();
            db.BackUpDaily(log);
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private void Migrate()
    {
        var version = (int)Scalar<long>("PRAGMA user_version");
        if (version > Migrations.Length) throw new DatabaseTooNewException();
        if (version == Migrations.Length) return;
        if (version > 0) BackUp(); // a failure stops the start: no upgrade without a backup
        InTransaction(() =>
        {
            for (var v = version; v < Migrations.Length; v++) Execute(Migrations[v]);
            Execute($"PRAGMA user_version={Migrations.Length}");
        });
    }

    /// <summary>A failure is only logged: the database itself is fine, and the previous backup stays.</summary>
    private void BackUpDaily(AppLog? log)
    {
        try
        {
            var backup = new FileInfo(BackupOf(FilePath));
            if (!backup.Exists || DateTime.UtcNow - backup.LastWriteTimeUtc > TimeSpan.FromDays(1)) BackUp();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            log?.Write("daily-backup-failed", error: e);
        }
    }

    /// <summary>Replaces the single backup file with the current contents.</summary>
    public void BackUp()
    {
        lock (_gate)
        {
            var temp = BackupOf(FilePath) + ".tmp";
            File.Delete(temp);
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
            {
                target.Open();
                _connection.BackupDatabase(target);
            }
            File.Move(temp, BackupOf(FilePath), overwrite: true);
        }
    }

    public int Execute(string sql, params ReadOnlySpan<(string Name, object? Value)> args)
    {
        lock (_gate)
        {
            using var command = Command(sql, args);
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Runs an INSERT and returns the new row id.</summary>
    public long Insert(string sql, params ReadOnlySpan<(string Name, object? Value)> args)
    {
        lock (_gate)
        {
            using var command = Command(sql + " RETURNING id", args);
            return (long)command.ExecuteScalar()!;
        }
    }

    public T? Scalar<T>(string sql, params ReadOnlySpan<(string Name, object? Value)> args)
    {
        lock (_gate)
        {
            using var command = Command(sql, args);
            return command.ExecuteScalar() is T value ? value : default;
        }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params ReadOnlySpan<(string Name, object? Value)> args)
    {
        lock (_gate)
        {
            using var command = Command(sql, args);
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(map(reader));
            return rows;
        }
    }

    /// <summary>All or nothing. Nested calls join the outer transaction.</summary>
    public void InTransaction(Action work)
    {
        lock (_gate)
        {
            if (_transaction is not null)
            {
                work();
                return;
            }
            using var transaction = _connection.BeginTransaction();
            _transaction = transaction;
            try
            {
                work();
                transaction.Commit();
            }
            finally
            {
                _transaction = null;
            }
        }
    }

    private SqliteCommand Command(string sql, ReadOnlySpan<(string Name, object? Value)> args)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public string? GetSetting(string key) => Scalar<string>("SELECT value FROM settings WHERE key=$k", ("$k", key));

    public void SetSetting(string key, string value) =>
        Execute("INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            ("$k", key), ("$v", value));

    public void Dispose() => _connection.Dispose();
}
