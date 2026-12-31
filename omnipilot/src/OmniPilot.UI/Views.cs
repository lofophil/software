using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Shapes;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine;
using OmniPilot.Engine.Quota;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.UI;

/// <summary>把数据变成界面文字，主界面、历史和输入条共用。</summary>
internal static class Say
{
    private static Texts T => Texts.Current;

    public static string Duration(TimeSpan t) => t.TotalSeconds < 60
        ? T.Format("ui.time.seconds", t.TotalSeconds.ToString(t.TotalSeconds < 10 ? "0.0" : "0", CultureInfo.InvariantCulture))
        : T.Format("ui.time.minutes", (int)t.TotalMinutes, t.Seconds);

    public static string Ms(int ms) => ms <= 0 ? "-" : Duration(TimeSpan.FromMilliseconds(Math.Max(100, ms)));
    public static string Money(double usd) => "$" + usd.ToString("0.00", CultureInfo.InvariantCulture);
    /// <summary>少于 1 分钱的费用也要看得出来。</summary>
    public static string Cost(double usd) => usd is > 0 and < 0.01 ? "<$0.01" : Money(usd);

    public static string Reset(DateTimeOffset at)
    {
        var l = at.ToLocalTime();
        if (l.Date == DateTime.Today) return T.Format("ui.time.today", l.ToString("HH:mm"));
        return T.English ? l.ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("en-AU")) : l.ToString("M 月 d 日 HH:mm");
    }

    public static string State(TaskState s) => T["ui.state." + s switch
    { TaskState.Running => "running", TaskState.WaitingConfirm => "waiting_confirm", TaskState.Paused => "paused", TaskState.Completed => "completed", TaskState.Unfinished => "unfinished", _ => "stopped" }];

    public static string StateColor(TaskState s) => s switch
    { TaskState.Completed => ThemeKeys.Success, TaskState.Unfinished => ThemeKeys.Danger, TaskState.Running => ThemeKeys.Active, _ => ThemeKeys.Warning };

    public static string Step(StepRecord s)
    {
        if (s.Tool == TaskCenter.SourceStep) return T.Format("ui.step.source", SourceRouter.NameOf(s.ArgsRedacted, k => T[k]), SourceRouter.NameOf(s.Target, k => T[k]));
        string what;
        if (s.Tool.StartsWith("act.", StringComparison.Ordinal)) what = T["core.action." + s.Tool[4..]];
        else { var key = "ui.tool." + s.Tool; what = T[key]; if (what == key) what = s.Tool; }
        return s.Target.TrimEnd('：') is { Length: > 0 } target ? $"{what}  {target}" : what;
    }

    public static string Confirm(string c) => T["ui.confirm." + (c.ToLowerInvariant() switch
    { "user" => "user", "direct" => "direct", "auto" => "auto", "denied" or "stoptask" => "denied", "timedout" => "timedout", "refused" => "refused", _ => "none" })];

    /// <summary>底部一行：Codex 订阅：5 小时剩 62%，每周剩 81%。</summary>
    public static string Quota(EngineServices e)
    {
        var s = e.Router.State;
        if (s.Active.Length == 0) return T["ui.quota.waiting"];
        if (!e.Router.Usable) return T.Format("ui.quota.unusable", e.Router.Name(s.Active));
        if (SourceIds.IsApi(s.Active)) return $"{e.Router.Name(s.Active)}：{T["ui.cost.day"]} {Cost(e.Budget.Read(0).Day)}";
        var parts = e.Router.Limits(s.Active).Where(l => l.Kind is "5h" or "week").OrderBy(l => l.Kind).Select(l => T.Format("ui.quota.bar" + l.Kind, Math.Floor(l.RemainingPercent))).ToList();
        return parts.Count == 0 ? T.Format("ui.quota.subscription", e.Router.Name(s.Active)) : T.Format("ui.quota.bar", e.Router.Name(s.Active), string.Join(T.English ? ", " : "，", parts));
    }
}

/// <summary>
/// 颜色由数据决定时使用：ui:Ink.Foreground="{Binding Color}"，值是 ThemeKeys 的键名。
/// 设置的是资源引用，和 DynamicResource 一样，切换主题后自动更新，不用刷新绑定。
/// </summary>
public static class Ink
{
    /// <summary>文字颜色，下级控件会继承。</summary>
    public static readonly DependencyProperty ForegroundProperty = Make("Foreground", TextElement.ForegroundProperty);
    public static readonly DependencyProperty BackgroundProperty = Make("Background", Border.BackgroundProperty);
    public static readonly DependencyProperty StrokeProperty = Make("Stroke", Shape.StrokeProperty);

    private static DependencyProperty Make(string name, DependencyProperty target) => DependencyProperty.RegisterAttached(name, typeof(string), typeof(Ink), new PropertyMetadata("", (d, e) =>
    {
        if (e.NewValue is string { Length: > 0 } key) ((FrameworkElement)d).SetResourceReference(target, key);
        else d.ClearValue(target);
    }));

