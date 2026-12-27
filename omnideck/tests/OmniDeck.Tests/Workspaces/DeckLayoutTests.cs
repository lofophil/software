using OmniDeck.Core.Workspaces;

namespace OmniDeck.Tests.Workspaces;

[TestClass]
public sealed class DeckLayoutTests
{
    private const double Width = 1328, Height = 796; // the size in the approved mockups

    private static DeckLayout Make(LayoutKind kind, int count, double width = Width, double ratio = 0.45) =>
        new(kind, Enumerable.Repeat(400.0, count).ToArray(), ratio, width, Height);

    private static bool[] Visible(DeckSlot[] slots) => [.. slots.Select(s => s.Visible)];

    // ---- Columns ----

    [TestMethod]
    public void Columns_AreCutAtTheEdge()
    {
        var slots = Make(LayoutKind.Columns, 5).Compute(0);
        CollectionAssert.AreEqual(new double[] { 8, 416, 824, 1232, 1640 }, slots.Select(s => s.X).ToArray());
        CollectionAssert.AreEqual(new[] { true, true, true, true, false }, Visible(slots));
        Assert.IsTrue(slots.All(s => s.Y == 0 && s.Height == Height));
    }

    [TestMethod]
    public void Columns_ScrollByWholeColumns()
    {
        var layout = Make(LayoutKind.Columns, 5);
        Assert.AreEqual(2, layout.MaxScroll());
        var slots = layout.Compute(2);
        CollectionAssert.AreEqual(new[] { false, false, true, true, true }, Visible(slots));
        Assert.AreEqual(8, slots[2].X);
        Assert.IsLessThanOrEqualTo(Width, slots[4].Right);
        Assert.AreEqual(0, Make(LayoutKind.Columns, 2).MaxScroll());
        Assert.AreEqual(2, Make(LayoutKind.Columns, 3, width: 300).MaxScroll(), "even in a tiny window the last column is reachable");
    }

    [TestMethod]
    public void Columns_WidthStaysBetween320AndTheView()
    {
        Assert.AreEqual(320, DeckLayout.ClampWidth(10, 1000));
        Assert.AreEqual(984, DeckLayout.ClampWidth(5000, 1000));
        Assert.AreEqual(320, DeckLayout.ClampWidth(5000, 200));
    }

    [TestMethod]
    public void Columns_DropResizeAndScrollToShow()
    {
        var layout = Make(LayoutKind.Columns, 5);
        var slots = layout.Compute(1);
        Assert.AreEqual(1, layout.DropAt(slots, 100, 0).Index);
        Assert.AreEqual(2, layout.DropAt(slots, 300, 0).Index);
        Assert.AreEqual(5, layout.DropAt(slots, 5000, 0).Index);
        Assert.AreEqual(1, layout.ResizeAt(slots, 410));
        Assert.AreEqual(-1, layout.ResizeAt(slots, 200));
        Assert.AreEqual(2, layout.ScrollToShow(0, 4));
        Assert.AreEqual(1, layout.ScrollToShow(3, 1));
        Assert.AreEqual(0, layout.ScrollToShow(0, 2));
    }

    // ---- Main ----

    [TestMethod]
    public void Main_FirstColumnIsLargeAndTheOthersAreStacked()
    {
        var slots = Make(LayoutKind.Main, 5).Compute(0);
        Assert.AreEqual(new DeckSlot(8, 0, 590, Height, true), slots[0]);
        Assert.AreEqual((slots[1].X, slots[1].Width), (slots[2].X, slots[2].Width));
        Assert.AreEqual((0.0, 394.0), (slots[1].Y, slots[1].Height));
        Assert.AreEqual((402.0, 394.0), (slots[2].Y, slots[2].Height));
        Assert.AreEqual(slots[1].Right + 8, slots[3].X);
        Assert.AreEqual(Width - 8, slots[3].Right, 1);
        Assert.IsTrue(slots.All(s => s.Visible));
    }

    [TestMethod]
    public void Main_ScrollsByStacksAndKeepsTheFirstColumn()
    {
        var layout = Make(LayoutKind.Main, 8);
        Assert.AreEqual(4, layout.Units);
        Assert.AreEqual(2, layout.MaxScroll());
        CollectionAssert.AreEqual(new[] { true, false, false, false, false, true, true, true }, Visible(layout.Compute(2)));
        Assert.AreEqual(2, layout.ScrollToShow(0, 7));
        Assert.AreEqual(1, layout.ScrollToShow(1, 0), "the first column is always there");
        Assert.IsTrue(layout.Compute(0).Where(s => s.Visible).Skip(1).All(s => s.Width >= 340));
    }

    [TestMethod]
    public void Main_LonelyColumnsFillTheirSpace()
    {
        Assert.AreEqual(new DeckSlot(8, 0, 1312, Height, true), Make(LayoutKind.Main, 1).Compute(0)[0]);
        var two = Make(LayoutKind.Main, 2).Compute(0);
        Assert.AreEqual(Height, two[1].Height);
        Assert.AreEqual(1320, two[1].Right);
    }

