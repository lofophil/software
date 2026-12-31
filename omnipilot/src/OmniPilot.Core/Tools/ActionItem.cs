using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;

namespace OmniPilot.Core.Tools;

public enum ActionKind { Click, Double, Right, Drag, Scroll, Type, Keys, SetValue, Wait, Move }

/// <summary>act 的一个动作。Node 是观察中的控件编号；X、Y 是该次观察的截图坐标。</summary>
public sealed record ActionItem(ActionKind Kind)
{
    public int? Node { get; init; }
    public double? X { get; init; }
    public double? Y { get; init; }
    public int? ToNode { get; init; }
    public double? ToX { get; init; }
    public double? ToY { get; init; }
    public string? Text { get; init; }
    public KeyChord? Keys { get; init; }
    /// <summary>move 没有写目标时，移到这块屏幕的哪里，见 MoveTo。</summary>
    public string? To { get; init; }
    /// <summary>滚轮格数；move 中是 100% 缩放时的像素数。</summary>
    public int Dx { get; init; }
    public int Dy { get; init; }
    public int Ms { get; init; }
    /// <summary>模型标注的风险，只能提高最终级别。</summary>
    public Risk ModelRisk { get; init; } = Risk.ReadOnly;

    public bool HasPoint => X is not null && Y is not null;
    public bool HasTarget => Node is not null || HasPoint;
}

public sealed record ActRequest(long Observation, IReadOnlyList<ActionItem> Actions)
{
    public const int MaxActions = 8;
    private const int MaxText = 20000;
    /// <summary>move 可以移到的位置。</summary>
    public static readonly IReadOnlyList<string> Places = ["left", "right", "top", "bottom", "center", "top_left", "top_right", "bottom_left", "bottom_right"];

    /// <summary>全部动作都只是移动鼠标，也没有写控件或坐标：不用看屏幕就能做。</summary>
    public bool OnlyMoves => Actions.All(a => a.Kind == ActionKind.Move && !a.HasTarget);

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {"type":"object","additionalProperties":false,"required":["observation","actions"],"properties":{
          "observation":{"type":"integer","description":"最近一次 observe 或 act 返回的观察编号"},
          "actions":{"type":"array","minItems":1,"maxItems":8,"items":{"type":"object","additionalProperties":false,"required":["type"],"properties":{
            "type":{"type":"string","enum":["click","double","right","drag","scroll","type","keys","set_value","wait","move"],"description":"move：只移动鼠标不点击，用来悬停"},
            "node":{"type":"integer","description":"控件编号，优先使用"},
            "x":{"type":"number","description":"截图坐标，没有合适的控件时使用"},"y":{"type":"number"},
            "to_node":{"type":"integer"},"to_x":{"type":"number"},"to_y":{"type":"number"},
            "text":{"type":"string","description":"type：在光标处输入；set_value：替换全部内容。写目标时只能是文字框"},
            "keys":{"type":"string","description":"例如 ctrl+s、enter、alt+tab"},
            "to":{"type":"string","enum":["left","right","top","bottom","center","top_left","top_right","bottom_left","bottom_right"],"description":"move：移到屏幕的这个位置"},
            "dx":{"type":"integer","description":"滚轮格数，正数向右；move 时是像素"},"dy":{"type":"integer","description":"滚轮格数，正数向下；move 时是像素"},
            "ms":{"type":"integer","description":"wait 的毫秒数，最多 5000"},
            "risk":{"type":"string","enum":["normal","confirm","user_only"],"description":"发送、发布、提交、删除、安装、改设置、填个人信息用 confirm；付款、交易、密码、验证码用 user_only"}}}}}}
        """).RootElement;

    /// <summary>解析失败时抛出 ArgumentException，说明哪里不对。</summary>
    public static ActRequest Parse(JsonElement e, long defaultObservation)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("actions", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("缺少 actions");
        int n = arr.GetArrayLength();
        if (n is 0 or > MaxActions) throw new ArgumentException($"actions 要有 1 到 {MaxActions} 个动作");
        long obs = e.TryGetProperty("observation", out var o) && o.TryGetInt64(out var id) ? id : defaultObservation;
        return new(obs, arr.EnumerateArray().Select(One).ToList());
    }

    private static ActionItem One(JsonElement e, int index)
    {
        ArgumentException Bad(string s) => new($"第 {index + 1} 个动作：{s}");
        if (e.ValueKind != JsonValueKind.Object) throw Bad("不是对象");
        string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        double? D(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
        int? N(string k) => D(k) is { } d ? (int)Math.Clamp(d, int.MinValue, int.MaxValue) : null;

        ActionKind kind = S("type") switch
        {
            "click" => ActionKind.Click, "double" => ActionKind.Double, "right" => ActionKind.Right, "drag" => ActionKind.Drag,
            "scroll" => ActionKind.Scroll, "type" => ActionKind.Type, "keys" => ActionKind.Keys, "set_value" => ActionKind.SetValue,
            "wait" => ActionKind.Wait, "move" => ActionKind.Move, var t => throw Bad($"不认识的类型 {t}"),
        };
        KeyChord? keys = null;
        if (kind == ActionKind.Keys && !KeyChord.TryParse(S("keys"), out keys!)) throw Bad("keys 无法识别");
        int most = kind == ActionKind.Move ? 10000 : 50;
        var a = new ActionItem(kind)
        {
            Node = N("node"), X = D("x"), Y = D("y"), ToNode = N("to_node"), ToX = D("to_x"), ToY = D("to_y"), Text = S("text"), Keys = keys,
            To = S("to"), Dx = Math.Clamp(N("dx") ?? 0, -most, most), Dy = Math.Clamp(N("dy") ?? 0, -most, most), Ms = Math.Clamp(N("ms") ?? 500, 0, 5000),
            ModelRisk = S("risk") switch { "confirm" => Risk.MustConfirm, "user_only" => Risk.UserOnly, null or "normal" => Risk.ReadOnly, _ => throw Bad("risk 无法识别") },
        };
        if (a.X is null != a.Y is null) throw Bad("x 和 y 要同时填写");
        switch (kind)
        {
            case ActionKind.Click or ActionKind.Double or ActionKind.Right when !a.HasTarget: throw Bad("缺少 node 或 x、y");
            case ActionKind.Drag when !a.HasTarget || a.ToNode is null && (a.ToX is null || a.ToY is null): throw Bad("拖动要有起点和终点");
            case ActionKind.Scroll when a.Dx == 0 && a.Dy == 0: throw Bad("缺少 dx 或 dy");
            case ActionKind.Move when a.To is not null && !Places.Contains(a.To): throw Bad("to 无法识别");
            case ActionKind.Move when !a.HasTarget && a.To is null && a.Dx == 0 && a.Dy == 0: throw Bad("缺少 node、x 和 y、to，或 dx、dy");
            case ActionKind.Type when string.IsNullOrEmpty(a.Text): throw Bad("缺少 text");
            case ActionKind.SetValue when a.Text is null || a.Node is null: throw Bad("set_value 需要 node 和 text");
        }
        if (a.Text?.Length > MaxText) throw Bad($"文字超过 {MaxText} 字，请分次输入");
        return a;
    }
}
