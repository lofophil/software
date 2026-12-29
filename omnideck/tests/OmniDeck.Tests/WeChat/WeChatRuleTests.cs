using OmniDeck.App.WeChat;
using OmniDeck.Core.WeChat;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.Tests.WeChat;

/// <summary>Widths, the saved place, and what is made of copied text. Without any window.</summary>
[TestClass]
public sealed class WeChatRuleTests
{
    private const double Room = 1300; // for the columns and WeChat together

    [TestMethod]
    public void Width_TheUserDecidesWithinTheLimits()
    {
        var width = new DockWidth(560);
        Assert.AreEqual(560, width.In(Room));
        Assert.AreEqual(WidthLimit.None, width.Choose(700, Room));
        Assert.AreEqual(700, width.In(Room));
        Assert.AreEqual(WidthLimit.Widest, width.Choose(1200, Room));
        Assert.AreEqual(Room - DockWidth.RoomForColumns, width.In(Room));
        Assert.AreEqual(WidthLimit.Narrowest, width.Choose(100, Room));
        Assert.AreEqual(DockWidth.Narrowest, width.In(Room));
    }

    [TestMethod]
    public void Width_NeverLessThanWeChatNeeds()
    {
        var width = new DockWidth(560);
        width.Choose(400, Room);
        width.Refused(486);
        Assert.AreEqual(486, width.In(Room));
        Assert.AreEqual(486, width.In(500), "also when the window is small");
        Assert.AreEqual(WidthLimit.Narrowest, width.Choose(450, Room));
        width.ForgetMinimum(); // the next pull asks again
        Assert.AreEqual(WidthLimit.None, width.Choose(450, Room));
        Assert.AreEqual(450, width.In(Room));
    }

    [TestMethod]
    public void Width_FollowsWeChatAndLeavesLessForTheColumns()
    {
        var width = new DockWidth(560);
        width.Follow(1100);
        Assert.AreEqual(1100, width.In(Room), "more than the user could choose");
        Assert.AreEqual(0, width.Missing(Room));
        Assert.AreEqual(1100 + DockWidth.LeastForColumns - 1000, width.Missing(1000), "the window has to become wider");
        width.Refused(1100);
        width.Follow(760);
        Assert.AreEqual(760, width.In(Room));
        Assert.AreEqual(DockWidth.Narrowest, width.Least, "narrower than the old minimum, so that one is over");
    }

    [TestMethod]
    public void Width_LeavesRoomForASidePanel()
    {
        var width = new DockWidth(800);
        Assert.AreEqual(800, width.In(Room));
        Assert.AreEqual(Room - 308 - DockWidth.RoomForColumns, width.In(Room, panel: 308));
        Assert.AreEqual(800, width.In(Room), "again when the panel is closed");
    }

    // ---- The order of the windows ----

    private const int Docked = 1, Own = 2, FirstDialog = 3, LastDialog = 4, OtherA = 5, OtherB = 6;

    /// <summary>
    /// Every order of the docked window, OmniDeck, up to two dialogs and two other programs, with each of them in use. After a few
    /// steps the windows of OmniDeck and the docked one must lie together, in front only when one of them is in use. It once went on
    /// raising the docked window for ever when a window of another program lay in front without being in use, and then gave up. And a
    /// dialog that had come behind OmniDeck stayed there.
    /// </summary>
    [TestMethod]
    public void Order_IsReachedFromEveryOther()
    {
        var tried = 0;
        foreach (var windows in new int[][] { [Docked, Own], [Docked, Own, OtherA], [Docked, Own, OtherA, OtherB], [Docked, Own, FirstDialog, OtherA], [Docked, Own, FirstDialog, LastDialog, OtherA, OtherB] })
            foreach (var start in Permutations(windows))
                foreach (var isTopmost in new[] { false, true })
                    foreach (var front in new[] { WindowKind.Docked, WindowKind.Own, WindowKind.Other })
                    {
                        // The other program in use lies in front of the rest. If there is none, it is the desktop or the taskbar.
                        if (front == WindowKind.Other && start.Contains(OtherA) && KindOf(start[0]) != WindowKind.Other) continue;
                        var order = new List<int>(start);
                        if (isTopmost) order.Remove(Docked);
                        var rounds = 0;
                        for (; ; rounds++)
                        {
                            var steps = WindowOrder.Next([.. order.Select(w => ((IntPtr)w, KindOf(w)))], front, Docked, Own);
                            if (steps.Count == 0) break;
                            Assert.IsLessThan(6, rounds, $"{string.Join(' ', start)} topmost {isTopmost} front {front}: now {string.Join(' ', order)}");
                            foreach (var (window, behind) in steps)
                            {
                                order.Remove((int)window);
                                order.Insert(behind == IntPtr.Zero ? 0 : order.IndexOf((int)behind) + 1, (int)window);
                            }
                        }
                        var name = $"{string.Join(' ', start)} topmost {isTopmost} front {front} became {string.Join(' ', order)}";
                        Assert.AreEqual(order.IndexOf(Docked) + 1, order.IndexOf(Own), name);
                        var dialogs = order.Where(w => KindOf(w) == WindowKind.Dialog).ToList();
                        Assert.IsTrue(dialogs.TrueForAll(d => order.IndexOf(d) < order.IndexOf(Docked)), name);
                        CollectionAssert.AreEqual(start.Where(w => KindOf(w) == WindowKind.Dialog).ToList(), dialogs, name);
                        if (front == WindowKind.Own) Assert.AreEqual(windows.Length - windows.Count(w => KindOf(w) == WindowKind.Other), order.IndexOf(Own) + 1, name);
                        if (front == WindowKind.Other) Assert.AreEqual(start[0], start.Contains(OtherA) ? order[0] : start[0], name + ": came in front of another program");
                        tried++;
                    }
        Assert.IsGreaterThan(1000, tried);
    }

