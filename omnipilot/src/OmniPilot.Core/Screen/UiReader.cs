using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using FlaUI.UIA3;

namespace OmniPilot.Core.Screen;

/// <summary>一个控件。Value 不含密码；State 是勾选、展开、选中等状态。</summary>
public sealed record UiNode(int Id, string Type, string Name, string? Value, PixelRect Bounds, bool Enabled,
    bool Focused, bool IsPassword, string AutomationId, string ClassName, string State, string AccessKey, string Key)
{
    internal AutomationElement? Element { get; init; }

    public bool IsTextInput => Type is "Edit" or "Document" || (Type == "ComboBox" && Value is not null);
    public bool IsButtonLike => Type is "Button" or "SplitButton" or "MenuItem" or "Hyperlink" or "CheckBox"
        or "RadioButton" or "TabItem";
    /// <summary>没有名称的容器说明不了点的是什么，按“查不到控件”处理。</summary>
    public bool IsOpaque => Name.Length == 0 && Type is "Window" or "Pane" or "Custom" or "Group" or "Image" or "Unknown"
        || Type is "Window" or "Pane";
}

/// <summary>读取控件。所有方法都要在 UiaWorker 的线程中调用。</summary>
internal static class UiReader
{
    public const int MaxNodes = 300;
    private const int MaxValue = 4000;

    private static readonly HashSet<ControlType> Containers =
        [ControlType.Pane, ControlType.Group, ControlType.Custom, ControlType.Window, ControlType.ScrollBar,
         ControlType.Thumb, ControlType.TitleBar, ControlType.Separator, ControlType.Unknown];

    /// <summary>会滚动的控件。滚出去的子控件仍可能报告“可见”，要按这些控件的范围裁剪。</summary>
    private static readonly HashSet<ControlType> Scrollers =
        [ControlType.List, ControlType.Tree, ControlType.DataGrid, ControlType.Table, ControlType.Document];

    /// <summary>一次取回整棵控件树，保留上下级关系。</summary>
    private static CacheRequest Cache(UIA3Automation a)
    {
        var c = new CacheRequest
        {
            AutomationElementMode = AutomationElementMode.Full, TreeScope = TreeScope.Subtree,
            TreeFilter = new AndCondition(
                new PropertyCondition(a.PropertyLibrary.Element.IsControlElement, true),
                new PropertyCondition(a.PropertyLibrary.Element.IsOffscreen, false)),
        };
        foreach (var p in Props(a)) c.Add(p);
        return c;
    }

    private static IEnumerable<PropertyId> Props(UIA3Automation a)
    {
        var e = a.PropertyLibrary.Element;
        return [e.Name, e.ControlType, e.BoundingRectangle, e.IsEnabled, e.HasKeyboardFocus, e.IsPassword, e.AutomationId,
            e.ClassName, e.AccessKey, e.RuntimeId, e.IsOffscreen, a.PropertyLibrary.Value.Value, a.PropertyLibrary.Toggle.ToggleState,
            a.PropertyLibrary.SelectionItem.IsSelected, a.PropertyLibrary.ExpandCollapse.ExpandCollapseState,
            a.PropertyLibrary.RangeValue.Value];
    }

    public static List<UiNode> ReadWindow(UIA3Automation a, IEnumerable<nint> roots, PixelRect clip, out bool truncated)
    {
        var nodes = new List<UiNode>();
        bool cut = false;
        void Walk(AutomationElement parent, PixelRect area, int depth)
        {
            foreach (var el in parent.CachedChildren)
            {
                if (cut || depth > 60) return;
                var n = Read(a, el, nodes.Count + 1);
                if (n is null) continue;
                // 自身没有大小的容器，子控件仍可能看得见
                if (!n.Bounds.IsEmpty && n.Bounds.Intersect(area).IsEmpty) continue;
                var type = el.Properties.ControlType.ValueOrDefault;
                if (!n.Bounds.IsEmpty && !(Containers.Contains(type) && n.Name.Length == 0 && n.Value is null))
                {
                    if (nodes.Count >= MaxNodes) { cut = true; return; }
                    nodes.Add(n);
                }
                Walk(el, Scrollers.Contains(type) ? area.Intersect(n.Bounds) : area, depth + 1);
            }
        }
        using (Cache(a).Activate())
            foreach (var h in roots) Walk(a.FromHandle(h), clip, 0);
        truncated = cut;
        FillDocumentText(nodes);
        return nodes;
    }

