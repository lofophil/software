using System.Windows.Controls;
using OmniDeck.App.Columns;
using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;
using LayoutKind = OmniDeck.Core.Workspaces.LayoutKind;

namespace OmniDeck.Tests.Columns;

/// <summary>The lines between the pages of "main" and "grid", which the user can drag up and down, in "grid" also left and right.</summary>
[TestClass]
public sealed class SplitTests
{
    private const double Width = 1300, Height = 800, Gap = DeckLayout.Gap;

    private static DeckSlot[] Slots(LayoutKind layout, int count, DeckSplit split, double width = Width, double height = Height, int scroll = 0)
    {
        var slots = new DeckLayout(layout, [.. Enumerable.Repeat(400d, count)], 0.45, width, height).Compute(scroll);
        split.Apply(layout, slots, height);
        return slots;
    }

    [TestMethod]
    [DataRow(LayoutKind.Columns)]
    [DataRow(LayoutKind.Main)]
    [DataRow(LayoutKind.Grid)]
    public void Even_IsWhatTheLayoutMakes(LayoutKind layout)
    {
        for (var count = 0; count <= 7; count++)
            foreach (var width in new[] { 1300d, 1301, 640, 0 })
                CollectionAssert.AreEqual(
                    new DeckLayout(layout, [.. Enumerable.Repeat(400d, count)], 0.45, width, 801).Compute(0),
                    Slots(layout, count, DeckSplit.Even, width, 801), $"{count} pages, {width} wide");
    }

    /// <summary>Whatever the split: nothing overlaps, nothing leaves the view, and the gaps stay.</summary>
    [TestMethod]
    [DataRow(LayoutKind.Main)]
    [DataRow(LayoutKind.Grid)]
    public void AnySplit_FillsTheViewWithoutOverlap(LayoutKind layout)
    {
        foreach (var count in new[] { 1, 2, 3, 4, 5, 8 })
            foreach (var (width, height) in new[] { (1300d, 800d), (2500, 1400), (560, 340), (200, 100) })
                foreach (var ratio in new[] { double.NaN, 0, 0.1, 0.37, 0.5, 0.8, 1 })
                {
                    var name = $"{count} pages, {width}x{height}, {ratio}";
                    var before = Slots(layout, count, DeckSplit.Even, width, height);
                    var slots = Slots(layout, count, new DeckSplit(ratio, 1 - ratio), width, height);
                    CollectionAssert.AreEqual(before.Select(s => s.Visible).ToList(), slots.Select(s => s.Visible).ToList(), name);
                    var shown = slots.Where(s => s.Visible).ToList();
                    Assert.AreEqual(before.Where(s => s.Visible).Max(s => s.Right), shown.Max(s => s.Right), 0.001, name);
                    foreach (var s in shown)
                    {
                        Assert.IsTrue(s.Width >= 0 && s.Height >= 0 && s.Y >= 0 && s.Bottom <= height + 0.001, name);
                        foreach (var o in shown.Where(o => o != s))
                            Assert.IsTrue(o.X >= s.Right + Gap || s.X >= o.Right + Gap || o.Y >= s.Bottom + Gap || s.Y >= o.Bottom + Gap, name);
                    }
                }
    }

    [TestMethod]
    public void Rows_MoveInMainAndGridButNotAPageAlone()
    {
        var main = Slots(LayoutKind.Main, 4, new DeckSplit(0.25, 0.5)); // large, a pair, one alone or scrolled away
        Assert.AreEqual((0d, Height), (main[0].Y, main[0].Height));
        Assert.AreEqual(198, main[1].Height);
        Assert.AreEqual((198 + Gap, Height), (main[2].Y, main[2].Bottom));

        var grid = Slots(LayoutKind.Grid, 3, new DeckSplit(0.75, 0.6));
        Assert.AreEqual(594, grid[0].Height);
        Assert.AreEqual((0d, Height), (grid[2].Y, grid[2].Height), "alone in its half");
        Assert.IsGreaterThan(grid[2].Width, grid[0].Width);
        Assert.AreEqual(grid[0].Width, grid[1].Width);
    }

    [TestMethod]
    public void Lines_AreFoundOnlyWhereTheyAre()
    {
        var split = new DeckSplit(0.3, 0.4);
        var grid = Slots(LayoutKind.Grid, 4, split);
        Assert.AreEqual(SplitLine.Rows, DeckSplit.LineAt(LayoutKind.Grid, grid, grid[0].X + 100, grid[0].Bottom + 4));
        Assert.AreEqual(SplitLine.Rows, DeckSplit.LineAt(LayoutKind.Grid, grid, grid[2].X + 100, grid[2].Bottom + 4));
        Assert.AreEqual(SplitLine.Grid, DeckSplit.LineAt(LayoutKind.Grid, grid, grid[0].Right + 4, 20));
        Assert.AreEqual(SplitLine.None, DeckSplit.LineAt(LayoutKind.Grid, grid, grid[0].X + 100, 100));

        var main = Slots(LayoutKind.Main, 3, split);
        Assert.AreEqual(SplitLine.Rows, DeckSplit.LineAt(LayoutKind.Main, main, main[1].X + 100, main[1].Bottom + 4));
        Assert.AreEqual(SplitLine.None, DeckSplit.LineAt(LayoutKind.Main, main, main[0].X + 100, main[1].Bottom + 4), "inside the large page");
        Assert.AreEqual(SplitLine.None, DeckSplit.LineAt(LayoutKind.Main, main, main[0].Right + 4, 20), "that line changes the ratio of the layout");

        Assert.AreEqual(SplitLine.None, DeckSplit.LineAt(LayoutKind.Grid, Slots(LayoutKind.Grid, 1, split), 600, 400));
        Assert.AreEqual(SplitLine.None, DeckSplit.LineAt(LayoutKind.Columns, Slots(LayoutKind.Columns, 3, split), 412, 400));
    }