    public static string GetForeground(DependencyObject d) => (string)d.GetValue(ForegroundProperty);
    public static void SetForeground(DependencyObject d, string key) => d.SetValue(ForegroundProperty, key);
    public static string GetBackground(DependencyObject d) => (string)d.GetValue(BackgroundProperty);
    public static void SetBackground(DependencyObject d, string key) => d.SetValue(BackgroundProperty, key);
    public static string GetStroke(DependencyObject d) => (string)d.GetValue(StrokeProperty);
    public static void SetStroke(DependencyObject d, string key) => d.SetValue(StrokeProperty, key);
}

public abstract class ViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>更新全部属性。</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
}

public sealed record StepView(string Icon, string Color, string Text, string Side, string Time, bool Active)
{
    public override string ToString() => Texts.Current.Join(Text, Side, Time);
}

/// <summary>对话中的一个任务。</summary>
public sealed class TaskView(EngineTask task, EngineServices engine) : ViewModel
{
    private static Texts T => Texts.Current;
    public EngineTask Task => task;
    public string Title => task.Text;
    public override string ToString() => T.Join(Title, Say.State(task.Status));
    public string Time => task.Started.ToLocalTime().ToString("HH:mm");
    public ObservableCollection<StepView> Steps { get; } = [];
    public string Answer => task.Direct ? "" : task.Answer;
    public string More => task.More.Count == 0 ? "" : T.Format("ui.main.more", string.Join(T.English ? "; " : "；", task.More));
    public string Question => task.Question;
    public IReadOnlyList<TaskOption> Options => task.Options;
    public IReadOnlyList<Citation> Citations => task.Citations;
    public bool Running => !task.Ended && !task.Background;
    public bool Background => !task.Ended && task.Background;
    public bool CanContinue => task.Status == TaskState.Paused && !task.WaitingForSource && task.Question.Length == 0 || task.Status is TaskState.Stopped or TaskState.Unfinished && !task.Direct;
    public string BackgroundText => task.Status == TaskState.Paused ? T.Again(task.Note) : T.Format("ui.main.background", Say.Duration(DateTimeOffset.Now - task.Started));

    public string StatusIcon => task.Status switch { TaskState.Completed => Icons.Check, TaskState.Running => Icons.Running, TaskState.Unfinished => Icons.Cross, _ => Icons.Circle };
    public string StatusColor => Say.StateColor(task.Status);
    public string StatusText
    {
        get
        {
            if (task.Direct && task.Status == TaskState.Completed) return T["ui.state.direct"];
            if (task.Status == TaskState.Running && task.Note.Length == 0 && Steps.Count == 0 && Answer.Length == 0) return T["ui.state.thinking"];
            var s = Say.State(task.Status);
            return task.Note.Length > 0 && task.Note != task.Answer ? $"{s}{(T.English ? ": " : "：")}{T.Again(task.Note)}" : s;
        }
    }

    public void Update()
    {
        // 只读的查看步骤很多，对话中只显示有结果的操作
        var steps = engine.Core.History.Steps(task.Id).Where(s => s.Risk > Risk.ReadOnly || s.Tool is not ("observe" or "find_file")).ToList();
        for (int i = 0; i < steps.Count; i++)
        {
            var v = View(steps[i]);
            if (i >= Steps.Count) Steps.Add(v); else if (Steps[i] != v) Steps[i] = v;
        }
        while (Steps.Count > steps.Count) Steps.RemoveAt(Steps.Count - 1);
        Refresh();
    }

    private static StepView View(StepRecord s) => new(
        s.State switch { StepState.Verified => Icons.Check, StepState.Failed => Icons.Cross, StepState.Started => Icons.Running, _ => Icons.Circle },
        s.State switch { StepState.Verified => ThemeKeys.Success, StepState.Failed => ThemeKeys.Danger, StepState.Started => ThemeKeys.Active, StepState.Uncertain => ThemeKeys.Warning, _ => ThemeKeys.TextMuted },
        Say.Step(s), s.State switch { StepState.Failed => T["ui.step.failed"], StepState.Uncertain => T["ui.step.uncertain"], StepState.Planned => T["ui.step.planned"], _ => "" },
        s.State == StepState.Started ? T["ui.state.running"] : Say.Ms(s.MsAct + s.MsVerify), s.State == StepState.Started);
}

public sealed record LimitView(string Name, string Left, double Percent, string Reset)
{
    public override string ToString() => Texts.Current.Join(Name, Left, Reset);
}

/// <summary>右侧的权限、来源、额度、费用和“现在”。</summary>
public sealed class StatusView(EngineServices engine) : ViewModel
{
    private static Texts T => Texts.Current;
    private Spending _spent = new(0, 0, 0, 1, 5, 0);
    private RouteState _route = engine.Router.State;

    public void Update()
    {
        _route = engine.Router.State;
        // 语音对话的费用也算“本次”。没有正在用 API 的任务时，显示正在进行或最近一次用 API 的
        var (b, now) = (engine.Budget, engine.Tasks.Foreground);
        _spent = b.Read(now is not null && (SourceIds.IsApi(now.Source) || b.Shares(now.Id)) ? now.Id : b.Live > 0 ? b.Live : now?.Id ?? b.Last);
        Refresh();
    }