    /// <summary>这一点上看到的控件是不是 n 本身、它的一部分，或包含它的容器。</summary>
    public static bool IsHitAt(UIA3Automation a, UiNode n, PixelPoint p)
    {
        static string Key(AutomationElement e) => e.Properties.RuntimeId.ValueOrDefault is { } r ? string.Join(".", r) : "";
        static bool Above(AutomationElement? from, string key)
        {
            for (int i = 0; from is not null && i < 12; i++, from = from.Parent) if (Key(from) == key) return true;
            return false;
        }
        try
        {
            var hit = a.FromPoint(new System.Drawing.Point(p.X, p.Y));
            return hit is not null && (Above(hit, n.Key) || Above(n.Element, Key(hit)));
        }
        catch (Exception ex) when (IsGone(ex)) { return false; }
    }

    /// <summary>有些文档控件没有 Value，只能用 TextPattern 读正文。最多读 3 个，避免变慢。</summary>
    private static void FillDocumentText(List<UiNode> nodes)
    {
        int left = 3;
        for (int i = 0; i < nodes.Count && left > 0; i++)
        {
            var n = nodes[i];
            if (n.Value is not null || n.IsPassword || n.Type is not ("Document" or "Edit") || n.Element is null) continue;
            left--;
            if (ReadText(n.Element) is { } t) nodes[i] = n with { Value = t };
        }
    }

