using System.Text.Json;
using Microsoft.Data.Sqlite;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Core.Store;

/// <summary>数据位置：exe 旁有 portable.flag 时用 Data 文件夹，否则用 %LOCALAPPDATA%\OmniPilot。</summary>
public static class DataLocation
{
    public static string Resolve(string? exeDir = null)
    {
        exeDir ??= AppContext.BaseDirectory;
        return File.Exists(Path.Combine(exeDir, "portable.flag"))
            ? Path.Combine(exeDir, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniPilot");
    }
}

public sealed class Database : IDatabase
{
    private const string FileName = "omnipilot.db";

    // 只能在末尾追加，不能修改已发布的脚本
    private static readonly string[] CoreScripts =
    [
        """
        CREATE TABLE tasks(id INTEGER PRIMARY KEY AUTOINCREMENT, text TEXT NOT NULL, origin TEXT NOT NULL, status INTEGER NOT NULL,
          source TEXT NOT NULL, result_md TEXT NOT NULL DEFAULT '', started INTEGER NOT NULL, ended INTEGER, usd REAL NOT NULL DEFAULT 0,
          verified INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE steps(id INTEGER PRIMARY KEY AUTOINCREMENT, task_id INTEGER NOT NULL REFERENCES tasks(id) ON DELETE CASCADE,
          seq INTEGER NOT NULL, tool TEXT NOT NULL, target TEXT NOT NULL, args_redacted TEXT NOT NULL, risk INTEGER NOT NULL,
          confirm TEXT NOT NULL, state INTEGER NOT NULL, ms_decide INTEGER NOT NULL, ms_act INTEGER NOT NULL, ms_verify INTEGER NOT NULL, note TEXT NOT NULL);
        CREATE INDEX ix_steps_task ON steps(task_id, seq);
        CREATE TABLE usage(id INTEGER PRIMARY KEY AUTOINCREMENT, task_id INTEGER NOT NULL, source TEXT NOT NULL, model TEXT NOT NULL,
          in_tok INTEGER NOT NULL, cached_tok INTEGER NOT NULL, out_tok INTEGER NOT NULL, audio_tok INTEGER NOT NULL, usd REAL NOT NULL, at INTEGER NOT NULL);
        CREATE INDEX ix_usage_at ON usage(at);
        CREATE TABLE todos(id INTEGER PRIMARY KEY AUTOINCREMENT, group_id TEXT NOT NULL, text TEXT NOT NULL, due INTEGER,
          assignee TEXT NOT NULL, state TEXT NOT NULL, task_id INTEGER);
        CREATE TABLE app_rules(id INTEGER PRIMARY KEY AUTOINCREMENT, kind INTEGER NOT NULL, pattern TEXT NOT NULL, allow INTEGER NOT NULL, grp TEXT NOT NULL);
        CREATE TABLE plugins(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE, transport TEXT NOT NULL, command_or_url TEXT NOT NULL,
          version TEXT NOT NULL, license TEXT NOT NULL, tools_json TEXT NOT NULL, tools_hash TEXT NOT NULL, enabled INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE module_versions(module TEXT PRIMARY KEY, version INTEGER NOT NULL);
        """,
    ];

    private readonly string _cs;
    public string DataDir { get; }

    /// <summary>数据库损坏时，坏文件的新名称；界面据此提示用户。正常时为 null。</summary>
    public string? CorruptBackup { get; private set; }

    public Database(string dataDir)
    {
        DataDir = dataDir;
        Directory.CreateDirectory(dataDir);
        var path = Path.Combine(dataDir, FileName);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, DefaultTimeout = 5 }.ToString();
        try { Upgrade(); }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26)
        {
            // 只有确认文件损坏才改名；被占用、磁盘已满等情况照常报错，不动数据
            SqliteConnection.ClearAllPools();
            CorruptBackup = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            foreach (var ext in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + ext)) File.Move(path + ext, CorruptBackup + ext);
            CoreLog.Error("数据库损坏，已改名并新建", e);
            Upgrade();
        }
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private void Upgrade()
    {
        using var c = Open();
        c.Exec("PRAGMA journal_mode=WAL");
        long v = c.Scalar("PRAGMA user_version");
        if (v > CoreScripts.Length) throw new InvalidOperationException("数据来自更新的版本，请使用新版 OmniPilot");
        for (; v < CoreScripts.Length; v++)
        {
            using var tx = c.BeginTransaction();
            c.Exec(CoreScripts[v]);
            c.Exec($"PRAGMA user_version={v + 1}");
            tx.Commit();
        }
        if (c.Scalar("SELECT count(*) FROM pragma_quick_check WHERE quick_check<>'ok'") > 0)
            throw new SqliteException("数据库检查没有通过", 11);
    }

    public void Ensure(string module, IReadOnlyList<string> scripts)
    {
        using var c = Open();
        long v = c.Scalar("SELECT coalesce((SELECT version FROM module_versions WHERE module=$m),0)", ("$m", module));
        for (; v < scripts.Count; v++)
        {
            using var tx = c.BeginTransaction();
            c.Exec(scripts[(int)v]);
            c.Exec("INSERT INTO module_versions VALUES($m,$v) ON CONFLICT(module) DO UPDATE SET version=$v", ("$m", module), ("$v", v + 1));
            tx.Commit();
        }
    }
}

public static class SqliteExtensions
{
    public static SqliteCommand Command(this SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static int Exec(this SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.Command(sql, args);
        return cmd.ExecuteNonQuery();
    }

    public static long Scalar(this SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.Command(sql, args);
        return cmd.ExecuteScalar() is { } v and not DBNull ? Convert.ToInt64(v) : 0;
    }

    public static double Real(this SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.Command(sql, args);
        return cmd.ExecuteScalar() is { } v and not DBNull ? Convert.ToDouble(v) : 0;
    }
}

public sealed class Settings(IDatabase db) : ISettings
{
    private readonly object _lock = new();
    private Dictionary<string, string>? _cache;
    public event Action<string>? Changed;

    private Dictionary<string, string> Load()
    {
        if (_cache is not null) return _cache;
        var d = new Dictionary<string, string>();
        using var c = db.Open();
        using var cmd = c.Command("SELECT key,value FROM settings");
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return _cache = d;
    }

    /// <summary>没有设置过或内容无法识别时返回默认值。</summary>
    public T Get<T>(string key, T def)
    {
        string? raw;
        lock (_lock) if (!Load().TryGetValue(key, out raw)) return def;
        try { return JsonSerializer.Deserialize<T>(raw, CoreJson.Options) ?? def; }
        catch (JsonException e)
        {
            CoreLog.Error($"设置 {key} 无法识别，使用默认值", e);
            return def;
        }
    }

    public void Set<T>(string key, T v)
    {
        var raw = JsonSerializer.Serialize(v, CoreJson.Options);
        lock (_lock)
        {
            using var c = db.Open();
            c.Exec("INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", raw));
            Load()[key] = raw;
        }
        Changed?.Invoke(key);
    }
}
