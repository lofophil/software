using OmniPilot.Core.Contracts;

namespace OmniPilot.Engine.Sources;

/// <summary>每 100 万 token 的美元价格。输入超过 LongAbove 时全部按 Long 计算。</summary>
public sealed record Price(double In, double Cached, double Out)
{
    /// <summary>写入缓存的价格；0 表示和 In 相同。</summary>
    public double Write { get; init; }
    public long LongAbove { get; init; }
    public Price? Long { get; init; }
    /// <summary>模型能不能看图片。</summary>
    public bool Vision { get; init; }

    private Price For(long input) => Long is not null && input > LongAbove ? Long : this;

    /// <summary>input 包含缓存命中和写入缓存的部分。</summary>
    public double Cost(long input, long cached, long written, long output)
    {
        var p = For(input);
        double w = p.Write > 0 ? p.Write : p.In;
        return (Math.Max(0, input - cached - written) * p.In + cached * p.Cached + written * w + output * p.Out) / 1e6;
    }

    /// <summary>最高费用：全部输入按最贵的输入价计算，输出用满。</summary>
    public double Worst(long input, long maxOutput)
    {
        var p = For(input);
        return (input * Math.Max(p.In, p.Write) + maxOutput * p.Out) / 1e6;
    }
}

public static class PriceTable
{
    /// <summary>价格核对日期（各家官方价格页）。千问按较贵的新加坡价，DeepSeek 按高峰价，只会多算。</summary>
    public const string Date = "2026-12-30";
    public const double SearchUsd = 0.01;

    private static readonly Dictionary<string, Price> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["openai/gpt-6-luna"] = new(0.10, 0.01, 0.50) { Write = 0.125, LongAbove = 272_000, Long = new(0.20, 0.02, 0.75) { Write = 0.25 }, Vision = true },
        ["openai/gpt-6-sol"] = new(2, 0.20, 10) { Write = 2.5, LongAbove = 272_000, Long = new(4, 0.40, 15) { Write = 5 }, Vision = true },
        ["openai/gpt-6.2-sol"] = new(2, 0.10, 10) { Write = 2.5, LongAbove = 272_000, Long = new(4, 0.20, 15) { Write = 5 }, Vision = true },
        ["openai/gpt-6-astra"] = new(10, 1, 50) { Write = 12.5, LongAbove = 272_000, Long = new(20, 2, 75) { Write = 25 }, Vision = true },
        ["claude/claude-haiku-5-5"] = new(0.10, 0.01, 0.50) { Write = 0.125, LongAbove = 100_000, Long = new(0.50, 0.05, 2.50) { Write = 0.625 }, Vision = true },
        ["claude/claude-sonnet-5-6"] = new(2, 0.10, 10) { Write = 2.5, Vision = true },
        ["claude/claude-opus-5-6"] = new(4, 0.20, 20) { Write = 5, Vision = true },
        ["claude/claude-fable-5-2"] = new(8, 0.20, 40) { Write = 10, Vision = true },
        ["qwen/qwen3.7-plus"] = new(0.4, 0.4, 1.6) { LongAbove = 256_000, Long = new(1.2, 1.2, 4.8), Vision = true },
        ["qwen/qwen4-max"] = new(1.5, 1.5, 4.5) { Vision = true },
        ["qwen/qwen3.8-max"] = new(2, 2, 6),
        ["qwen/qwen3.8-flash"] = new(0.15, 0.15, 0.47),
        ["deepseek/deepseek-flash"] = new(0.30, 0.006, 1.20) { Vision = true },
        ["deepseek/deepseek-v4-pro"] = new(1.32, 0.044, 3.96),
    };

    /// <summary>没有价格时返回 null，这个模型就不能调用。</summary>
    public static Price? Find(ISettings settings, string provider, string model)
    {
        var key = provider + "/" + model;
        var own = settings.Get(EngineKeys.Prices, new Dictionary<string, Price>());
        return own.GetValueOrDefault(key) is { In: >= 0, Out: > 0 } p ? p : Known.GetValueOrDefault(key);
    }

    public static IReadOnlyList<string> Models(string provider) => [.. Known.Keys.Where(k => k.StartsWith(provider + "/")).Select(k => k[(provider.Length + 1)..])];
}