    [TestMethod]
    public void Drag_FollowsTheMouseUpToTheSmallestPage()
    {
        var split = DeckSplit.Even;
        var slots = Slots(LayoutKind.Grid, 4, split);
        DeckSlot[] After(SplitLine line, double dx, double dy) => Slots(LayoutKind.Grid, 4, split.Drag(line, slots, Height, dx, dy));

        foreach (var by in new[] { -150d, -1, 0, 1, 150 })
        {
            Assert.AreEqual(slots[0].Height + by, After(SplitLine.Rows, 999, by)[0].Height, 1);
            Assert.AreEqual(slots[0].Width, After(SplitLine.Rows, 999, by)[0].Width, 1);
            Assert.AreEqual(slots[0].Width + by, After(SplitLine.Grid, by, 999)[0].Width, 1);
        }
        Assert.AreEqual(DeckSplit.MinHeight, After(SplitLine.Rows, 0, -5000)[0].Height, 1);
        Assert.AreEqual(DeckSplit.MinHeight, After(SplitLine.Rows, 0, 5000)[1].Height, 1);
        Assert.AreEqual(DeckColumn.MinWidth, After(SplitLine.Grid, -5000, 0)[0].Width, 1);
        Assert.AreEqual(DeckColumn.MinWidth, After(SplitLine.Grid, 5000, 0)[2].Width, 1);
        Assert.AreSame(split, split.Drag(SplitLine.Rows, Slots(LayoutKind.Grid, 1, split), Height, 0, 50), "no line, no change");
    }

    [TestMethod]
    public Task Split_IsSavedPerWorkspaceAndReloadsNothing() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, [.. Enumerable.Repeat(("a.omnideck.test", "甲", TestApp.A), 4)]);
        var app = await TestApp.StartAsync(folder);
        double[] Heights() => [.. app.Deck.Views.Select(v => v.Height)];
        double[] left;
        try
        {
            var deck = app.Deck;
            foreach (var view in deck.Views) await app.Js(view, "text.value='草稿'");
            deck.SetLayout(LayoutKind.Grid);
            app.Window.UpdateLayout();
            var even = Heights();
            Assert.AreEqual(even[0], even[1], 1);

            deck.SetSplit(new DeckSplit(0.7, 0.6));
            app.Window.UpdateLayout();
            left = Heights();
            Assert.AreEqual(0.7, left[0] / (left[0] + left[1]), 0.01);
            Assert.AreEqual(left[0] + Gap, Canvas.GetTop(deck.Views[1]), 0.01);
            Assert.AreEqual(0.6, deck.Views[0].Width / (deck.Views[0].Width + deck.Views[2].Width), 0.01);

            // Neither the other layouts nor a maximised page touch it.
            deck.ToggleMaximize(deck.Views[1]);
            Assert.AreEqual(even[0] + even[1] + Gap, deck.Views[1].Height, 0.01);
            deck.ToggleMaximize(deck.Views[1]);
            deck.SetLayout(LayoutKind.Columns);
            Assert.AreEqual(Heights()[0], Heights()[1]);
            deck.SetLayout(LayoutKind.Main);
            Assert.AreEqual(left[0], deck.Views[1].Height, "the same line in main");
            deck.SetLayout(LayoutKind.Grid);
            CollectionAssert.AreEqual(left, Heights());

            foreach (var view in deck.Views)
            {
                Assert.AreEqual(1, await app.Loads(view));
                Assert.AreEqual("\"草稿\"", await app.Js(view, "text.value"));
            }
            var other = app.Services.Columns.Workspace(app.Services.Columns.AddWorkspace("另一个"))!;
            Assert.AreEqual((0.5, 0.5), (other.RowRatio, other.GridRatio));
        }
        finally
        {
            await app.CloseAsync();
        }

        app = await TestApp.StartAsync(folder);
        try
        {
            app.Window.UpdateLayout();
            Assert.AreEqual((0.7, 0.6), (app.Deck.Split.Rows, app.Deck.Split.Columns));
            Assert.AreEqual(0.7, Heights()[0] / (Heights()[0] + Heights()[1]), 0.01);
        }
        finally
        {
            await app.CloseAsync();
        }
    });
}