    private static WindowKind KindOf(int window) => window switch
    {
        Docked => WindowKind.Docked,
        Own => WindowKind.Own,
        FirstDialog or LastDialog => WindowKind.Dialog,
        _ => WindowKind.Other,
    };

    private static IEnumerable<List<int>> Permutations(int[] of) => of.Length == 0
        ? [[]]
        : of.SelectMany(first => Permutations([.. of.Where(w => w != first)]).Select(rest => new List<int>([first, .. rest])));

    // ---- The old place ----

    private static readonly ScreenArea[] Screens = [new(new PixelRect(0, 0, 1920, 1040), true)];

    [TestMethod]
    public void Place_IsKeptAsText()
    {
        var place = new WindowPlace(123456, 42, 638000000000000000, 3, 2, new PixelRect(10, 20, 957, 648), new PixelRect(-7, 0, 1934, 1047), true);
        Assert.AreEqual(place, WindowPlace.Parse(place.ToText()));
        Assert.AreEqual(place, place.On(Screens));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("{")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("""{"Handle":0,"ProcessId":1,"Bounds":{"Width":5,"Height":5}}""")]
    public void Place_DamagedTextIsNoPlace(string? text) => Assert.IsNull(WindowPlace.Parse(text));

    [TestMethod]
    public void Place_OutsideAllScreensComesBackIntoView()
    {
        var place = new WindowPlace(1, 1, 1, 1, 0, new PixelRect(3000, 100, 900, 600), new PixelRect(3000, 100, 900, 600), false).On(Screens);
        Assert.IsTrue(ScreenRule.IsReachable(place.Bounds, Screens));
        Assert.AreEqual(place.Bounds, place.Normal);
        var minimized = new WindowPlace(1, 1, 1, 2, 0, new PixelRect(100, 100, 900, 600), new PixelRect(-32000, -32000, 160, 28), false);
        Assert.AreEqual(minimized, minimized.On(Screens), "a minimised window has a place of its own that is not on any screen");
    }

    [TestMethod]
    [DataRow("看看这个https://mp.weixin.qq.com/s/AbC-1_2，写得不错", "https://mp.weixin.qq.com/s/AbC-1_2", false)]
    [DataRow("  https://example.com/a?b=1&c=2#d \r\n", "https://example.com/a?b=1&c=2#d", true)]
    [DataRow("See https://example.com/a. Then https://example.org/b!", "https://example.com/a|https://example.org/b", false)]
    [DataRow("HTTPS://EXAMPLE.COM/x", "https://example.com/x", true)]
    [DataRow("http://example.com/ 和 ftp://example.com/", "", false)]
    [DataRow("https://user:secret@example.com/", "", false)]
    [DataRow("没有链接", "", false)]
    public void Copied_FindsHttpsLinks(string text, string links, bool isOnlyLink)
    {
        var copied = CopiedText.Of(text)!;
        Assert.AreEqual(links, string.Join('|', copied.Links.Select(l => l.AbsoluteUri)));
        Assert.AreEqual(isOnlyLink, copied.IsOnlyLink);
    }

    [TestMethod]
    public void Copied_TitleIsTheFirstLine()
    {
        Assert.IsNull(CopiedText.Of(null));
        Assert.IsNull(CopiedText.Of(" \r\n\0 "));
        Assert.AreEqual("第一行", CopiedText.Of("\r\n 第一行 \r\n第二行")!.Title);
        Assert.AreEqual(new string('长', 60) + "…", CopiedText.Of(new string('长', 80))!.Title);
        Assert.AreEqual(new string('长', 59) + "…", CopiedText.Of(new string('长', 59) + "😀😀")!.Title, "no half of a character");
    }
}