    [TestMethod]
    public void Main_DraggingTheGapChangesTheRatio()
    {
        var layout = Make(LayoutKind.Main, 3);
        var slots = layout.Compute(0);
        Assert.AreEqual(0, layout.ResizeAt(slots, slots[0].Right + 4));
        Assert.AreEqual(-1, layout.ResizeAt(slots, slots[1].Right + 2));
        var wider = layout with { Ratio = layout.RatioFor(700) };
        Assert.AreEqual(700, wider.Compute(0)[0].Width, 1);
        var widest = layout with { Ratio = layout.RatioFor(5000) };
        Assert.IsGreaterThanOrEqualTo(340, widest.Compute(0)[1].Width);
        Assert.AreEqual(320, (layout with { Ratio = layout.RatioFor(0) }).Compute(0)[0].Width);
    }

    // ---- Grid ----

    [TestMethod]
    public void Grid_FourCellsFillTheScreenTopToBottomFirst()
    {
        var slots = Make(LayoutKind.Grid, 4).Compute(0);
        CollectionAssert.AreEqual(new[]
        {
            new DeckSlot(8, 0, 652, 394, true), new DeckSlot(8, 402, 652, 394, true),
            new DeckSlot(668, 0, 652, 394, true), new DeckSlot(668, 402, 652, 394, true),
        }, slots);
    }

    [TestMethod]
    public void Grid_MoreThanFourScrollByOneColumn()
    {
        var layout = Make(LayoutKind.Grid, 7);
        Assert.AreEqual(2, layout.MaxScroll());
        CollectionAssert.AreEqual(new[] { false, false, true, true, true, true, false }, Visible(layout.Compute(1)));
        Assert.AreEqual(Height, layout.Compute(2)[6].Height, "a single last column uses the full height");
        Assert.AreEqual(2, layout.ScrollToShow(0, 6));
        Assert.AreEqual(-1, layout.ResizeAt(layout.Compute(0), 664));
    }

    [TestMethod]
    public void Stacked_DropGoesAboveOrBelowTheCell()
    {
        var layout = Make(LayoutKind.Grid, 4);
        var slots = layout.Compute(0);
        Assert.AreEqual(0, layout.DropAt(slots, 100, 50).Index);
        Assert.AreEqual(1, layout.DropAt(slots, 100, 350).Index);
        Assert.AreEqual(2, layout.DropAt(slots, 700, 50).Index);
        Assert.AreEqual(4, layout.DropAt(slots, 5000, 5000).Index);
        var line = layout.DropAt(slots, 100, 350).Marker;
        Assert.IsTrue(line.Y >= slots[0].Bottom && line.Bottom <= slots[1].Y, "the line must be in the gap, a page would cover it");
        var main = Make(LayoutKind.Main, 3);
        Assert.AreEqual(0, main.DropAt(main.Compute(0), 100, 700).Index, "the large column can be replaced from anywhere on it");
    }

    // ---- All layouts ----

    [TestMethod]
    [DataRow(LayoutKind.Columns)]
    [DataRow(LayoutKind.Main)]
    [DataRow(LayoutKind.Grid)]
    public void Every_MaximizedColumnFillsTheView(LayoutKind kind)
    {
        var slots = Make(kind, 5).Compute(0, maximized: 3);
        Assert.AreEqual(new DeckSlot(8, 0, 1312, Height, true), slots[3]);
        Assert.AreEqual(1, slots.Count(s => s.Visible));
    }

    /// <summary>Pages are system windows: overlapping ones, or one over the side rail, cannot be hidden by WPF.</summary>
    [TestMethod]
    [DataRow(LayoutKind.Columns)]
    [DataRow(LayoutKind.Main)]
    [DataRow(LayoutKind.Grid)]
    public void Every_VisibleCellsNeverOverlapAndEveryColumnIsReachable(LayoutKind kind)
    {
        foreach (var width in new double[] { 200, 336 /* beside a wide side panel */, 568, 900, 1328, 1848, 3768 })
            for (var count = 0; count <= 16; count++)
            {
                var layout = Make(kind, count, width);
                var seen = new HashSet<int>();
                for (var scroll = 0; scroll <= layout.MaxScroll(); scroll++)
                {
                    var slots = layout.Compute(scroll);
                    var shown = Enumerable.Range(0, count).Where(i => slots[i].Visible).ToList();
                    seen.UnionWith(shown);
                    foreach (var i in shown)
                    {
                        Assert.IsGreaterThanOrEqualTo(8, slots[i].X);
                        foreach (var j in shown.Where(j => j > i))
                            Assert.IsFalse(slots[i].X < slots[j].Right && slots[j].X < slots[i].Right
                                           && slots[i].Y < slots[j].Bottom && slots[j].Y < slots[i].Bottom, $"{kind} {count} at {width}: {i} and {j}");
                    }
                }
                Assert.HasCount(count, seen, $"{kind} {count} at {width}");
                for (var i = 0; i < count; i++)
                    Assert.IsTrue(layout.Compute(Math.Min(layout.ScrollToShow(0, i), layout.MaxScroll()))[i].Visible, $"{kind} {count} at {width}: show {i}");
            }
    }
}