/// <summary>Limit 为 0 表示不设上限。</summary>
public sealed record Spending(double Task, double Day, double Month, double TaskLimit, double DayLimit, double MonthLimit);

/// <summary>
/// API 费用上限。每次请求前按最高费用预留，超过任何一个上限就不发送；全部 API 合计，换一家不能绕过。
/// </summary>
public sealed class Budget(IHistory history, ISettings settings, TimeProvider time)
{
    private readonly object _lock = new();
    private readonly List<Reservation> _open = [];
    private readonly Dictionary<long, long> _with = [];

    /// <summary>正在进行的 API 语音对话；没有时为 0。</summary>
    public long Live { get => Volatile.Read(ref _live); set { Volatile.Write(ref _live, value); if (value > 0) Volatile.Write(ref _last, value); } }
    /// <summary>最近一次用 API 的任务或语音对话。</summary>
    public long Last => Volatile.Read(ref _last);
    private long _live, _last;

    /// <summary>在语音对话中提出的任务和这次对话一起算“本次”，也共用每次的上限。</summary>
    internal void Join(long task, long with) { lock (_lock) _with[task] = _with.GetValueOrDefault(with, with); }
    public bool Shares(long task) { lock (_lock) return _with.ContainsKey(task); }
    private List<long> Group(long task)
    {
        lock (_lock)
        {
            long root = _with.GetValueOrDefault(task, task);
            return [root, .. _with.Where(p => p.Value == root).Select(p => p.Key)];
        }
    }

    public Spending Read(long taskId)
    {
        var now = time.GetLocalNow();
        DateTimeOffset Local(DateTime d) => new(d, time.LocalTimeZone.GetUtcOffset(d));
        double Since(DateTimeOffset t) => SourceIds.Apis.Sum(s => history.UsdSince(t, s));
        double Limit(string key, double def) => Math.Max(0, settings.Get(key, def));
        return new(taskId > 0 ? Group(taskId).Sum(t => SourceIds.Apis.Sum(s => history.UsdForTask(t, s))) : 0,
            Since(Local(now.Date)), Since(Local(new DateTime(now.Year, now.Month, 1))),
            Limit(EngineKeys.LimitTask, 1), Limit(EngineKeys.LimitDay, 5), Limit(EngineKeys.LimitMonth, 0));
    }

    /// <summary>预留成功返回凭据，用完后必须 Commit 或 Dispose。超过上限时返回 null，over 为 task、day 或 month。</summary>
    public Reservation? TryReserve(long taskId, double usd, out string over)
    {
        // 负数会抵消别的预留，等于提高上限。NaN 和任何上限比较都不成立
        if (!(usd >= 0)) throw new ArgumentOutOfRangeException(nameof(usd), usd, "预留费用不能小于 0");
        lock (_lock)
        {
            var s = Read(taskId);
            var group = Group(taskId);
            Volatile.Write(ref _last, taskId);
            double all = _open.Sum(o => o.Usd), mine = _open.Where(o => group.Contains(o.Task)).Sum(o => o.Usd);
            bool Over(double used, double limit) => limit > 0 && used + usd > limit + 1e-9;
            over = Over(s.Task + mine, s.TaskLimit) ? "task" : Over(s.Day + all, s.DayLimit) ? "day" : Over(s.Month + all, s.MonthLimit) ? "month" : "";
            if (over.Length > 0) return null;
            var r = new Reservation(this, taskId, usd);
            _open.Add(r);
            return r;
        }
    }

    public sealed class Reservation : IDisposable
    {
        private readonly Budget _b;
        internal long Task { get; }
        internal double Usd { get; }
        internal Reservation(Budget b, long task, double usd) => (_b, Task, Usd) = (b, task, usd);

        /// <summary>记下实际费用并取消预留。</summary>
        public void Commit(string source, string model, long input, long cached, long output, double usd, long audio = 0)
        {
            lock (_b._lock)
            {
                if (!_b._open.Remove(this)) return;
                _b.Record(new(Task, source, model, input, cached, output, audio, usd, _b.Now));
            }
        }

        public void Dispose() { lock (_b._lock) _b._open.Remove(this); }
    }

    private DateTimeOffset Now => time.GetUtcNow();
    private void Record(UsageRecord u) => history.AddUsage(u);
}
