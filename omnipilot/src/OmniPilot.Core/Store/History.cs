using Microsoft.Data.Sqlite;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Core.Store;

public sealed class History : IHistory
{
    private readonly IDatabase _db;
    public event Action<long>? Changed;

    public History(IDatabase db)
    {
        _db = db;
        // 上次没有正常退出：运行中的任务改为“未完成”，已开始但没验证的步骤改为“不确定”
        using var c = db.Open();
        c.Exec("UPDATE steps SET state=$u WHERE state=$s", ("$u", (int)StepState.Uncertain), ("$s", (int)StepState.Started));
        c.Exec("UPDATE tasks SET status=$u, ended=$t WHERE status IN ($r,$w,$p)", ("$u", (int)TaskState.Unfinished), ("$t", Ms(DateTimeOffset.UtcNow)),
            ("$r", (int)TaskState.Running), ("$w", (int)TaskState.WaitingConfirm), ("$p", (int)TaskState.Paused));
    }

    private static long Ms(DateTimeOffset t) => t.ToUnixTimeMilliseconds();
    private static DateTimeOffset Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();

    public long BeginTask(string text, string origin, string source)
    {
        long id;
        using (var c = _db.Open())
            id = c.Scalar("INSERT INTO tasks(text,origin,status,source,started) VALUES($x,$o,$s,$c,$t) RETURNING id",
                ("$x", Redactor.Clean(text)), ("$o", origin), ("$s", (int)TaskState.Running), ("$c", source), ("$t", Ms(DateTimeOffset.UtcNow)));
        Changed?.Invoke(id);
        return id;
    }

    public void SetStatus(long taskId, TaskState state)
    {
        if (state is TaskState.Completed or TaskState.Unfinished or TaskState.Stopped)
            throw new ArgumentException("结束任务请用 EndTask", nameof(state));
        Update(taskId, "UPDATE tasks SET status=$v WHERE id=$i", (int)state);
    }

    public void SetSource(long taskId, string source) => Update(taskId, "UPDATE tasks SET source=$v WHERE id=$i", source);

    private void Update(long taskId, string sql, object v)
    {
        using (var c = _db.Open()) c.Exec(sql, ("$v", v), ("$i", taskId));
        Changed?.Invoke(taskId);
    }

    public long Step(StepRecord s)
    {
        long id;
        using (var c = _db.Open())
            id = c.Scalar("""
                INSERT INTO steps(task_id,seq,tool,target,args_redacted,risk,confirm,state,ms_decide,ms_act,ms_verify,note)
                VALUES($t,(SELECT coalesce(max(seq),0)+1 FROM steps WHERE task_id=$t),$tool,$target,$args,$risk,$confirm,$state,$d,$a,$v,$note) RETURNING id
                """, ("$t", s.TaskId), ("$tool", s.Tool), ("$target", Redactor.Clean(s.Target)), ("$args", Redactor.Clean(s.ArgsRedacted)),
                ("$risk", (int)s.Risk), ("$confirm", s.Confirm), ("$state", (int)s.State), ("$d", s.MsDecide), ("$a", s.MsAct), ("$v", s.MsVerify),
                ("$note", Redactor.Clean(s.Note)));
        Changed?.Invoke(s.TaskId);
        return id;
    }

    public void UpdateStep(long stepId, StepState state, string confirm, int msAct, int msVerify, string note)
    {
        long task;
        using (var c = _db.Open())
        {
            c.Exec("UPDATE steps SET state=$s,confirm=$c,ms_act=$a,ms_verify=$v,note=$n WHERE id=$i", ("$s", (int)state), ("$c", confirm),
                ("$a", msAct), ("$v", msVerify), ("$n", Redactor.Clean(note)), ("$i", stepId));
            task = c.Scalar("SELECT task_id FROM steps WHERE id=$i", ("$i", stepId));
        }
        Changed?.Invoke(task);
    }

    /// <summary>finish 的检查通过后由 Core 调用。之后又做了新操作时会被清除。</summary>
    internal void SetVerified(long taskId, bool verified) =>
        Update(taskId, "UPDATE tasks SET verified=$v WHERE id=$i", verified ? 1 : 0);

    public TaskState EndTask(long taskId, TaskState state, string resultMd)
    {
        if (state is not (TaskState.Completed or TaskState.Unfinished or TaskState.Stopped))
            throw new ArgumentException("不是结束状态", nameof(state));
        using (var c = _db.Open())
        {
            if (state == TaskState.Completed && !MayComplete(c, taskId)) state = TaskState.Unfinished;
            c.Exec("UPDATE tasks SET status=$s,result_md=$r,ended=$t WHERE id=$i", ("$s", (int)state), ("$r", Redactor.Clean(resultMd)),
                ("$t", Ms(DateTimeOffset.UtcNow)), ("$i", taskId));
        }
        Changed?.Invoke(taskId);
        return state;
    }