    public bool ViewOnly { get => Is(PermissionMode.ViewOnly); set => Choose(value, PermissionMode.ViewOnly); }
    public bool AskEach { get => Is(PermissionMode.AskEach); set => Choose(value, PermissionMode.AskEach); }
    public bool Auto { get => Is(PermissionMode.Auto); set => Choose(value, PermissionMode.Auto); }
    private bool Is(PermissionMode m) => engine.Core.Permission == m;
    private void Choose(bool on, PermissionMode m) { if (on && !Is(m)) engine.Core.Permission = m; }

    /// <summary>两个订阅可以手动选择。</summary>
    public bool Codex { get => _route.Selected == SourceIds.Codex; set => Choose(value, SourceIds.Codex); }
    public bool ClaudeCode { get => _route.Selected == SourceIds.ClaudeCode; set => Choose(value, SourceIds.ClaudeCode); }
    public bool ApiOnly { get => _route.Selected == "api"; set => Choose(value, "api"); }
    private void Choose(bool on, string source) { if (on && _route.Selected != source) engine.Core.Settings.Set(EngineKeys.Source, source); }

    private string Label(string id) => SourceIds.IsApi(id) ? engine.Router.Name(id) : T.Format("ui.quota.subscription", engine.Router.Name(id));
    private bool Unusable => _route.Active.Length > 0 && !engine.Router.Usable;
    public string Using => _route.Active.Length == 0 ? T["ui.quota.waiting"] : Unusable ? T.Format("ui.quota.unusable", engine.Router.Name(_route.Active)) : T.Format("ui.quota.now", Label(_route.Active));
    /// <summary>登录的是哪个账号，换了账号时能看出来。邮箱只显示一部分。</summary>
    public string Account
    {
        get
        {
            if (Health is not { Ready: true } h) return "";
            var plan = h.Plan.Length > 0 && h.Plan != "unknown" ? T.Format("ui.quota.plan", char.ToUpperInvariant(h.Plan[0]) + h.Plan[1..]) : "";
            return string.Join(T.English ? ", " : "，", new[] { h.Account.Length > 0 ? T.Format("ui.quota.account", h.Account) : "", plan }.Where(x => x.Length > 0));
        }
    }
    public bool HasAccount => Account.Length > 0;
    public string Basics => Unusable ? T["ui.quota.basics"] : "";
    public bool HasBasics => Unusable;
    public bool HasSubscription => _route.Selected != "api";
    private SourceHealth? Health => HasSubscription ? engine.Router.Health(_route.Selected) : null;
    public string Problem => _route.Waiting switch
    {
        WaitReason.NoKey => _route.Selected == "api" ? T["engine.api.no_key"] : T.Format(_route.TextKey("no_key"), engine.Router.Name(_route.Selected), ""),
        WaitReason.ApiOff => T.Format(_route.TextKey("api_off"), engine.Router.Name(_route.Selected), ""),
        _ => (Health ?? (Unusable ? engine.Router.Health(_route.Active) : null)) is { Ready: false } h ? T.Again(h.Message) : "",
    };
    public bool CanRecheck => Health is { Ready: false };
    public IReadOnlyList<LimitView> Limits => !HasSubscription ? [] : [.. engine.Router.Limits(_route.Selected).OrderBy(l => l.Kind == "5h" ? 0 : l.Kind == "week" ? 1 : 2)
        .Select(l => new LimitView(T["ui.quota." + l.Kind], T.Format("ui.quota.left", Math.Floor(l.RemainingPercent)), l.RemainingPercent, l.ResetsAt is { } r ? T.Format("ui.quota.reset", Say.Reset(r)) : ""))];
    public bool NoLimits => HasSubscription && Limits.Count == 0 && Problem.Length == 0;

    public string CostTitle => T.Format(_route.Selected == "api" ? "ui.cost.main" : "ui.cost.backup", engine.Router.Name("api:" + engine.Core.Settings.Get(EngineKeys.ApiProvider, "openai")));
    private static string Spent(double used, double limit) => limit > 0 ? T.Format("ui.cost.limit", Say.Cost(used), Say.Money(limit)) : T.Format("ui.cost.none", Say.Cost(used));
    public string CostTask => Spent(_spent.Task, _spent.TaskLimit);
    public string CostDay => Spent(_spent.Day, _spent.DayLimit);
    public string CostMonth => Spent(_spent.Month, _spent.MonthLimit);

    private SensingState Now => engine.Core.Sensing.State;
    public string Seeing => Now.Seeing ? T.Format("ui.now.seeing", Now.Window is { Length: > 24 } w ? w[..24] + "…" : Now.Window) : T["ui.now.not_seeing"];
    public string SeeingColor => Now.Seeing ? ThemeKeys.Active : ThemeKeys.TextMuted;
    public string Hearing => T[Now.Hearing ? Now.Uploading ? "core.status.mic_upload" : "core.status.mic_local" : "core.status.mic_off"];
    public string HearingColor => Now.Hearing ? ThemeKeys.Active : ThemeKeys.TextMuted;
}
