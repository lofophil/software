using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using OmniPilot.Core.Contracts;
using MdInline = Markdig.Syntax.Inlines.Inline;
using MdTable = Markdig.Extensions.Tables.Table;
using MdBlock = Markdig.Syntax.Block;

namespace OmniPilot.UI;

/// <summary>一段带格式的文字。Break 表示换行；Soft 是原文中的单个换行，Markdown 把它当作空格。</summary>
public sealed record TextSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, bool Strike = false, string? Url = null, bool Break = false, bool Soft = false);

/// <summary>模型回答的 Markdown。窗口、Word、提示、浮标和朗读使用同一个解析结果，所以内容一致。</summary>
public static partial class MarkdownText
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseCjkFriendlyEmphasis().UsePipeTables().UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough).UseTaskLists().UseAutoLinks().DisableHtml().Build();

    public static MarkdownDocument Parse(string md) => Markdig.Markdown.Parse(Plain(md), Pipeline);

    // ---------- 公式 ----------

    [GeneratedRegex(@"\\\((?<m>.+?)\\\)|\\\[(?<m>.+?)\\\]|\$\$(?<m>.+?)\$\$|\$(?<m>[^$\n]*\\[a-zA-Z]+[^$\n]*|[^$\n]*[_^][^$\n]*)\$", RegexOptions.Singleline)] private static partial Regex Math();
    [GeneratedRegex(@"\\[dt]?frac\s*\{(?<a>[^{}]*)\}\s*\{(?<b>[^{}]*)\}")] private static partial Regex Frac();
    [GeneratedRegex(@"\\sqrt\s*\{(?<a>[^{}]*)\}")] private static partial Regex Sqrt();
    [GeneratedRegex(@"\\(text|mathrm|mathbf|operatorname)\s*\{(?<a>[^{}]*)\}")] private static partial Regex Text_();
    [GeneratedRegex(@"(?<k>[\^_])(\{(?<v>[^{}]*)\}|(?<v>[0-9A-Za-z+\-]))")] private static partial Regex Script();
    [GeneratedRegex(@"\\([a-zA-Z]+)(\s?)")] private static partial Regex Command();

    private static readonly Dictionary<string, string> Symbols = new()
    {
        ["times"] = "×", ["cdot"] = "·", ["div"] = "÷", ["pm"] = "±", ["leq"] = "≤", ["le"] = "≤", ["geq"] = "≥", ["ge"] = "≥", ["neq"] = "≠", ["ne"] = "≠", ["approx"] = "≈",
        ["pi"] = "π", ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["theta"] = "θ", ["lambda"] = "λ", ["mu"] = "μ", ["sigma"] = "σ", ["omega"] = "ω", ["Delta"] = "Δ", ["infty"] = "∞",
        ["sum"] = "∑", ["int"] = "∫", ["to"] = "→", ["rightarrow"] = "→", ["Rightarrow"] = "⇒", ["therefore"] = "∴", ["because"] = "∵", ["angle"] = "∠", ["triangle"] = "△", ["circ"] = "°",
        ["left"] = "", ["right"] = "", ["quad"] = "  ", ["qquad"] = "    ", ["ldots"] = "…", ["cdots"] = "…", ["in"] = "∈", ["cup"] = "∪", ["cap"] = "∩", ["perp"] = "⊥", ["parallel"] = "∥",
    };

    private static string Raise(string s, string from, string to) => s.All(c => from.Contains(c)) ? string.Concat(s.Select(c => to[from.IndexOf(c)])) : "";
    private static string Group(string s) => s.Trim() is var t && t.All(char.IsLetterOrDigit) ? t : $"({t})";

    /// <summary>说明中要求模型不用 LaTeX；仍然出现时换成普通字符。</summary>
    public static string Plain(string md) => Math().Replace(md, m =>
    {
        var s = m.Groups["m"].Value.Trim();
        s = Text_().Replace(s, "${a}");
        for (int i = 0; i < 6; i++)
        {
            var next = Sqrt().Replace(Frac().Replace(s, f => $"{Group(f.Groups["a"].Value)}/{Group(f.Groups["b"].Value)}"), f => $"√{Group(f.Groups["a"].Value)}");
            if (next == s) break;
            s = next;
        }
        s = Command().Replace(s, c => !Symbols.TryGetValue(c.Groups[1].Value, out var sign) ? c.Groups[1].Value + " " : sign.Length > 0 ? sign + c.Groups[2].Value : "");
        s = Script().Replace(s, k =>
        {
            var v = k.Groups["v"].Value;
            bool up = k.Groups["k"].Value == "^";
            var small = up ? Raise(v, "0123456789+-n", "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻ⁿ") : Raise(v, "0123456789+-n", "₀₁₂₃₄₅₆₇₈₉₊₋ₙ");
            return small.Length > 0 ? small : v == "°" ? v : (up ? "^" : "_") + Group(v);
        });
        return s.Replace("\\\\", "\n").Replace("\\,", " ").Replace("\\;", " ").Replace("\\{", "{").Replace("\\}", "}").Replace("*", "\\*").Replace("_", "\\_").Trim();
    });

    // ---------- 行内文字 ----------

    public static List<TextSpan> Spans(ContainerInline? root)
    {
        var list = new List<TextSpan>();
        void Walk(ContainerInline? c, TextSpan look)
        {
            for (MdInline? i = c?.FirstChild; i is not null; i = i.NextSibling)
                switch (i)
                {
                    case LiteralInline t: list.Add(look with { Text = t.Content.ToString() }); break;
                    case CodeInline k: list.Add(look with { Text = k.Content, Code = true }); break;
                    case LineBreakInline b: list.Add(b.IsHard ? new("", Break: true) : look with { Text = " ", Soft = true }); break;
                    case EmphasisInline { DelimiterChar: '~' } e: Walk(e, look with { Strike = true }); break;
                    case EmphasisInline e: Walk(e, e.DelimiterCount >= 2 ? look with { Bold = true } : look with { Italic = true }); break;
                    case LinkInline { IsImage: true } l: Walk(l, look); break;
                    case LinkInline l: Walk(l, look with { Url = l.Url }); break;
                    case AutolinkInline l: list.Add(look with { Text = l.Url, Url = l.Url }); break;
                    case HtmlEntityInline h: list.Add(look with { Text = h.Transcoded.ToString() }); break;
                    case TaskList t: list.Add(look with { Text = t.Checked ? "☑ " : "☐ " }); break;
                    case ContainerInline x: Walk(x, look); break;
                    default: list.Add(look with { Text = i.ToString() ?? "" }); break;
                }
        }
        Walk(root, new(""));
        return list;
    }

    // ---------- 纯文字 ----------

    /// <summary>
    /// 去掉全部 Markdown 符号，用于提示卡、浮标和朗读。spoken 时不读网址和代码，表格的一行读成一句。
    /// </summary>
    public static string ToPlain(string md, bool spoken = false)
    {
        var lines = new List<string>();
        string Text(ContainerInline? c) => string.Concat(Spans(c).Select(s => s.Break || s.Soft ? "\n" : spoken && s.Url == s.Text ? "" : s.Text)).Trim();
        void Add(MdBlock b, string head)
        {
            switch (b)
            {
                case CodeBlock c: if (!spoken) lines.Add(head + c.Lines.ToString().TrimEnd()); break;
                case ListBlock l:
                    int n = l.IsOrdered && int.TryParse(l.OrderedStart, out var from) ? from : 1;
                    foreach (var item in l.OfType<ListItemBlock>())
                    {
                        var mark = head + (l.IsOrdered ? $"{n++}. " : spoken ? "" : "• ");
                        foreach (var x in item) { Add(x, mark); mark = ""; }
                    }
                    break;
                case MdTable t:
                    foreach (var row in t.OfType<Markdig.Extensions.Tables.TableRow>())
                        lines.Add(head + string.Join(spoken ? "，" : "  ", row.OfType<Markdig.Extensions.Tables.TableCell>().Select(c => string.Join(" ", c.OfType<LeafBlock>().Select(x => Text(x.Inline)))).Where(s => s.Length > 0)) + (spoken ? "。" : ""));
                    break;
                case ContainerBlock q: foreach (var x in q) { Add(x, head); head = ""; } break;
                case LeafBlock { Inline: { } inl }: if (Text(inl) is { Length: > 0 } s) lines.Add(head + s); break;
            }
        }
        foreach (var b in Parse(md)) Add(b, "");
        return string.Join("\n", lines).Trim();
    }

    // ---------- 窗口 ----------

    /// <summary>lines：原文的单个换行也换行显示，对话中的回答使用。</summary>
    public static FlowDocument ToFlow(string md, Action<string>? open = null, bool lines = false)
    {
        var d = new FlowDocument { PagePadding = new(0), FontFamily = new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI, Segoe UI Symbol"), FontSize = 14 };
        d.SetResourceReference(FlowDocument.ForegroundProperty, ThemeKeys.Text);
        foreach (var b in Parse(md)) if (Flow(b, open, lines) is { } x) d.Blocks.Add(x);
        // 最后一段后面不留空，和下面的内容距离一致
        if (d.Blocks.LastBlock is { } last) last.Margin = new(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
        return d;
    }

    private static Paragraph Para(ContainerInline? c, Action<string>? open, Thickness margin, bool lines)
    {
        var p = new Paragraph { Margin = margin, LineHeight = 23 };
        foreach (var s in Spans(c))
        {
            if (s.Break || s.Soft && lines) { p.Inlines.Add(new LineBreak()); continue; }
            var r = new Run(s.Text);
            if (s.Bold) r.FontWeight = FontWeights.Bold;
            if (s.Italic) r.FontStyle = FontStyles.Italic;
            if (s.Strike) r.TextDecorations = TextDecorations.Strikethrough;
            if (s.Code) { r.FontFamily = new("Consolas, Microsoft YaHei UI"); r.SetResourceReference(TextElement.BackgroundProperty, ThemeKeys.Panel); }
            if (s.Url is { } u && Links.IsWeb(u) && open is not null)
            {
                var h = new Hyperlink(r) { ToolTip = u };
                h.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.Accent);
                h.Click += (_, _) => open(u);
                p.Inlines.Add(h);
            }
            else p.Inlines.Add(r);
        }
        return p;
    }

    private static System.Windows.Documents.Block? Flow(MdBlock b, Action<string>? open, bool lines)
    {
        switch (b)
        {
            case HeadingBlock h:
                var title = Para(h.Inline, open, new(0, h.Level <= 2 ? 14 : 10, 0, 6), lines);
                (title.FontSize, title.FontWeight) = (h.Level switch { 1 => 19, 2 => 17, _ => 15 }, FontWeights.Bold);
                title.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.Accent);
                return title;
            case ParagraphBlock p: return Para(p.Inline, open, new(0, 0, 0, 9), lines);
            case CodeBlock c:
                var code = new Paragraph(new Run(c.Lines.ToString())) { FontFamily = new("Consolas, Microsoft YaHei UI"), Padding = new(12, 8, 12, 8), Margin = new(0, 0, 0, 9) };
                code.SetResourceReference(System.Windows.Documents.Block.BackgroundProperty, ThemeKeys.Panel);
                return code;
            case ThematicBreakBlock:
                var line = new Paragraph { BorderThickness = new(0, 0, 0, 1), Margin = new(0, 2, 0, 11), FontSize = 2 };
                line.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, ThemeKeys.Border);
                return line;
            case ListBlock l:
                var list = new List { MarkerStyle = l.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new(0, 0, 0, 9), Padding = new(26, 0, 0, 0) };
                if (l.IsOrdered && int.TryParse(l.OrderedStart, out var from) && from > 0) list.StartIndex = from;
                foreach (var item in l.OfType<ListItemBlock>())
                {
                    var li = new ListItem();
                    foreach (var x in item) if (Flow(x, open, lines) is { } y) { if (y is Paragraph q) q.Margin = new(0, 0, 0, 4); li.Blocks.Add(y); }
                    list.ListItems.Add(li);
                }
                return list;
            case MdTable t:
                var table = new System.Windows.Documents.Table { CellSpacing = 0, Margin = new(0, 2, 0, 11) };
                var rows = new TableRowGroup();
                table.RowGroups.Add(rows);
                for (int i = 0; i < Columns(t); i++) table.Columns.Add(new());
                foreach (var row in t.OfType<Markdig.Extensions.Tables.TableRow>())
                {
                    var tr = new System.Windows.Documents.TableRow();
                    foreach (var cell in row.OfType<Markdig.Extensions.Tables.TableCell>())
                    {
                        var td = new System.Windows.Documents.TableCell { BorderThickness = new(0, 0, 0, 1), Padding = new(8, 6, 8, 6) };
                        td.SetResourceReference(System.Windows.Documents.TableCell.BorderBrushProperty, ThemeKeys.Border);
                        if (row.IsHeader) { td.FontWeight = FontWeights.Bold; td.SetResourceReference(TextElement.BackgroundProperty, ThemeKeys.Panel); }
                        foreach (var x in cell) if (Flow(x, open, lines) is { } y) { y.Margin = new(0); td.Blocks.Add(y); }
                        tr.Cells.Add(td);
                    }
                    rows.Rows.Add(tr);
                }
                return table;
            case QuoteBlock q:
                var sec = new Section { BorderThickness = new(3, 0, 0, 0), Padding = new(12, 0, 0, 0), Margin = new(0, 0, 0, 9) };
                sec.SetResourceReference(System.Windows.Documents.Block.BorderBrushProperty, ThemeKeys.Border);
                foreach (var x in q) if (Flow(x, open, lines) is { } y) sec.Blocks.Add(y);
                return sec;
            case LeafBlock { Inline: { } inl }: return Para(inl, open, new(0, 0, 0, 9), lines);
            default: return null;
        }
    }

    public static int Columns(MdTable t) => t.OfType<Markdig.Extensions.Tables.TableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
}

public static class Links
{
    public static bool IsWeb(string? u) => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme is "http" or "https";
}
