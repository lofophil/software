using System.Text.RegularExpressions;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Screen;

namespace OmniPilot.Core.Tools;

/// <summary>危险操作的确认摘要：删除、发送的对象、收件人和数量一定写在摘要里，不能只在详情中。</summary>
internal static partial class ConfirmBriefs
{
    [GeneratedRegex(@"(?:选中|已选择|已选中|选择了|已选)\s*(\d+)\s*(?:个|项|封|条)|(\d+)\s+(?:items?|files?|messages?|conversations?)\s+selected", RegexOptions.IgnoreCase)] private static partial Regex Count();
    [GeneratedRegex(@"收件人|收信人|接收人|发送给|发给|联系人|抄送|密送|^到$|^to\b|^cc\b|^bcc\b|recipient|phone number|手机号|电话", RegexOptions.IgnoreCase)] private static partial Regex Recipient();
    [GeneratedRegex(@"主题|标题|subject|title", RegexOptions.IgnoreCase)] private static partial Regex Subject();
    [GeneratedRegex(@"[^\s\\/:*?""<>|“”‘’「」]+\.[A-Za-z0-9]{1,5}(?![A-Za-z0-9])")] private static partial Regex FileName();
    [GeneratedRegex(@"[^\s@;；,，、<>（()）]+@[^\s@;；,，、<>（()）]+")] private static partial Regex Mail();
    [GeneratedRegex(@"\s*(?:[;；、\r\n]|[,，](?!\s*(?:Jr|Sr|Inc|Ltd)\b))\s*")] private static partial Regex Between();
    [GeneratedRegex(@"[;；\r\n]+")] private static partial Regex Semicolon();
    [GeneratedRegex(@"\s*[（(]&?[A-Za-z][）)]|&|\t.*$")] private static partial Regex Mnemonic();

    /// <param name="described">对动作目标的说明，例如“删除”按钮的名称或按键。</param>
    /// <param name="window">目标窗口的全部控件，用来找选中的文件和收件人。</param>
    /// <param name="front">目标所在的对话框的控件。</param>
    public static ConfirmBrief Danger(ITextCatalog t, string category, ActionItem a, UiNode? target, string described, IReadOnlyList<UiNode> window, IReadOnlyList<UiNode> front,
        IReadOnlyList<(string Label, string Text)> fields, string title)
    {
        // 按钮自己的名称最准确，例如“不保存”“永久删除”
        var button = target is { IsButtonLike: true, IsOpaque: false } && Mnemonic().Replace(target.Name, "").Trim() is { Length: > 0 and <= 16 } n ? n : "";
        var action = category == "model" ? "" : button.Length > 0 ? button : t["core.brief." + category];
        var at = t.Format("core.brief.window", title);
        switch (category)
        {
            case "delete":
            {
                var chosen = Chosen(window);
                if (chosen.Count == 0 && target is { Type: "ListItem" or "DataItem" or "TreeItem", Name.Length: > 0 }) chosen.Add(target.Name);
                int count = Math.Max(chosen.Count, window.Concat(front).Select(x => Count().Match(x.Name)).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)).DefaultIfEmpty(0).Max());
                // 对话框里写着要删除的文件时，以对话框为准
                // 邮件地址看起来也像文件名（name@example.com），但它是收件人，不是要删除的东西
                var asked = ReferenceEquals(front, window) ? null : front.Where(x => x.Type is "Text").Select(x => FileName().Match(Mail().Replace(x.Name, " "))).FirstOrDefault(m => m.Success)?.Value;
                var what = asked ?? chosen.FirstOrDefault() ?? "";
                if (what.Length > 0) return new(action, what, count > 1 ? t.Format("core.brief.items", count) : "", at);
                // 只知道删除几项
                if (count > 1) return new(action, t.Format("core.brief.count", count), "", at);
                // 不知道删除的是什么：写明按的是哪个按钮、在哪个窗口，不能把窗口名当成要删除的东西
                return button.Length > 0 ? new(t["core.brief.press"], t.Format("core.brief.button", button), "", at) : new(action, t["core.brief.unknown"], "", at);
            }
            case "send" or "publish" or "submit":
            {
                var to = Recipients(fields.Where(x => Recipient().IsMatch(x.Label)).Select(x => x.Text));
                var what = fields.FirstOrDefault(x => Subject().IsMatch(x.Label)).Text ?? (a.Text is { Length: > 0 } typed ? $"“{typed.Trim()}”" : fields.FirstOrDefault(x => !Recipient().IsMatch(x.Label) && x.Label != t["core.confirm.chosen"]).Text is { Length: > 0 } body ? $"“{body}”" : "");
                return new(action, what, "", to.Count switch { 0 => at, 1 => t.Format("core.brief.to", to[0]), var many => t.Format("core.brief.to_many", many, to[0]) });
            }
            case "command": return new(action, a.Text?.Trim() ?? described, "", at);
            case "model": return new(described.StartsWith('“') ? t["core.action." + System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(a.Kind.ToString())] : t["core.brief.submit"], described, "", at);
            case "personal": return new(action, described, "", at);
            default: return new(action, button.Length > 0 ? "" : described, "", at);
        }
    }

    /// <summary>
    /// 一个输入框里可能有好几个收件人。相同的只算一个。
    /// 有分号时，逗号是“姓, 名”的一部分，不分开；但一段里有几个邮件地址时一定不是一个人，仍按逗号分开，人数不会写少。
    /// </summary>
    internal static List<string> Recipients(IEnumerable<string> fields)
    {
        static IEnumerable<string> Commas(string x) => Mail().Count(x) > 1 && !Between().IsMatch(x.Trim()) ? x.Split(' ') : Between().Split(x);
        return [.. fields.SelectMany(x => x.AsSpan().ContainsAny(';', '；') ? Semicolon().Split(x).SelectMany(p => Mail().Count(p) > 1 ? Commas(p) : p.Split('、')) : Commas(x))
            .Select(x => x.Trim()).Where(x => x.Any(char.IsLetterOrDigit)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>选中的文件、邮件等。导航栏里选中的文件夹不算。</summary>
    public static List<string> Chosen(IReadOnlyList<UiNode> nodes) =>
        [.. nodes.Where(n => n.Type is "ListItem" or "DataItem" && n.Name.Length > 0 && n.State.Split(',').Contains("selected")).Select(n => n.Name)];
}