    private static bool MayComplete(SqliteConnection c, long taskId)
    {
        long actions = c.Scalar("SELECT count(*) FROM steps WHERE task_id=$i AND risk>0", ("$i", taskId));
        if (actions == 0 || c.Scalar("SELECT verified FROM tasks WHERE id=$i", ("$i", taskId)) == 1) return true;
        // 固定操作没有 finish 这一步，每个动作都验证过才算完成
        return c.Scalar("SELECT count(*) FROM tasks WHERE id=$i AND origin='direct'", ("$i", taskId)) == 1
            && c.Scalar("SELECT count(*) FROM steps WHERE task_id=$i AND risk>0 AND state<>$v", ("$i", taskId), ("$v", (int)StepState.Verified)) == 0;
    }

    private const string TaskColumns = "id,text,origin,status,source,result_md,started,ended,usd";

    private static TaskRecord ReadTask(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), (TaskState)r.GetInt32(3),
        r.GetString(4), r.GetString(5), Time(r.GetInt64(6)), r.IsDBNull(7) ? null : Time(r.GetInt64(7)), r.GetDouble(8));

    public TaskRecord? Get(long taskId)
    {
        using var c = _db.Open();
        using var cmd = c.Command($"SELECT {TaskColumns} FROM tasks WHERE id=$i", ("$i", taskId));
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadTask(r) : null;
    }

    public IReadOnlyList<StepRecord> Steps(long taskId)
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT id,seq,tool,target,args_redacted,risk,confirm,state,ms_decide,ms_act,ms_verify,note FROM steps WHERE task_id=$i ORDER BY seq", ("$i", taskId));
        using var r = cmd.ExecuteReader();
        var list = new List<StepRecord>();
        while (r.Read())
            list.Add(new(taskId, r.GetString(2), r.GetString(3), r.GetString(4), (Risk)r.GetInt32(5), r.GetString(6), (StepState)r.GetInt32(7),
                r.GetInt32(8), r.GetInt32(9), r.GetInt32(10), r.GetString(11)) { Id = r.GetInt64(0), Seq = r.GetInt32(1) });
        return list;
    }

    public IReadOnlyList<TaskRecord> Search(string query, int limit = 50, int offset = 0)
    {
        var like = "%" + query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        using var c = _db.Open();
        using var cmd = c.Command($"""
            SELECT {TaskColumns} FROM tasks t WHERE $q='%%' OR text LIKE $q ESCAPE '\' OR result_md LIKE $q ESCAPE '\'
              OR EXISTS(SELECT 1 FROM steps s WHERE s.task_id=t.id AND (s.target LIKE $q ESCAPE '\' OR s.note LIKE $q ESCAPE '\'))
            ORDER BY id DESC LIMIT $l OFFSET $o
            """, ("$q", like), ("$l", limit), ("$o", offset));
        using var r = cmd.ExecuteReader();
        var list = new List<TaskRecord>();
        while (r.Read()) list.Add(ReadTask(r));
        return list;
    }

    /// <summary>费用记录单独保留，否则删除历史后每天和每月上限会算错。</summary>
    public void Delete(long taskId)
    {
        using (var c = _db.Open()) c.Exec("DELETE FROM tasks WHERE id=$i", ("$i", taskId));
        Changed?.Invoke(taskId);
    }

    public void DeleteBefore(DateTimeOffset time)
    {
        using (var c = _db.Open()) c.Exec("DELETE FROM tasks WHERE started<$t AND ended IS NOT NULL", ("$t", Ms(time)));
        Changed?.Invoke(0);
    }

    public void AddUsage(UsageRecord u)
    {
        using (var c = _db.Open())
        {
            using var tx = c.BeginTransaction();
            c.Exec("INSERT INTO usage(task_id,source,model,in_tok,cached_tok,out_tok,audio_tok,usd,at) VALUES($t,$s,$m,$i,$c,$o,$a,$u,$at)",
                ("$t", u.TaskId), ("$s", u.Source), ("$m", u.Model), ("$i", u.InTok), ("$c", u.CachedTok), ("$o", u.OutTok), ("$a", u.AudioTok),
                ("$u", u.Usd), ("$at", Ms(u.At)));
            c.Exec("UPDATE tasks SET usd=usd+$u WHERE id=$t", ("$u", u.Usd), ("$t", u.TaskId));
            tx.Commit();
        }
        Changed?.Invoke(u.TaskId);
    }

    public double UsdForTask(long taskId, string source)
    {
        using var c = _db.Open();
        return c.Real("SELECT sum(usd) FROM usage WHERE task_id=$t AND source=$s", ("$t", taskId), ("$s", source));
    }

    public double UsdSince(DateTimeOffset time, string source)
    {
        using var c = _db.Open();
        return c.Real("SELECT sum(usd) FROM usage WHERE at>=$t AND source=$s", ("$t", Ms(time)), ("$s", source));
    }
}
