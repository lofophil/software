using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OmniDeck.App.Settings;
using OmniDeck.App.Trends;
using OmniDeck.Core.Assistant;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Assistant;
using OmniDeck.Tests.Columns;
using OmniDeck.Tests.Settings;
using Place = OmniDeck.Tests.Assistant.AssistantTests.Place;

namespace OmniDeck.Tests.Trends;

/// <summary>The diagrams in the real program. Pages and the AI service are on this computer.</summary>
[TestClass]
public sealed class TrendsTests
{
    private static Task With(Func<Place, TrendsPanel, Task> test) => AssistantTests.With(place =>
    {
        place.App.Window.Assistant.Show();
        place.App.Window.UpdateLayout();
        place.Ask.QuestionBox.Text = "明天会下雨吗？";
        return test(place, place.App.Window.Trends.Panel);
    });

    private static AiRequest[] Maps(Place place) => [.. place.Service.Requests.Where(AssistantRuleTests.IsMap)];

    /// <summary>Answers only the request for the diagrams differently.</summary>
    private static void AnswerMap(Place place, Func<(int, string, string?)> answer) =>
        place.Service.Answer = r => AssistantRuleTests.IsMap(r) ? answer() : AssistantTests.Answer(r);

    private static Task Finished(TrendsPanel panel) => Ui.Until(() => !panel.IsWorking, "diagrams");

    private static async Task Summarized(Place place, TrendsPanel panel)
    {
        await place.Ask.SummarizeAsync();
        await Finished(panel);
    }

    private static void Open(Place place)
    {
        place.App.Window.Trends.Show();
        place.App.Window.UpdateLayout();
    }