    private static string? ReadText(AutomationElement e)
    {
        try { return e.Patterns.Text.PatternOrDefault?.DocumentRange.GetText(MaxValue); }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    private static UiNode? Read(UIA3Automation a, AutomationElement el, int id)
    {
        try
        {
            var f = el.FrameworkAutomationElement;
            var p = el.Properties;
            string? Str(PropertyId prop) => f.TryGetPropertyValue(prop, out var v) && v is not null ? v.ToString() : null;
            var type = p.ControlType.ValueOrDefault;
            var pwd = p.IsPassword.ValueOrDefault;
            var r = p.BoundingRectangle.ValueOrDefault;
            var value = pwd ? null : Str(a.PropertyLibrary.Value.Value);
            if (value is null && !pwd && type is ControlType.Slider or ControlType.Spinner or ControlType.ProgressBar or ControlType.ScrollBar)
                value = Str(a.PropertyLibrary.RangeValue.Value);
            var state = string.Join(",", States(a, type, Str));
            var key = p.RuntimeId.ValueOrDefault is { } rt ? string.Join(".", rt) : "";
            return new(id, type.ToString(), (p.Name.ValueOrDefault ?? "").Trim(), Cut(value), new(r.X, r.Y, r.Width, r.Height),
                p.IsEnabled.ValueOrDefault, p.HasKeyboardFocus.ValueOrDefault, pwd, p.AutomationId.ValueOrDefault ?? "",
                p.ClassName.ValueOrDefault ?? "", state, p.AccessKey.ValueOrDefault ?? "", key) { Element = el };
        }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    private static IEnumerable<string> States(UIA3Automation a, ControlType type, Func<PropertyId, string?> str)
    {
        if (type is ControlType.CheckBox or ControlType.Button or ControlType.MenuItem)
        {
            var t = str(a.PropertyLibrary.Toggle.ToggleState);
            if (t is "1" or "On") yield return "on";
            else if (type == ControlType.CheckBox && t is "0" or "Off") yield return "off";
        }
        if (type is ControlType.RadioButton or ControlType.ListItem or ControlType.TabItem or ControlType.TreeItem or ControlType.DataItem
            && str(a.PropertyLibrary.SelectionItem.IsSelected) == "True") yield return "selected";
        if (type is ControlType.ComboBox or ControlType.MenuItem or ControlType.TreeItem
            && str(a.PropertyLibrary.ExpandCollapse.ExpandCollapseState) is "1" or "Expanded") yield return "expanded";
    }

    private static string? Cut(string? s) => s is { Length: > MaxValue } ? s[..MaxValue] : s;

    /// <summary>比这更长的正文不整个读取。</summary>
    public const int MaxFullText = 200000;

    /// <summary>文字框的全部内容，不截短。密码框、读不到或太长时返回 null。</summary>
    public static string? FullText(UiNode n)
    {
        if (n.IsPassword || n.Element is not { } e) return null;
        try
        {
            var s = e.Patterns.Value.PatternOrDefault is { } v ? v.Value.ValueOrDefault : e.Patterns.Text.PatternOrDefault?.DocumentRange.GetText(MaxFullText + 1);
            return s is { Length: <= MaxFullText } ? s : null;
        }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>标准的 Windows 文字框可以直接问字数，不用读出全部内容。不是时返回 0。</summary>
    public static nint EditHandle(UiNode n)
    {
        try
        {
            return n.ClassName.Equals("Edit", StringComparison.OrdinalIgnoreCase) || n.ClassName.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
                ? n.Element?.Properties.NativeWindowHandle.ValueOrDefault ?? 0 : 0;
        }
        catch (Exception ex) when (IsGone(ex)) { return 0; }
    }

    /// <summary>光标或选中文字的位置。</summary>
    public static FlaUI.Core.ITextRange? Caret(UiNode n)
    {
        try { return n.Element?.Patterns.Text.PatternOrDefault?.GetSelection() is { Length: > 0 } s ? s[0] : null; }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>光标离开了原来的位置，或者选中的文字变了；读不到时为 null。</summary>
    public static bool? CaretMoved(UiNode n, FlaUI.Core.ITextRange? was)
    {
        try
        {
            return was is null || Caret(n) is not { } now ? null : now.CompareEndpoints(TextPatternRangeEndpoint.Start, was, TextPatternRangeEndpoint.Start) != 0
                || now.CompareEndpoints(TextPatternRangeEndpoint.End, was, TextPatternRangeEndpoint.End) != 0;
        }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>文字框的选中情况：全部选中为 true（空的文字框也算），没有全部选中为 false，读不到为 null。</summary>
    public static bool? AllSelected(UiNode n)
    {
        try
        {
            if (n.Element?.Patterns.Text.PatternOrDefault is not { } t) return FullText(n) is "" ? true : null;
            int all = t.DocumentRange.GetText(-1).TrimEnd('\r', '\n').Length;
            return all == 0 || t.GetSelection().Sum(r => r.GetText(-1).Length) >= all;
        }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>
    /// 点这一点会不会按下按钮或链接。链接里的文字是单独的控件，所以要一直看到目标（或文字框）为止的上级。
    /// 目标是看不清的控件时，它自己可能就在按钮里（例如没有名称的图标），要继续看它的上级；选项卡的内容也是选项卡的下级，不算。
    /// </summary>
    public static UiNode? ButtonAt(UIA3Automation a, PixelPoint p, UiNode? target)
    {
        bool above = target is null;
        try
        {
            var e = a.FromPoint(new System.Drawing.Point(p.X, p.Y));
            for (int i = 0; e is not null && i < 12; i++, e = e.Parent)
            {
                if (Read(a, e, 0) is not { } n || n.IsTextInput && !n.IsButtonLike) return null;
                if (n.Key == target?.Key)
                {
                    if (!target!.IsOpaque) return null;
                    above = true;
                }
                if (n.IsButtonLike && !(above && n.Type == "TabItem")) return n;
            }
            return null;
        }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>重新读取同一个控件；控件已经消失时返回 null。</summary>
    public static UiNode? Refresh(UIA3Automation a, UiNode n)
    {
        if (n.Element is null) return null;
        var now = Read(a, n.Element, n.Id);
        if (now is null || now.Key != n.Key) return null;
        return now.Value is null && now.Type is "Document" or "Edit" && !now!.IsPassword ? now with { Value = ReadText(n.Element) } : now;
    }

    public static UiNode? AtPoint(UIA3Automation a, PixelPoint p)
    {
        try { return Read(a, a.FromPoint(new System.Drawing.Point(p.X, p.Y)), 0); }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>inner 是不是 outer 的下级控件，例如下拉框里的文字框。</summary>
    public static bool IsInside(UiNode inner, UiNode outer)
    {
        try
        {
            var e = inner.Element?.Parent;
            for (int i = 0; e is not null && i < 6; i++, e = e.Parent)
                if (e.Properties.RuntimeId.ValueOrDefault is { } r && string.Join(".", r) == outer.Key) return true;
            return false;
        }
        catch (Exception ex) when (IsGone(ex)) { return false; }
    }

    public static UiNode? Focused(UIA3Automation a)
    {
        try
        {
            var n = Read(a, a.FocusedElement(), 0);
            return n is { Value: null, IsPassword: false, Type: "Document" or "Edit" } ? n with { Value = ReadText(n.Element!) } : n;
        }
        catch (Exception ex) when (IsGone(ex)) { return null; }
    }

    /// <summary>控件消失、对方退出或接口超时，都会以 COM 异常出现。读取途中对方正好退出时，FlaUI 报告的是 Win32Exception。</summary>
    public static bool IsGone(Exception e) => e is System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or TimeoutException
        or UnauthorizedAccessException or NullReferenceException or InvalidOperationException
        || e.GetType().Namespace?.StartsWith("FlaUI", StringComparison.Ordinal) == true;
}
