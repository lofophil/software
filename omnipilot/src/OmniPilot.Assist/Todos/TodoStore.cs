using Microsoft.Data.Sqlite;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;

namespace OmniPilot.Assist.Todos;

/// <summary>Strong：交给后台的强模型。</summary>
public enum TodoBy { Me, Strong }
public enum TodoState { Open, Running, Done, Failed }

/// <summary>Due 是用户定的时间；Remind 是下一次提醒的时间，点“完成”后为空。Group 是整理时原来的那句话。</summary>
public sealed record Todo(string Text, DateTimeOffset? Due, TodoBy By)
{
    public long Id { get; init; }
    public string Group { get; init; } = "";
    public TodoState State { get; init; } = TodoState.Open;
    public DateTimeOffset? Remind { get; init; }
    public long TaskId { get; init; }
    /// <summary>核对日期后要告诉用户的话，只显示在草稿上，不保存。</summary>
    public string Hint { get; init; } = "";
}

/// <summary>任务清单。使用 Core 建好的 todos 表，另加提醒时间。</summary>
public sealed class TodoStore
{
    internal static readonly string[] Scripts =
    [
        """
        ALTER TABLE todos ADD COLUMN remind INTEGER;
        CREATE TABLE assist_solutions(id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, turns TEXT NOT NULL, updated INTEGER NOT NULL);
        """,
    ];

    private readonly IDatabase _db;
    public event Action? Changed;

    public TodoStore(IDatabase db)
    {
        _db = db;
        db.Ensure("assist", Scripts);
    }

    private static long? Ms(DateTimeOffset? t) => t?.ToUnixTimeMilliseconds();
    private static DateTimeOffset? At(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(i));

    private List<Todo> Query(string where, params (string, object?)[] args)
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT id,group_id,text,due,assignee,state,task_id,remind FROM todos " + where, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Todo>();
        while (r.Read())
            list.Add(new(r.GetString(2), At(r, 3), Enum.TryParse<TodoBy>(r.GetString(4), true, out var by) ? by : TodoBy.Me)
            {
                Id = r.GetInt64(0), Group = r.GetString(1), State = Enum.TryParse<TodoState>(r.GetString(5), true, out var s) ? s : TodoState.Open, TaskId = r.IsDBNull(6) ? 0 : r.GetInt64(6), Remind = At(r, 7),
            });
        return list;
    }

    /// <summary>没有完成的在前，有时间的按时间排。</summary>
    public IReadOnlyList<Todo> All => Query("ORDER BY state='Done', due IS NULL, due, id");
    public Todo? Get(long id) => Query("WHERE id=$i", ("$i", id)).FirstOrDefault();
    public IReadOnlyList<Todo> Reminders => Query("WHERE remind IS NOT NULL AND state<>'Done' ORDER BY remind");

    public Todo Add(Todo t)
    {
        long id;
        using (var c = _db.Open())
            id = c.Scalar("INSERT INTO todos(group_id,text,due,assignee,state,task_id,remind) VALUES($g,$x,$d,$a,$s,$t,$r) RETURNING id",
                ("$g", t.Group), ("$x", t.Text), ("$d", Ms(t.Due)), ("$a", t.By.ToString()), ("$s", t.State.ToString()), ("$t", t.TaskId > 0 ? t.TaskId : null), ("$r", Ms(t.Remind)));
        Changed?.Invoke();
        return t with { Id = id };
    }

    public void Update(Todo t)
    {
        using (var c = _db.Open())
            c.Exec("UPDATE todos SET text=$x,due=$d,assignee=$a,state=$s,task_id=$t,remind=$r WHERE id=$i",
                ("$x", t.Text), ("$d", Ms(t.Due)), ("$a", t.By.ToString()), ("$s", t.State.ToString()), ("$t", t.TaskId > 0 ? t.TaskId : null), ("$r", Ms(t.Remind)), ("$i", t.Id));
        Changed?.Invoke();
    }

    public void Delete(long id)
    {
        using (var c = _db.Open()) c.Exec("DELETE FROM todos WHERE id=$i", ("$i", id));
        Changed?.Invoke();
    }
}