    private static async Task Picture(Place place, string name)
    {
        if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is null) return;
        await Task.Delay(500);
        Shots.Write(Shots.Capture(place.App.Window).Picture, name);
    }

    // ---- From the summary to the diagrams ----

    [TestMethod]
    public Task Summary_LeadsToTheDiagramsByItself() => With(async (place, panel) =>
    {
        var window = place.App.Window;
        Assert.AreEqual(Visibility.Collapsed, place.Ask.TrendsButton.Visibility);
        await Summarized(place, panel);

        var request = Maps(place).Single();
        var text = AssistantRuleTests.Asked(request).Text;
        StringAssert.Contains(text, "[1] X · 主号\nSummary:\n总结：X · 主号\nPage:\n");
        StringAssert.Contains(text, "Posts of x.com");
        StringAssert.Contains(text, "[2] 微博 · 主号\nSummary:\n总结：微博 · 主号\nPage:\n");
        Assert.AreEqual("model-openai", (string)JsonNode.Parse(request.Body)!["model"]!, "the same company as the summary");
        Assert.HasCount(3, place.Requests, "the summaries are asked for as before");
        CollectionAssert.AreEqual(new[] { "综合结论", "X · 主号", "微博 · 主号" }, place.Ask.Answers.Select(a => a.Title).ToArray());

        Assert.IsTrue(window.Assistant.IsOpen && !window.Trends.IsOpen, "the answer that is being read stays");
        Ui.Click(place.Ask.TrendsButton);
        window.UpdateLayout();
        Assert.IsTrue(!window.Assistant.IsOpen && window.Trends.IsOpen);
        Assert.AreEqual("明天会下雨吗？", panel.QuestionText.Text);
        StringAssert.Matches(panel.BasisText.Text, new(@"^依据 2 个栏目：X · 主号、微博 · 主号。读取时间 \d{4}-\d\d-\d\d \d\d:\d\d。$"));
        Assert.IsFalse(panel.StatusText.IsVisible || panel.RetryButton.IsVisible || panel.StopButton.IsVisible || panel.EmptyText.IsVisible);
        CollectionAssert.AreEqual(new[]
        {
            ("2026-12", "降雨比往年多", "X"), ("2026-12-25", "暴雨预警发布", "X、微博"), ("2026-12-26", "学校停课", "微博"),
            ("2026-12-26 09:30", "部分航班取消", "X"), ("时间不明", "演唱会可能延期", "微博"),
        }, panel.Rows.Select(r => (r.Time, r.Title, r.From)).ToArray());
        Assert.IsFalse(File.Exists(place.App.Services.Log.CurrentFile), "nothing went wrong, and nothing is written down");
        await Picture(place, "trends-time");
    });

    [TestMethod]
    public Task Chart_BarsNameTheirNumbersAndLeadToTheEvent() => With(async (place, panel) =>
    {
        await Summarized(place, panel);
        Open(place);
        var bars = panel.Chart.Buttons.ToList();
        CollectionAssert.AreEqual(new[] { "12-25：共 2 次（X 1、微博 1）", "12-26：共 2 次（X 1、微博 1）" }, bars.Select(System.Windows.Automation.AutomationProperties.GetName).ToArray());
        var texts = Ui.Find<TextBlock>(panel.Chart).Select(t => t.Text).ToList();
        Assert.Contains(t => t.StartsWith("2026-12-25 至 2026-12-26，每根柱子是一天。"), texts);
        Assert.Contains("另有 1 个事件的时间不够具体，没有画在柱状图中，列在下面。", texts);
        Assert.Contains("另有 1 个事件没有写明时间，排在最后。", texts);

        place.App.Window.Height = 480;
        place.App.Window.UpdateLayout();
        await Ui.Until(() => panel.TimePage.ScrollableHeight > 100, "small window");
        Ui.Click(bars[1]);
        place.App.Window.UpdateLayout();
        Assert.IsGreaterThan(50, panel.TimePage.VerticalOffset);
    });

    [TestMethod]
    public Task Network_ChosenNodeShowsItsLinksAndPlatforms() => With(async (place, panel) =>
    {
        await Summarized(place, panel);
        Open(place);
        panel.NetworkTab.IsChecked = true;
        place.App.Window.UpdateLayout();
        var network = panel.Network;
        await Ui.Until(() => network.Drawing.Boxes.Count == 9, "places");
        for (var a = 0; a < 9; a++)
            for (var b = a + 1; b < 9; b++) Assert.IsFalse(network.Drawing.Boxes[a].IsNear(network.Drawing.Boxes[b]));
        Assert.HasCount(6, network.Lines, "two links between the same nodes share a line");
        Assert.IsTrue(network.Lines.Single(l => l.Tie is { ToFirst: true, ToSecond: true }).Label is Border { Child: TextBlock { Text: "主题" } });
        Assert.IsGreaterThan(network.Lines.Min(l => l.Curve.StrokeThickness) + 1, network.Lines.Max(l => l.Curve.StrokeThickness), "strong ties are wider");
        Assert.IsTrue(network.Lines.All(l => l.Heads.Data is StreamGeometry { Bounds.IsEmpty: false }), "every line has an arrow");
        double Dot(string name) => ((NodeLook)Node(name).DataContext).Radius;
        Assert.IsGreaterThan(Dot("事件：学校停课") + 5, Dot("事件：暴雨预警发布"));
        Assert.IsTrue(network.HintText.IsVisible && !network.Details.IsVisible);
        await Picture(place, "trends-network");

        RadioButton Node(string name) => network.Nodes.Single(n => System.Windows.Automation.AutomationProperties.GetName(n) == name);
        Ui.Click(Node("事件：暴雨预警发布"));
        place.App.Window.UpdateLayout();
        Assert.IsTrue(!network.HintText.IsVisible && network.Details.IsVisible);
        Assert.AreEqual(("暴雨预警发布", "事件 · 2026-12-25 · X、微博 · 影响力 9", "气象台发布暴雨橙色预警。"), (network.NameText.Text, network.KindText.Text, network.DetailText.Text));
        CollectionAssert.AreEqual(new[]
        {
            "气象台 → 发布 → 暴雨预警发布（X、微博）", "暴雨预警发布 → 导致 → 部分航班取消（X）", "暴雨预警发布 → 导致 → 学校停课（微博）",
            "暴雨 → 主题 → 暴雨预警发布（X、微博）", "暴雨预警发布 → 暴雨（X）",
        }, network.Relations.Items.Cast<string>().ToArray());
        CollectionAssert.AreEquivalent(new[] { "机构：气象台", "事件：部分航班取消", "事件：学校停课", "话题：暴雨" },
            network.Nodes.Where(n => Equals(n.Tag, "near")).Select(System.Windows.Automation.AutomationProperties.GetName).ToArray());
        CollectionAssert.AreEquivalent(new[] { "事件：演唱会可能延期", "人物：歌手甲", "地点：机场", "事件：降雨比往年多" },
            network.Nodes.Where(n => Equals(n.Tag, "far")).Select(System.Windows.Automation.AutomationProperties.GetName).ToArray());
        Assert.IsTrue(network.Lines.All(l => (l.Curve.Opacity == 1) == (network.Nodes[l.First].IsChecked == true || network.Nodes[l.Second].IsChecked == true)));
        await Picture(place, "trends-network-chosen");

        Ui.Click(Node("事件：演唱会可能延期"));
        Assert.AreEqual("事件 · 时间不明 · 微博 · 影响力 2", network.KindText.Text);
        Assert.IsFalse(network.DetailText.IsVisible);
        Assert.AreEqual("人物：歌手甲", System.Windows.Automation.AutomationProperties.GetName(network.Nodes.Single(n => Equals(n.Tag, "near"))));
        network.ChooseNothing();
        Assert.IsTrue(network.Nodes.All(n => n.Tag is null) && network.HintText.Visibility == Visibility.Visible);
    });

    /// <summary>Three ways to see the same network. The one chosen last comes back after a restart.</summary>
    [TestMethod]
    public Task Network_ShapesShowOrderAndAreRemembered() => With(async (place, panel) =>
    {
        await Summarized(place, panel);
        Open(place);
        panel.NetworkTab.IsChecked = true;
        place.App.Window.UpdateLayout();
        var network = panel.Network;
        Assert.AreEqual(NetworkShape.Flow, network.Shape);
        CollectionAssert.AreEqual(new int?[] { 0, 1, 2, null }, network.Drawing.Plan.Areas.Select(a => a.Index).ToArray());
        Assert.AreEqual(("2026-12", "12-26"), (network.FirstTime.Text, network.LastTime.Text));
        network.Nodes[1].IsChecked = true;

        foreach (var (button, shape) in new[] { (network.RingsButton, NetworkShape.Rings), (network.GroupsButton, NetworkShape.Groups), (network.FlowButton, NetworkShape.Flow), (network.RingsButton, NetworkShape.Rings) })
        {
            var before = network.Drawing.Boxes.ToList();
            button.IsChecked = true;
            place.App.Window.UpdateLayout();
            await Ui.Until(() => !network.Drawing.Boxes.SequenceEqual(before), "other places");
            Assert.AreEqual(shape, network.Shape);
            Assert.IsTrue(network.Nodes[1].IsChecked, "the chosen node stays chosen");
            Assert.AreEqual(shape == NetworkShape.Rings, network.Drawing.Plan.Rings.Count > 0);
            await Picture(place, "trends-shape-" + shape);
        }
        Assert.AreEqual(NetworkShape.Rings, new TrendsPanel(place.App.Window, place.App.Services).Network.Shape);
        place.App.Services.Db.SetSetting("network_shape", "77");
        Assert.AreEqual(NetworkShape.Flow, new TrendsPanel(place.App.Window, place.App.Services).Network.Shape);
    });

    // ---- Windows of their own ----

    [TestMethod]
    public Task Diagrams_OpenInWindowsOfTheirOwn() => With(async (place, panel) =>
    {
        await Summarized(place, panel);
        Open(place);
        place.App.Window.UpdateLayout();
        var name = System.Windows.Automation.AutomationProperties.NameProperty;
        Assert.AreEqual("在单独窗口中打开这张图", panel.DiagramButton.GetValue(name));
        Ui.Click(panel.DiagramButton);
        panel.NetworkTab.IsChecked = true;
        Assert.IsFalse(panel.IsOutNote.IsVisible, "the network is still here");
        Ui.Click(panel.DiagramButton);
        var (time, network) = (panel.OwnWindow(network: false)!, panel.OwnWindow(network: true)!);
        Assert.AreEqual(("时间趋势", "网络结构"), (time.Title, network.Title));
        place.App.Window.UpdateLayout();
        Assert.IsTrue(time.IsVisible && network.IsVisible && panel.IsOutNote.IsVisible && panel.Chart.IsVisible && panel.Network.IsVisible);
        Assert.AreEqual(("放回主窗口", time, network), (panel.DiagramButton.GetValue(name), Window.GetWindow(panel.Chart), Window.GetWindow(panel.Network)));
        Assert.Contains("明天会下雨吗？", Ui.Find<TextBlock>(network).Select(t => t.Text).ToList());

        // Both grow with their windows.
        double Tallest() => panel.Chart.Buttons.Max(b => b.ActualHeight);
        (time.Width, time.Height, network.Width, network.Height) = (700, 460, 700, 460);
        await Ui.Until(() => Math.Abs(network.ActualHeight - 460) < 2 && Math.Abs(time.ActualHeight - 460) < 2, "small windows");
        await Task.Delay(200);
        var (low, small) = (Tallest(), panel.Network.Zoom);
        (time.Width, time.Height, network.Width, network.Height) = (1150, 880, 1150, 880);
        await Ui.Until(() => Tallest() > low * 1.5 && panel.Network.Zoom > small * 1.2, "larger diagrams");
        if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is not null)
        {
            await Task.Delay(400);
            Shots.Write(Shots.Capture(time).Picture, "own-time");
            Shots.Write(Shots.Capture(network).Picture, "own-network");
        }

        // A new question: the old diagrams go away there too, and the new ones appear.
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        var second = panel.MakeAsync(place.Panel.Connection!.Provider, new Findings("第二个", DateTime.Now, [new Finding("x", "X · 主号", "总结", "正文")], []));
        Assert.IsFalse(panel.Chart.IsVisible || panel.Network.IsVisible);
        Assert.Contains("第二个", Ui.Find<TextBlock>(network).Select(t => t.Text).ToList());
        Assert.Contains(t => t.IsVisible && t.Text.StartsWith("正在整理事件"), Ui.Find<TextBlock>(network).ToList());
        gate.SetResult();
        await second;
        Assert.IsTrue(panel.Chart.IsVisible && panel.Network.IsVisible);

        panel.Network.Nodes[0].IsChecked = true;
        place.App.Window.UpdateLayout();
        Ui.Click(panel.PutBackButton);
        time.Close(); // like the user, with the cross
        place.App.Window.UpdateLayout();
        Assert.IsNull(panel.OwnWindow(network: true) ?? panel.OwnWindow(network: false));
        Assert.IsTrue(panel.Network.IsVisible && !panel.IsOutNote.IsVisible && panel.Network.Nodes[0].IsChecked == true);
        Assert.AreEqual(place.App.Window, Window.GetWindow(panel.Network));
        panel.TimeTab.IsChecked = true;
        place.App.Window.UpdateLayout();
        Assert.IsTrue(panel.Chart.IsVisible && !panel.Network.IsVisible);
        Ui.Click(panel.DiagramButton); // and once more; it is closed together with the main window
        Assert.IsTrue(panel.OwnWindow(network: false)!.IsVisible);
    });

    /// <summary>The most a service can give, in a small window: everything can be reached, and the window does not stand still.</summary>
    [TestMethod]
    public Task Network_TheLargestOneCanBeScrolledAndZoomed() => With(async (place, panel) =>
    {
        JsonObject Entry(int i, string id, string text) => new() { ["id"] = id + i, [text] = $"编号 {i} 的一个比较长的名称，会占两行", ["time"] = $"2026-12-{i % 27 + 1:00}", ["sources"] = new JsonArray(i % 2 + 1) };
        var answer = new JsonObject
        {
            ["events"] = new JsonArray([.. Enumerable.Range(0, 30).Select(i => Entry(i, "e", "title"))]),
            ["things"] = new JsonArray([.. Enumerable.Range(0, 30).Select(i => Entry(i, "t", "name"))]),
            ["links"] = new JsonArray([.. Enumerable.Range(0, 60).Select(i => new JsonObject { ["from"] = $"t{i % 30}", ["to"] = $"e{i * 7 % 30}", ["label"] = $"关系 {i}", ["sources"] = new JsonArray(1) })]),
        }.ToJsonString();
        AnswerMap(place, () => AssistantRuleTests.Reply(answer));
        await Summarized(place, panel);
        Open(place);
        await Picture(place, "trends-time-full");
        panel.NetworkTab.IsChecked = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        place.App.Window.UpdateLayout();
        Assert.IsLessThan(2000, clock.ElapsedMilliseconds);
        var network = panel.Network;
        await Ui.Until(() => network.Drawing.Boxes.Count == 60 && network.Zoom < 1, "fitted diagram");
        await Task.Delay(200);
        Assert.IsTrue(network.Scroll.ScrollableWidth < 1 && network.Scroll.ScrollableHeight < 1, "the whole network is in sight");
        await Picture(place, "trends-network-full");
        var fitted = network.Zoom;
        Ui.Click(network.LargerButton);
        place.App.Window.UpdateLayout();
        Assert.AreEqual(fitted + 0.1, network.Zoom, 0.011);
        Assert.IsGreaterThan(0, network.Scroll.ScrollableWidth + network.Scroll.ScrollableHeight);
        while (network.SmallerButton.IsEnabled) Ui.Click(network.SmallerButton);
        Assert.AreEqual(0.2, network.Zoom, 0.001);
        Ui.Click(network.FitButton);
        Assert.AreEqual(fitted, network.Zoom, 0.011);

        // Choosing a node at the edge does not lead away from it, although the text below makes the diagram smaller.
        network.Scroll.ScrollToHome();
        network.Scroll.ScrollToLeftEnd();
        place.App.Window.UpdateLayout();
        var corner = Enumerable.Range(0, 60).MinBy(i => network.Drawing.Boxes[i].X + network.Drawing.Boxes[i].Y);
        var before = network.Scroll.ActualHeight;
        Ui.Click(network.Nodes[corner]);
        await Ui.Until(() => network.Scroll.ActualHeight < before, "text below the diagram");
        await Task.Delay(200);
        var seen = network.Nodes[corner].TransformToAncestor(network.Scroll).TransformBounds(new Rect(network.Nodes[corner].RenderSize));
        Assert.IsTrue(new Rect(network.Scroll.RenderSize).Contains(seen), $"{seen} in {network.Scroll.RenderSize}");
        Assert.AreEqual(fitted, network.Zoom, 0.011);

        (place.App.Window.Width, place.App.Window.Height) = (place.App.Window.MinWidth, place.App.Window.MinHeight);
        await Ui.Until(() => Math.Abs(place.App.Window.ActualWidth - place.App.Window.MinWidth) < 2, "small window");
        place.App.Window.UpdateLayout();
        Assert.IsGreaterThan(40, network.Scroll.ViewportHeight, "some of the diagram stays visible");
        await Picture(place, "trends-network-small");
        panel.TimeTab.IsChecked = true;
        place.App.Window.UpdateLayout();
        Assert.IsGreaterThan(40, panel.TimePage.ViewportHeight);
        await Picture(place, "trends-time-small");
    });

    // ---- Large networks in small places ----

    /// <summary>Events and things that belong to three stories, with times as different as real ones.</summary>
    private static string Stories(int events, int things, int platforms = 2)
    {
        static string Time(int i) => (i % 6) switch { 0 => "2026", 1 => "2026-03", _ => $"2026-{i * 5 % 12 + 1:00}-{i * 7 % 27 + 1:00}" };
        JsonObject Entry(int i, string id, string text) => new() { ["id"] = id + i, [text] = $"编号 {i} 的一个比较长的名称", ["time"] = Time(i), ["sources"] = new JsonArray(i % platforms + 1) };
        JsonObject Link(string from, string to) => new() { ["from"] = from, ["to"] = to, ["label"] = "相关", ["sources"] = new JsonArray(1) };
        return new JsonObject
        {
            ["events"] = new JsonArray([.. Enumerable.Range(0, events).Select(i => Entry(i, "e", "title"))]),
            ["things"] = new JsonArray([.. Enumerable.Range(0, things).Select(i => Entry(i, "t", "name"))]),
            ["links"] = new JsonArray([.. Enumerable.Range(3, events - 3).Select(i => Link($"e{i % 3}", $"e{i}")), .. Enumerable.Range(0, things).Select(i => Link($"t{i}", $"e{i % 3}"))]),
        }.ToJsonString();
    }

    private static async Task<NetworkView> Large(Place place, TrendsPanel panel, int events, int things, NetworkShape shape)
    {
        AnswerMap(place, () => AssistantRuleTests.Reply(Stories(events, things)));
        await Summarized(place, panel);
        Open(place);
        panel.NetworkTab.IsChecked = true;
        panel.Network.Shape = shape;
        place.App.Window.UpdateLayout();
        await Settled(panel.Network, events + things);
        return panel.Network;
    }

    private static async Task Settled(NetworkView network, int nodes)
    {
        await Ui.Until(() => network.Drawing.Boxes.Count == nodes, "places");
        await Task.Delay(400);
        Assert.IsTrue(network.Scroll.ScrollableWidth < 1 && network.Scroll.ScrollableHeight < 1, $"the whole network is in sight ({network.Zoom:P0})");
    }

    private static Rect In(FrameworkElement element, Visual parent) => element.TransformToAncestor(parent).TransformBounds(new Rect(element.RenderSize));

    /// <summary>What is shown of the names can be read and covers neither another name nor a dot.</summary>
    private static int ReadableNames(NetworkView network)
    {
        if (network.Zoom >= NetworkPanel.SmallestReadable)
        {
            Assert.IsFalse(network.Drawing.Names.Any(n => n.IsVisible), "the nodes show their own words");
            return network.Nodes.Count;
        }
        var shown = Enumerable.Range(0, network.Nodes.Count).Where(i => network.Drawing.Names[i].IsVisible).ToList();
        // Everything stands on whole pixels of the screen, and at a small scale one of them is several units of the drawing.
        var pixel = 1 / network.Zoom;
        var places = shown.Select(i => Rect.Inflate(In(network.Drawing.Names[i], network.Drawing), -pixel, -pixel)).ToList();
        var dots = network.Nodes.Select((n, i) => (Radius: ((NodeLook)n.DataContext).Radius, Box: network.Drawing.Boxes[i])).Select(n => new Rect(n.Box.Center.X - n.Radius, n.Box.Y, 2 * n.Radius, 2 * n.Radius)).ToList();
        // One name is shown in any case: that of the chosen node, or else of the most influential one.
        var first = network.Nodes.ToList().FindIndex(n => n.IsChecked == true) is >= 0 and var chosen ? chosen : Enumerable.Range(0, dots.Count).MaxBy(i => dots[i].Width);
        Assert.Contains(first, shown);
        for (var a = 0; a < places.Count; a++)
        {
            Assert.AreEqual(NetworkPanel.ReadableFont, ((TextBlock)network.Drawing.Names[shown[a]].Child).FontSize * network.Zoom, 0.2, "on screen");
            Assert.IsTrue(new Rect(network.Drawing.RenderSize).Contains(places[a]), $"{places[a]} stands out");
            for (var b = a + 1; b < places.Count; b++) Assert.IsFalse(places[a].IntersectsWith(places[b]), $"names {shown[a]} and {shown[b]}");
            if (shown[a] != first) Assert.IsFalse(dots.Exists(places[a].IntersectsWith), $"{network.Shape} {network.Zoom:P0}: name {shown[a]} at {places[a]} covers a dot at {dots.Find(places[a].IntersectsWith)}, focus {network.Nodes[shown[a]].IsKeyboardFocused}");
        }
        return shown.Count;
    }

    [TestMethod]
    [DataRow(13, 13)]
    [DataRow(30, 30)]
    public Task Groups_ShowReadableNames(int events, int things) => With(async (place, panel) =>
    {
        (place.App.Window.Width, place.App.Window.Height) = (1400, 860);
        var network = await Large(place, panel, events, things, NetworkShape.Groups);
        Assert.HasCount(3, network.Drawing.Plan.Areas);
        await Picture(place, $"large-groups-{events + things}");
        Assert.IsGreaterThanOrEqualTo(8, ReadableNames(network), "names");
        if (network.Zoom < NetworkPanel.SmallestReadable)
        {
            // The hubs of the three stories come first, and the node the user has chosen always has its name.
            for (var hub = 0; hub < 3; hub++) Assert.IsTrue(network.Drawing.Names[hub].IsVisible, $"hub {hub}");
            var silent = Enumerable.Range(0, network.Nodes.Count).FirstOrDefault(i => !network.Drawing.Names[i].IsVisible, 5);
            Ui.Click(network.Nodes[silent]);
            place.App.Window.UpdateLayout();
            await Task.Delay(300);
            Assert.IsTrue(network.Drawing.Names[silent].IsVisible, "chosen");
            ReadableNames(network);
            await Picture(place, $"large-groups-{events + things}-chosen");
            network.ChooseNothing();
        }

        // Large on a screen of its own the groups stand side by side.
        Ui.Click(panel.DiagramButton);
        var own = panel.OwnWindow(network: true)!;
        own.WindowState = WindowState.Maximized;
        await Ui.Until(() => own.ActualWidth > 1100, "maximised");
        Ui.Click(network.FitButton);
        await Settled(network, events + things);
        Assert.IsGreaterThan(1, network.Drawing.Plan.Areas.Select(a => Math.Round(a.Box.X)).Distinct().Count(), "not only above each other");
        ReadableNames(network);
        if (Environment.GetEnvironmentVariable("OMNIDECK_SHOTS") is not null) Shots.Write(Shots.Capture(own).Picture, $"large-groups-{events + things}-maximised");
    });

    [TestMethod]
    public Task Flow_HeadingsAreNeverCutOff() => With(async (place, panel) =>
    {
        (place.App.Window.Width, place.App.Window.Height) = (1400, 860);
        var network = await Large(place, panel, 30, 30, NetworkShape.Flow);
        Assert.Contains(h => h.Words.Text.Contains('\n'), network.Drawing.Headings, "several times in one column stand on two lines");
        await Picture(place, "large-flow-fitted");
        Whole();
        while (network.Zoom < 1.5) Ui.Click(network.LargerButton);
        await Task.Delay(300);
        Whole();
        await Picture(place, "large-flow-150");
        while (network.Zoom > 0.75) Ui.Click(network.SmallerButton);
        await Task.Delay(300);
        Whole();

        void Whole()
        {
            place.App.Window.UpdateLayout();
            foreach (var (index, words) in network.Drawing.Headings)
            {
                var free = new TextBlock { Text = words.Text, FontSize = words.FontSize, FontFamily = words.FontFamily, FontWeight = words.FontWeight };
                free.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var area = network.Drawing.Plan.Areas.Single(a => a.Index == index).Box;
                var where = $"{words.Text} at {network.Zoom:P0}";
                Assert.IsLessThanOrEqualTo(area.Width + 0.5, free.DesiredSize.Width, where);
                Assert.IsGreaterThanOrEqualTo(free.DesiredSize.Height - 0.5, words.ActualHeight, where);
                Assert.IsLessThanOrEqualTo(network.Drawing.Boxes.Min(b => b.Y), words.TranslatePoint(new Point(0, words.ActualHeight), network.Drawing).Y, where + " covers no node");
                Assert.IsGreaterThan(8.5, words.FontSize * network.Zoom, where + " can be read");
            }
        }
    });

    /// <summary>The panel as narrow as it gets, with 60 nodes and a column that could not be read.</summary>
    [TestMethod]
    [DataRow("zh-CN", "没有读到 1 个栏目")]
    [DataRow("en-US", "1")]
    public Task NarrowestPanel_ShowsEverythingThatMatters(string language, string missing) => With(async (place, panel) =>
    {
        (place.App.Window.Width, place.App.Window.Height) = (1400, 860);
        place.Service.Answer = r => AssistantRuleTests.IsMap(r) ? AssistantRuleTests.Reply(Stories(30, 30, platforms: 1))
            : AssistantRuleTests.Asked(r).Instructions.Contains("X · 主号") ? (429, "", null) : AssistantTests.Answer(r);
        await Summarized(place, panel);
        Preferences.Of(place.App.Services).SetLanguage(language);
        try
        {
            Open(place);
            SidePanelTests.Pull(place.App.Window.Trends, -600);
            place.App.Window.UpdateLayout();
            Assert.AreEqual(300, panel.ActualWidth, 1);
            Assert.IsTrue(panel.MissingText.IsVisible && In(panel.MissingText, panel).Bottom <= panel.ActualHeight);
            StringAssert.Contains(panel.MissingText.Text, missing);
            panel.NetworkTab.IsChecked = true;
            var network = panel.Network;
            foreach (var shape in new[] { NetworkShape.Flow, NetworkShape.Rings, NetworkShape.Groups })
            {
                network.Shape = shape;
                place.App.Window.UpdateLayout();
                await Settled(network, 60);
                ReadableNames(network);
                await Picture(place, $"narrow-{language}-{shape}");
            }
            foreach (var button in new[] { network.FlowButton, network.RingsButton, network.GroupsButton })
            {
                Assert.IsLessThanOrEqualTo(network.ActualWidth, In(button, network).Right, $"{button.Content}");
                Assert.IsGreaterThanOrEqualTo(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right - 0.5, button.ActualWidth, $"{button.Content} is cut off");
            }
            foreach (var time in new[] { network.FirstTime, network.LastTime })
            {
                var free = new TextBlock { Text = time.Text, FontSize = time.FontSize, FontFamily = time.FontFamily };
                free.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.IsTrue(time.IsVisible && time.Text.Length >= 4);
                Assert.IsGreaterThanOrEqualTo(free.DesiredSize.Width - 0.5, time.ActualWidth, time.Text);
                Assert.IsLessThanOrEqualTo(network.ActualWidth, In(time, network).Right, time.Text);
            }
        }
        finally
        {
            Preferences.Of(place.App.Services).SetLanguage("zh-CN");
        }
    });

    // ---- When something is missing or fails ----

    [TestMethod]
    public Task UnreadColumns_AreNamedAndTheOthersDrawn() => With(async (place, panel) =>
    {
        place.Service.Answer = r => !AssistantRuleTests.IsMap(r) && AssistantRuleTests.Asked(r).Instructions.Contains("X · 主号") ? (429, "", null) : AssistantTests.Answer(r);
        await Summarized(place, panel);
        Open(place);
        StringAssert.Contains(panel.BasisText.Text, "依据 1 个栏目：微博 · 主号。");
        Assert.AreEqual((true, "没有读到 1 个栏目：X · 主号。"), (panel.MissingText.IsVisible, panel.MissingText.Text));
        Assert.IsTrue(panel.Rows.All(r => r.From == "微博"));
        Assert.DoesNotContain("X · 主号", AssistantRuleTests.Asked(Maps(place).Single()).Text);
    });

    [TestMethod]
    public Task NothingSummarized_AsksForNoDiagramsAndKeepsTheOldOnes() => With(async (place, panel) =>
    {
        await Summarized(place, panel);
        place.Service.Answer = _ => (500, "", null);
        place.Ask.QuestionBox.Text = "另一个问题";
        await Summarized(place, panel);
        Assert.HasCount(1, Maps(place));
        Assert.AreEqual(("明天会下雨吗？", 5), (panel.QuestionText.Text, panel.Rows.Count));
        Assert.AreEqual(Visibility.Collapsed, place.Ask.TrendsButton.Visibility);
    });

    [TestMethod]
    public Task Failure_IsExplainedAndCanBeRepeated() => With(async (place, panel) =>
    {
        AnswerMap(place, () => (503, """{"error":{"message":"busy now"}}""", null));
        await Summarized(place, panel);
        Open(place);
        Assert.AreEqual("对方的服务出错或太忙，请稍后再试。（错误 503）\r\n对方的说明：busy now", panel.StatusText.Text);
        Assert.IsFalse(panel.Diagrams.IsVisible);
        Assert.IsTrue(place.Ask.Answers.All(a => a.HasText), "the summaries are not touched");

        AnswerMap(place, () => AssistantRuleTests.Reply("暴雨预警发布，但不是约定的格式"));
        Ui.Click(panel.RetryButton);
        await Finished(panel);
        Assert.StartsWith("AI 没有按要求的格式回答", panel.StatusText.Text);
        AnswerMap(place, () => AssistantRuleTests.Reply("""{"events":[],"things":[],"links":[]}"""));
        Ui.Click(panel.RetryButton);
        await Finished(panel);
        Assert.AreEqual("这次读到的内容中没有整理出具体的新闻或事件。", panel.StatusText.Text);
        AnswerMap(place, () => AssistantRuleTests.Reply(TrendRuleTests.Map, "length"));
        Ui.Click(panel.RetryButton);
        await Finished(panel);
        place.App.Window.UpdateLayout();
        Assert.StartsWith("AI 的回答被截断了", panel.StatusText.Text);
        Assert.IsTrue(panel.Diagrams.IsVisible && panel.RetryButton.IsVisible);
        AnswerMap(place, () => AssistantRuleTests.Reply(TrendRuleTests.Map));
        Ui.Click(panel.RetryButton);
        await Finished(panel);
        Assert.IsFalse(panel.StatusText.IsVisible || panel.RetryButton.IsVisible);
        Assert.HasCount(5, panel.Rows);
        Assert.HasCount(3, place.Requests, "pages are not read and summarised again");
        Assert.AreEqual(1, Maps(place).Select(r => r.Body).Distinct().Count());

        var log = File.ReadAllText(place.App.Services.Log.CurrentFile);
        StringAssert.Contains(log, "trends-failed");
        StringAssert.Contains(log, "trends-not-understood");
        foreach (var secret in new[] { "busy now", "暴雨", "下雨", "x.com", FakeAiService.Key }) Assert.DoesNotContain(secret, log);
    });

    [TestMethod]
    public Task RemovedKey_SendsNothing() => With(async (place, panel) =>
    {
        AnswerMap(place, () => (503, "", null));
        await Summarized(place, panel);
        var settings = AiAccess.Of(place.App.Services).Settings;
        AssistantTests.SetUp(place.App.Services, place.Service, "deepseek");
        settings.RemoveKey(AiProviders.Find("openai")!);
        Open(place);
        Ui.Click(panel.RetryButton);
        await Finished(panel);
        Assert.AreEqual("还没有可用的 AI 接口，请先设置密钥和模型。", panel.StatusText.Text);
        Assert.HasCount(1, Maps(place), "not sent to another company");
    });

    // ---- Stopping ----

    [TestMethod]
    public Task Stop_EndsTheRequestAndLeavesTheSummary() => With(async (place, panel) =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Answer = r =>
        {
            if (AssistantRuleTests.Asked(r).Instructions.StartsWith("You compare")) place.Service.Gate = gate.Task; // from the next request on
            return AssistantTests.Answer(r);
        };
        await place.Ask.SummarizeAsync();
        await Ui.Until(() => Maps(place).Length == 1, "request for the diagrams");
        Open(place);
        Assert.StartsWith("正在整理事件和关系", panel.StatusText.Text);
        Assert.IsTrue(panel.StopButton.IsVisible && !panel.RetryButton.IsVisible && !panel.AskButton.IsVisible);
        Ui.Click(panel.StopButton);
        await Finished(panel);
        Assert.AreEqual("已停止。", panel.StatusText.Text);
        Assert.IsTrue(panel.RetryButton.IsVisible && !panel.StopButton.IsVisible);
        Assert.IsTrue(place.Ask.Answers.All(a => a.HasText));
        gate.SetResult();
        Ui.Click(panel.RetryButton);
        await Finished(panel);
        Assert.HasCount(5, panel.Rows);
    });

    [TestMethod]
    public Task StoppedSummary_AsksForNoDiagrams() => With(async (place, panel) =>
    {
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        var run = place.Ask.SummarizeAsync();
        await Ui.Until(() => place.Requests.Length == 2, "requests");
        Ui.Click(place.Ask.StopButton);
        await run;
        gate.SetResult();
        await Task.Delay(300);
        Assert.IsEmpty(Maps(place));
        Open(place);
        Assert.IsTrue(panel.EmptyText.IsVisible && panel.AskButton.IsVisible && !panel.About.IsVisible);
        Ui.Click(panel.AskButton);
        Assert.IsTrue(place.App.Window.Assistant.IsOpen && !place.App.Window.Trends.IsOpen);
    });

    [TestMethod]
    public Task NewQuestion_ReplacesTheOneStillBeingDrawn() => With(async (place, panel) =>
    {
        var connection = place.Panel.Connection!;
        Findings About(string question) => new(question, DateTime.Now, [new Finding("x", "X · 主号", "总结", "正文")], []);
        var gate = new TaskCompletionSource();
        place.Service.Gate = gate.Task;
        var first = panel.MakeAsync(connection.Provider, About("第一个"));
        await Ui.Until(() => Maps(place).Length == 1, "first request");
        var second = panel.MakeAsync(connection.Provider, About("第二个"));
        await first;
        Assert.StartsWith("正在整理", panel.StatusText.Text);
        Assert.IsTrue(panel.IsWorking);
        gate.SetResult();
        await second;
        Assert.AreEqual(("第二个", ""), (panel.QuestionText.Text, panel.StatusText.Text));
        Assert.IsNotEmpty(panel.Rows);
    });

    [TestMethod]
    public Task Closing_WhileDrawingIsQuiet() => With(async (place, panel) =>
    {
        place.Service.Gate = new TaskCompletionSource().Task;
        var run = panel.MakeAsync(place.Panel.Connection!.Provider, new Findings("问题", DateTime.Now, [new Finding("x", "X · 主号", "总结", "正文")], []));
        await Ui.Until(() => Maps(place).Length == 1, "request");
        place.App.Window.Close();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(File.Exists(place.App.Services.Log.CurrentFile));
    });

    // ---- Language and theme ----

    [TestMethod]
    public Task LanguageAndTheme_ChangeTheDiagramsAtOnce() => With(async (place, panel) =>
    {
        await Summarized(place, panel);
        Open(place);
        panel.NetworkTab.IsChecked = true;
        place.App.Window.UpdateLayout();
        Color[] Lines() => [.. panel.Network.Lines.SelectMany(l => ((LinearGradientBrush)l.Curve.Stroke).GradientStops.Select(s => s.Color))];
        var light = Lines();
        Preferences.Of(place.App.Services).SetTheme(AppTheme.Dark);
        Preferences.Of(place.App.Services).SetLanguage("en-US");
        place.App.Window.UpdateLayout();
        CollectionAssert.AreEqual(light, Lines(), "the network is dark in both themes, and its colours mean time");
        Assert.IsGreaterThan(1, light.Distinct().Count());
        Assert.AreEqual("Time unknown", panel.Rows[^1].Time);
        Assert.AreEqual("X, Weibo", panel.Rows[1].From);
        Assert.StartsWith("Based on 2 columns: ", panel.BasisText.Text);
        Assert.AreEqual("12-25: 2 in total (X 1, Weibo 1)", System.Windows.Automation.AutomationProperties.GetName(panel.Chart.Buttons.First()));
        Assert.AreEqual("Place: 机场", System.Windows.Automation.AutomationProperties.GetName(panel.Network.Nodes[6]));
        await Picture(place, "trends-network-dark");
        panel.TimeTab.IsChecked = true;
        await Picture(place, "trends-time-dark");
        place.App.Window.Assistant.Show(); // its list of columns is filled only while it is open
        place.App.Window.UpdateLayout();
        await Summarized(place, panel);
        StringAssert.Contains(AssistantRuleTests.Asked(Maps(place)[^1]).Instructions, "in English");
    });
}
