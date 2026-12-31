using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Markdig.Syntax;
using OmniPilot.UI;
using MdTable = Markdig.Extensions.Tables.Table;
using MdRow = Markdig.Extensions.Tables.TableRow;
using MdCell = Markdig.Extensions.Tables.TableCell;
using MdBlock = Markdig.Syntax.Block;

namespace OmniPilot.Assist.Solve;

/// <summary>保存为 Markdown 和 Word。先写到旁边的临时文件再替换，写不进去时原来的文件不受影响。</summary>
internal static class Export
{
    public static void SaveMarkdown(string path, string md) => Write(path, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(MarkdownText.Plain(md).ReplaceLineEndings("\r\n"))).ToArray());
    public static void SaveWord(string path, string title, string md) => Write(path, Word(title, md));

    private static void Write(string path, byte[] data)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $"~{Guid.NewGuid().ToString("N")[..8]}.tmp");
        try
        {
            File.WriteAllBytes(temp, data);
            // 替换被占用的文件时，系统也报告“没有权限”。先试着打开，才能说清楚是哪一种原因
            if (File.Exists(path)) new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // ---------- Word ----------

    private static RunFonts Fonts(string latin = "Segoe UI", string asia = "Microsoft YaHei") => new() { Ascii = latin, HighAnsi = latin, EastAsia = asia, ComplexScript = latin };

    public static byte[] Word(string title, string md)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);
            main.AddNewPart<StyleDefinitionsPart>().Styles = Styles();
            var lists = new Lists(main);
            if (title.Length > 0) body.Append(new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Title" }), Run(new(title))));
            foreach (var b in MarkdownText.Parse(md)) Add(body, b, lists, 0, null);
            body.Append(new SectionProperties(new PageSize { Width = 11906, Height = 16838 }, new PageMargin { Top = 1300, Bottom = 1300, Left = 1300, Right = 1300, Header = 700, Footer = 700, Gutter = 0 }));
            doc.PackageProperties.Title = title;
            doc.PackageProperties.Creator = "OmniPilot";
        }
        return ms.ToArray();
    }

    private static Styles Styles()
    {
        var s = new Styles(new DocDefaults(new RunPropertiesDefault(new RunPropertiesBaseStyle(Fonts(), new FontSize { Val = "22" })),
            new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(new SpacingBetweenLines { After = "120", Line = "320", LineRule = LineSpacingRuleValues.Auto }))));
        s.Append(new Style(new StyleName { Val = "Normal" }) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });
        void Head(string id, string name, string size, int level)
        {
            var p = new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = "240", After = "100" });
            if (level >= 0) p.Append(new OutlineLevel { Val = level });
            s.Append(new Style(new StyleName { Val = name }, new BasedOn { Val = "Normal" }, new NextParagraphStyle { Val = "Normal" }, p,
                new StyleRunProperties(new Bold(), new Color { Val = "1F4E99" }, new FontSize { Val = size })) { Type = StyleValues.Paragraph, StyleId = id });
        }
        Head("Title", "Title", "36", -1);
        for (int i = 1; i <= 6; i++) Head("Heading" + i, "heading " + i, i switch { 1 => "32", 2 => "28", 3 => "25", _ => "23" }, i - 1);
        return s;
    }

    /// <summary>每个列表单独编号，否则第二个列表会接着第一个。</summary>
    private sealed class Lists
    {
        private readonly Numbering _n = new();
        private int _next = 1;
        public Lists(MainDocumentPart main) => main.AddNewPart<NumberingDefinitionsPart>().Numbering = _n;

        public int New(bool ordered, int start)
        {
            int id = _next++;
            var a = new AbstractNum(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel }) { AbstractNumberId = id };
            for (int l = 0; l < 9; l++)
                a.Append(new Level(new StartNumberingValue { Val = l == 0 ? start : 1 }, new NumberingFormat { Val = ordered ? NumberFormatValues.Decimal : NumberFormatValues.Bullet },
                    new LevelText { Val = ordered ? $"%{l + 1}." : "•" }, new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = ((l + 1) * 440).ToString(), Hanging = "440" })) { LevelIndex = l });
            // 定义必须排在引用之前
            var last = _n.Elements<AbstractNum>().LastOrDefault();
            if (last is null) _n.PrependChild(a); else _n.InsertAfter(a, last);
            _n.Append(new NumberingInstance(new AbstractNumId { Val = id }) { NumberID = id });
            return id;
        }
    }

    private static Run Run(TextSpan s)
    {
        if (s.Break) return new Run(new Break());
        var p = new RunProperties();
        if (s.Code) p.Append(Fonts("Consolas"));
        if (s.Bold) p.Append(new Bold());
        if (s.Italic) p.Append(new Italic());
        if (s.Strike) p.Append(new Strike());
        if (s.Url is not null) p.Append(new Color { Val = "1F4E99" });
        return new Run(p, new Text(Clean(s.Text)) { Space = SpaceProcessingModeValues.Preserve });
    }

    /// <summary>XML 不允许的控制字符会让 Word 打不开文件。</summary>
    private static string Clean(string s) => string.Concat(s.EnumerateRunes().Where(r => r.Value is 9 or 10 or 13 or >= 0x20 and not (0xFFFE or 0xFFFF)));

    private static Paragraph Para(IEnumerable<TextSpan> spans, ParagraphProperties? look = null)
    {
        var p = new Paragraph();
        if (look is not null) p.Append(look);
        foreach (var s in spans) p.Append(Run(s));
        // 文字和网址不同时，把网址写在后面，打印出来也能看到
        foreach (var u in spans.Where(s => s.Url is not null && Links.IsWeb(s.Url) && !spans.Any(x => x.Text == s.Url)).Select(s => s.Url!).Distinct()) p.Append(Run(new($"（{u}）")));
        return p;
    }

    private static void Add(OpenXmlElement to, MdBlock b, Lists lists, int level, int? list)
    {
        ParagraphProperties? Look() => list is { } id ? new(new NumberingProperties(new NumberingLevelReference { Val = level }, new NumberingId { Val = id }), new SpacingBetweenLines { After = "60" })
            : level > 0 ? new(new Indentation { Left = (level * 440).ToString() }) : null;
        switch (b)
        {
            case HeadingBlock h: to.Append(Para(MarkdownText.Spans(h.Inline), new(new ParagraphStyleId { Val = "Heading" + Math.Clamp(h.Level, 1, 6) }))); break;
            case ParagraphBlock p: to.Append(Para(MarkdownText.Spans(p.Inline), Look())); break;
            case CodeBlock c:
                foreach (var line in c.Lines.ToString().ReplaceLineEndings("\n").Split('\n'))
                    to.Append(Para([new(line, Code: true)], new(new Shading { Val = ShadingPatternValues.Clear, Fill = "F3F4F6" }, new SpacingBetweenLines { After = "0" })));
                break;
            case ThematicBreakBlock: to.Append(new Paragraph(new ParagraphProperties(new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 6, Color = "BFC5CE", Space = 1 })))); break;
            case ListBlock l:
                int number = lists.New(l.IsOrdered, int.TryParse(l.OrderedStart, out var from) && from > 0 ? from : 1);
                int depth = Math.Min(8, list is null ? level : level + 1);
                foreach (var item in l.OfType<ListItemBlock>())
                {
                    bool first = true;
                    foreach (var x in item)
                    {
                        // 同一项中的后续段落只缩进，不再编号
                        if (x is ListBlock) Add(to, x, lists, depth, number);
                        else Add(to, x, lists, first ? depth : depth + 1, first ? number : null);
                        first = false;
                    }
                }
                break;
            case MdTable t: to.Append(Table(t), new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "60" }))); break;
            case QuoteBlock q: foreach (var x in q) Add(to, x, lists, level + 1, null); break;
            case LeafBlock { Inline: { } inl }: to.Append(Para(MarkdownText.Spans(inl), Look())); break;
        }
    }

    private static Table Table(MdTable t)
    {
        int columns = Math.Max(1, MarkdownText.Columns(t)), width = 9300 / columns;
        T Line<T>() where T : BorderType, new() => new() { Val = BorderValues.Single, Size = 4, Color = "BFC5CE" };
        var table = new Table(new TableProperties(new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            new TableBorders(Line<TopBorder>(), Line<LeftBorder>(), Line<BottomBorder>(), Line<RightBorder>(), Line<InsideHorizontalBorder>(), Line<InsideVerticalBorder>())),
            new TableGrid(Enumerable.Range(0, columns).Select(_ => new GridColumn { Width = width.ToString() })));
        foreach (var row in t.OfType<MdRow>())
        {
            var tr = new TableRow();
            if (row.IsHeader) tr.Append(new TableRowProperties(new TableHeader()));
            var cells = row.OfType<MdCell>().ToList();
            for (int i = 0; i < columns; i++)
            {
                var spans = i < cells.Count ? cells[i].OfType<LeafBlock>().SelectMany(p => MarkdownText.Spans(p.Inline)).ToList() : [];
                var p = Para(row.IsHeader ? [.. spans.Select(s => s with { Bold = true })] : spans, new(new SpacingBetweenLines { Before = "40", After = "40" }));
                var look = new TableCellProperties(new TableCellWidth { Width = width.ToString(), Type = TableWidthUnitValues.Dxa });
                if (row.IsHeader) look.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = "EEF2F8" });
                tr.Append(new TableCell(look, p));
            }
            table.Append(tr);
        }
        return table;
    }
}
