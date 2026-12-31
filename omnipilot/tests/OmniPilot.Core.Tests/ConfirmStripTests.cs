using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Overlay;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;
using OmniPilot.Core.Tools;

namespace OmniPilot.Core.Tests;

/// <summary>1.1.1 第 7 条：哪些话算同意，哪些算取消，哪些要再问一次。</summary>
public class ConfirmWordTests
{
    private const string Card = "确认删除？\n删除\n文件 报告.docx";

    [Theory]
    [InlineData("确认")] [InlineData("执行")] [InlineData("可以")] [InlineData("好")] [InlineData("好的")] [InlineData("行")] [InlineData("是的")] [InlineData("对")] [InlineData("同意")]
    [InlineData("没问题")] [InlineData("继续")] [InlineData("开始吧")] [InlineData("就这样")] [InlineData("打开吧")] [InlineData("嗯，可以")] [InlineData("那就执行吧。")] [InlineData("请确认")]
    [InlineData("好的，没问题")] [InlineData("嗯嗯好的呀")] [InlineData("删除吧")] [InlineData("确认删除")]
    [InlineData("OK")] [InlineData("okay")] [InlineData("Yes.")] [InlineData("yeah sure")] [InlineData("go ahead")] [InlineData("do it")] [InlineData("Yes, please do it.")] [InlineData("sounds good")] [InlineData("no problem")] [InlineData("um, yes please")] [InlineData("delete it")]
    public void Agrees(string s) => Assert.Equal(ConfirmReply.Yes, ConfirmWords.Classify(s, Card));

    [Theory]
    [InlineData("不")] [InlineData("不要")] [InlineData("不行")] [InlineData("不可以")] [InlineData("先别")] [InlineData("取消")] [InlineData("算了")] [InlineData("不确认")] [InlineData("先别执行")]
    [InlineData("不同意")] [InlineData("嗯，不要")] [InlineData("不好")] [InlineData("别删除")] [InlineData("先不要执行吧")] [InlineData("不是")]
    [InlineData("no")] [InlineData("No, don't do it")] [InlineData("nope")] [InlineData("cancel")] [InlineData("don't")] [InlineData("do not delete it")] [InlineData("never mind")] [InlineData("not now")]
    public void Refuses(string s) => Assert.Equal(ConfirmReply.No, ConfirmWords.Classify(s, Card));

    [Theory]
    [InlineData("可以，不过先备份一下")] [InlineData("确认之后再打开记事本")] [InlineData("改成报告二")] [InlineData("今天天气怎么样")] [InlineData("可以吗")] [InlineData("要不要确认")] [InlineData("行不行")]
    [InlineData("不要取消")] [InlineData("不用确认")] [InlineData("发送吧")] [InlineData("嗯")] [InlineData("那个")] [InlineData("他说可以")] [InlineData("我确认一下这个文件在哪里")] [InlineData("")]
    [InlineData("yes but rename it first")] [InlineData("ok open notepad")] [InlineData("is it ok?")] [InlineData("don't cancel")] [InlineData("what is this")] [InlineData("send it")] [InlineData("um")]
    public void AsksAgain(string s) => Assert.Equal(ConfirmReply.Unclear, ConfirmWords.Classify(s, Card));

    /// <summary>二.1：“I'm good / fine / ok”是婉拒；后面还有别的内容时再问一次。</summary>
    [Theory]
    [InlineData("I'm good")] [InlineData("I'm good, thanks")] [InlineData("I’m fine")] [InlineData("I'm fine, thank you")] [InlineData("I'm ok")] [InlineData("I'm okay thanks")] [InlineData("No, I'm good")]
    [InlineData("I am good")] [InlineData("im fine thanks")] [InlineData("I'm all right")] [InlineData("oh I'm good, thanks a lot")]
    public void PoliteRefusalsAreNotConsent(string s) => Assert.Equal(ConfirmReply.No, ConfirmWords.Classify(s, Card));

    /// <summary>二.1：含有肯定词，但和“先”“再”“我”“了”等合在一起意思变了，或只是随口的话：都再问一次。</summary>
    [Theory]
    [InlineData("对了")] [InlineData("好了")] [InlineData("行了")] [InlineData("好了好了")] [InlineData("先确认")] [InlineData("再确认")] [InlineData("我再确认")] [InlineData("我要")] [InlineData("是我")]
    [InlineData("对了，我再确认")] [InlineData("我先确认一下")] [InlineData("先执行")] [InlineData("再执行")] [InlineData("可以了")] [InlineData("我可以")] [InlineData("我行")] [InlineData("你好")] [InlineData("他同意")]
    [InlineData("要确认")] [InlineData("需要确认")] [InlineData("暂时可以")] [InlineData("还是可以")] [InlineData("这是")] [InlineData("I'm good to wait")] [InlineData("I'm ok with the old one")]
    [InlineData("good one")] [InlineData("right now")] [InlineData("it's fine")] [InlineData("I'm")] [InlineData("I will confirm")]
    public void CasualWordsAskAgain(string s) => Assert.Equal(ConfirmReply.Unclear, ConfirmWords.Classify(s, Card));

    /// <summary>Phil 在 15:35 列出的肯定说法，前后带“嗯”“那就”“请”“吧”，仍然都算同意。</summary>
    [Fact]
    public void EveryListedConsentStillWorks()
    {
        string[] zh = ["确认", "执行", "可以", "好", "好的", "行", "是的", "对", "同意", "没问题", "继续", "开始吧", "就这样", "打开吧"], en = ["OK", "yes", "go ahead", "do it"];
        foreach (var w in zh)
            foreach (var s in new[] { w, "嗯" + w, "嗯，" + w, "那就" + w, "请" + w, w.TrimEnd('吧') + "吧", "嗯，那就" + w })
                Assert.True(ConfirmWords.Classify(s, Card) == ConfirmReply.Yes, s);
        foreach (var w in en) foreach (var s in new[] { w, w + ".", "um, " + w, "please " + w, w + " please" }) Assert.True(ConfirmWords.Classify(s, Card) == ConfirmReply.Yes, s);
        foreach (var s in new[] { "是，我同意", "我同意", "我确认", "删了吧", "删除了吧", "帮我执行", "yes, I agree", "ok thanks" }) Assert.True(ConfirmWords.Classify(s, Card) == ConfirmReply.Yes, s);
    }

    /// <summary>第 17 次编译：整句符合明确的肯定说法才算同意。婉拒、反话、没有说完的话和想起了什么的话，都再问一次。</summary>
    public static TheoryData<string> NotReallyYes() =>
    [
        "Good, thanks", "Fine, thanks", "great, thank you", "Perfect, thanks", "ok great thanks", "yeah, right", "yeah right", "OK, so", "ok so", "right, so", "Okay, and", "ok and", "ok that's it", "that's it", "yes, right, so", "right, thanks", "yeah yeah", "ok ok", "OK then", "that's fine", "OK啦", "well right",
        // 以省略号或逗号结尾：话还没有说完
        "right...", "OK…", "yes, delete it,", "好的……", "可以，", "确认...", "行。。。",
        "good night", "ok wait", "yes but not now", "sure, whatever", "好久不见", "可以考虑", "好的，等一下", "继续说", "确认一下再说",
        "对啦", "行啦", "好啦", "可以啦", "成啦", "对了", "行了", "好了", "可以了", "成了", "确认了", "哦，对", "哦对", "啊对", "啊，对", "哎对", "呃，对", "好好", "好，好", "对对", "好的，那", "好的那", "那是", "那就是", "好的谢谢", "好嘛", "就可以", "就好", "可以的话", "好的话", "都可以", "全部删除", "可以是", "是可以", "好像", "帮我确认", "删除了", "执行了",
    ];

    [Theory]
    [MemberData(nameof(NotReallyYes))]
    public void OnlyWholeClearPhrasesAreConsent(string s) => Assert.Equal(ConfirmReply.Unclear, ConfirmWords.Classify(s, Card));

    /// <summary>实际操作测试用过的和常说的肯定说法，中英文混着说也可以。</summary>
    [Theory]
    [InlineData("嗯可以")] [InlineData("那就执行吧")] [InlineData("嗯，那就这样吧")] [InlineData("可以可以")] [InlineData("好的好的")] [InlineData("确认执行")] [InlineData("可以删除")] [InlineData("好的，删除吧")] [InlineData("帮我删了吧")] [InlineData("把它删掉吧")]
    [InlineData("当然可以")] [InlineData("没错")] [InlineData("是的呀")] [InlineData("好啊")] [InlineData("行，可以")] [InlineData("嗯 好 的")] [InlineData("OK吧")] [InlineData("ok，可以")] [InlineData("好的 OK")] [InlineData("确定要删除")] [InlineData("马上执行")] [InlineData("要")] [InlineData("要删除")]
    [InlineData("yes please")] [InlineData("sure")] [InlineData("okay, go ahead")] [InlineData("Yes, thanks")] [InlineData("yes, great, thanks")] [InlineData("great, do it")] [InlineData("fine, delete it")] [InlineData("just do it")] [InlineData("ok, delete it now")] [InlineData("that's right")] [InlineData("yes it is")] [InlineData("perfect")] [InlineData("right")] [InlineData("of course")]
    public void ClearPhrasesStillWork(string s) => Assert.Equal(ConfirmReply.Yes, ConfirmWords.Classify(s, Card));

    private sealed class View : IConfirmView
    {
        public int Asked;
        public void Show(ConfirmRequest r, DateTimeOffset deadline, Action<ConfirmAnswer, ConfirmBy> answer) { }
        public void Close(string id) { }
        public void Again(string id) => Asked++;
    }

    /// <summary>核对没有执行：真正的闸门和确认中心，只有工具是假的。不明确时确认卡还在，说“取消”才结束。</summary>
    [Theory]
    [InlineData("I'm good, thanks", true)] [InlineData("I'm fine", true)] [InlineData("I'm ok", true)] [InlineData("对了", false)] [InlineData("好了", false)] [InlineData("行了", false)]
    [InlineData("先确认", false)] [InlineData("再确认", false)] [InlineData("我再确认", false)] [InlineData("我要", false)] [InlineData("是我", false)]
    [InlineData("Good, thanks", false)] [InlineData("Fine, thanks", false)] [InlineData("yeah, right", false)] [InlineData("OK, so", false)] [InlineData("right, so", false)] [InlineData("Okay, and", false)] [InlineData("ok that's it", false)]
    [InlineData("对啦", false)] [InlineData("行啦", false)] [InlineData("好啦", false)] [InlineData("哦，对", false)] [InlineData("啊对", false)] [InlineData("哎对", false)] [InlineData("好好", false)] [InlineData("成啦", false)] [InlineData("可以啦", false)] [InlineData("可以了", false)] [InlineData("right...", false)] [InlineData("好的……", false)]
    public async Task NothingRunsWithoutConsent(string said, bool cancels)
    {
        using var b = new Bench();
        int runs = 0;
        b.Core.Tools.Add(new("erase", "", default, Risk.MustConfirm, "test", (_, _, _) => { runs++; return Task.FromResult(ToolResult.Success()); }) { Describe = _ => new("确认删除？", [new("文件", "报告.docx")]) });
        var view = new View();
        var center = new ConfirmCenter(view, b.Core.StopControl, null);
        b.Prompt.Reply = center.AskAsync;
        var call = b.Call("erase", new { });
        Wait.Until(() => center.Waiting, "没有询问");
        VoiceOffer Say(string s) => center.Offer(new(s, DateTimeOffset.Now.AddMilliseconds(50), true, true));
        Assert.Equal(cancels ? VoiceOffer.Answered : VoiceOffer.Unclear, Say(said));
        if (!cancels)
        {
            Assert.True(center.Waiting);
            Assert.Equal(1, view.Asked);
            Assert.False(call.IsCompleted);
            Assert.Equal(VoiceOffer.Answered, Say("取消"));
        }
        Assert.Equal(ResultCode.Denied, (await call).Code);
        Assert.Equal(0, runs);
        // 同一套东西，明确同意时会执行，说明上面确实是因为那句话才没有执行
        var again = b.Call("erase", new { });
        Wait.Until(() => center.Waiting, "没有询问");
        Say("好的，可以");
        Assert.True((await again).Ok);
        Assert.Equal(1, runs);
    }

    /// <summary>本机识别的词表：每一句都是明确的回答，两种语言都有同意和取消。</summary>
    [Fact]
    public void SpokenWordsAreAllAnswers()
    {
        Assert.All(ConfirmWords.Spoken, s => Assert.True(ConfirmWords.IsAnswer(s), s));
        foreach (var s in new[] { "确认", "可以", "好的", "没问题", "就这样", "不要", "取消", "算了", "yes", "go ahead", "do it", "no" }) Assert.Contains(s, ConfirmWords.Spoken, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(4, ConfirmWords.Spoken.GroupBy(s => (char.IsAscii(s[0]), ConfirmWords.Classify(s, null) == ConfirmReply.Yes)).Count());
    }
}

/// <summary>1.1.1 第 6 条：确认提示条的位置、大小和文字。这里不显示窗口。</summary>
public class ConfirmStripTests
{
    private static MonitorArea Area(int x, int y, int w, int h, double scale) => new(new(x, y, w, h), new(x, y, w, h - (int)(48 * scale)), scale, x == 0);

    /// <summary>三块屏幕，每块都用 100%、150% 和 200%。</summary>
    public static TheoryData<int, double> Screens3() { var d = new TheoryData<int, double>(); foreach (var i in new[] { 0, 1, 2 }) foreach (var s in new[] { 1, 1.5, 2 }) d.Add(i, s); return d; }
    private static MonitorArea Screen(int i, double s) => i switch { 0 => Area(0, 0, 2560, 1440, s), 1 => Area(-1920, 200, 1920, 1080, s), _ => Area(2560, -300, 3840, 2160, s) };

    /// <summary>浮标在任何角落、目标窗口在任何位置：不在屏幕中间、不离开屏幕、不挡浮标；有空的角落时不挡目标窗口，一定不挡要点击的位置。</summary>
    [Theory]
    [MemberData(nameof(Screens3))]
    public void StaysOutOfTheWay(int screen, double scale)
    {
        var m = Screen(screen, scale);
        int w = (int)(320 * scale), h = (int)(120 * scale), pw = (int)(150 * scale), ph = (int)(40 * scale), free = 0, all = 0;
        var k = m.Work;
        for (int corner = 0; corner < 4; corner++)
        {
            var pill = FloaterSpot.Corner(m, new(0, 0, pw, ph), corner).Pill(m, pw, ph);
            for (int x = 0; x < 5; x++) for (int y = 0; y < 5; y++) for (int size = 2; size <= 4; size++)
            {
                var target = new PixelRect(k.X + k.Width * x / 5, k.Y + k.Height * y / 5, k.Width / size, k.Height / size).Intersect(k);
                var point = target.Center;
                var r = StripPlace.Choose(m, w, h, null, pill, target, point);
                all++;
                Assert.Equal((w, h), (r.Width, r.Height));
                Assert.Equal(r, k.Intersect(r));
                Assert.True(r.Intersect(StripPlace.Middle(m)).IsEmpty, $"在屏幕中间：{r}");
                Assert.True(r.Intersect(pill).IsEmpty, $"挡住浮标：{r} {pill}");
                Assert.False(r.Contains(point), $"挡住要点击的位置：{r} {point}");
                if (r.Intersect(target).IsEmpty) free++;
                else Assert.Fail($"挡住目标窗口：{r}，目标 {target}，浮标 {pill}");
            }
        }
        Assert.Equal(all, free);
    }

    /// <summary>窗口最大化时没有不挡的位置：仍在角上，让开要点击的地方；用户拖过的位置优先，但挡住目标时换到别处。</summary>
    [Theory]
    [MemberData(nameof(Screens3))]
    public void MaximizedWindowsAndDraggedPlaces(int screen, double scale)
    {
        var m = Screen(screen, scale);
        int w = (int)(320 * scale), h = (int)(120 * scale);
        var pill = FloaterSpot.Corner(m, new(0, 0, (int)(150 * scale), (int)(40 * scale)), 0).Pill(m, (int)(150 * scale), (int)(40 * scale));
        var first = StripPlace.Choose(m, w, h, null, pill, m.Work, m.Work.Center);
        Assert.True(first.Center.X > m.Work.Center.X && first.Center.Y > m.Work.Center.Y, "默认不在右下角：" + first);
        Assert.True(first.Intersect(pill).IsEmpty && !first.Inflate((int)(20 * scale)).Intersect(pill).IsEmpty, $"没有紧贴浮标：{first} {pill}"); // 上面放不下时在旁边
        var moved = StripPlace.Choose(m, w, h, null, pill, m.Work, first.Center);
        Assert.False(moved.Contains(first.Center));
        Assert.True(moved.Intersect(StripPlace.Middle(m)).IsEmpty);

        var saved = new PixelRect(m.Work.X + 40, m.Work.Y + 40, w, h);
        Assert.Equal(saved, StripPlace.Choose(m, w, h, saved, pill, default, null));
        Assert.True(StripPlace.Choose(m, w, h, saved, pill, saved.Inflate(30), null).Intersect(saved.Inflate(30)).IsEmpty);
    }

    [Theory]
    [MemberData(nameof(Screens3))]
    public void TheFloaterMovesAwayFromTheTarget(int screen, double scale)
    {
        var m = Screen(screen, scale);
        int w = (int)(200 * scale), h = (int)(40 * scale);
        var pill = FloaterSpot.Corner(m, new(0, 0, w, h), 0).Pill(m, w, h);
        Assert.Null(StripPlace.Dodge(m, pill, new(m.Work.X, m.Work.Y, m.Work.Width / 3, m.Work.Height / 3)));
        var target = new PixelRect(m.Work.X + m.Work.Width / 2, m.Work.Y, m.Work.Width / 2, m.Work.Height);
        Assert.True(StripPlace.Dodge(m, pill, target)!.Pill(m, w, h).Intersect(target).IsEmpty);
        Assert.Null(StripPlace.Dodge(m, pill, m.Work)); // 最大化时留在原处
    }

    // ---------- 文字 ----------

    private static void OnUi(Action a)
    {
        Exception? failed = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { failed = e; } finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failed is not null) throw new Xunit.Sdk.XunitException(failed.ToString());
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is UIElement { Visibility: not Visibility.Visible }) continue;
            if (c is T t) yield return t;
            foreach (var x in All<T>(c)) yield return x;
        }
    }

    public static TheoryData<string, double> Looks() { var d = new TheoryData<string, double>(); foreach (var l in new[] { "zh", "en" }) foreach (var s in new[] { 1, 1.5, 2 }) d.Add(l, s); return d; }

    /// <summary>普通和危险两种、中英文、100% 到 200% 缩放：大小相同，不超过 320×120，最多两行，文字没有被截掉，对象、收件人和数量都看得到。</summary>
    [Theory]
    [MemberData(nameof(Looks))]
    public void TextFitsAndNamesTheObject(string language, double scale) => OnUi(() =>
    {
        var t = new TextCatalog { Language = language };
        bool zh = language == "zh";
        var cases = new (string Name, bool Danger, ConfirmBrief Brief, string[] Must)[]
        {
            ("delete", true, new(t["core.brief.delete"], "报告.docx"), ["报告.docx"]),
            ("delete-many", true, new(t["core.brief.delete"], "2026 年第四季度销售数据和费用明细汇总表最终版本.xlsx", t.Format("core.brief.items", 12), t.Format("core.brief.window", "示例文件夹")), ["12", ".xlsx"]),
            ("send", true, new(t["core.brief.send"], "“季度报告”", "", t.Format("core.brief.to", "王小明、李小红")), ["季度报告", "王小明、李小红"]),
            ("power", true, new(zh ? "关机" : "Shut down", "", "", zh ? "没有保存的内容可能会丢失" : "Unsaved work may be lost"), [zh ? "关机" : "Shut down"]),
            ("normal", false, new(zh ? "点击" : "Click", "“搜索”", t.Format("core.brief.actions", 3), t.Format("core.brief.window", "测试窗口")), ["搜索", "3"]),
            ("open", false, new(zh ? "打开" : "Open", zh ? "记事本" : "Notepad"), [zh ? "记事本" : "Notepad"]),
            ("screen", false, new(t["core.screen.brief"], "", "", t["core.screen.dangerous"]), [t["core.screen.brief"], t["core.screen.dangerous"]]),
            ("unknown", true, new(t["core.brief.press"], t.Format("core.brief.button", zh ? "删除" : "Delete"), "", t.Format("core.brief.window", "示例邮箱")), [t.Format("core.brief.button", zh ? "删除" : "Delete"), "示例邮箱"]),
        };
        var column = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(120, 130, 140)) };
        foreach (var (name, danger, brief, must) in cases)
        {
            var r = new ConfirmRequest("1", 1, danger, zh ? "确认这个操作？" : "Confirm this action?", zh ? "记事本" : "Notepad", [new(zh ? "对象" : "Target", brief.Object)], "", zh ? "确认" : "Confirm", zh ? "取消" : "Cancel") { Brief = brief };
            var strip = new ConfirmStrip(t, ThemeName.Light, r, DateTimeOffset.Now.AddSeconds(60), (_, _) => { }, _ => { });
            var root = (FrameworkElement)strip.Content;
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            strip.Content = null;
            var host = new Border { Child = root, Width = ConfirmStrip.StripWidth };
            System.Windows.Documents.TextElement.SetFontFamily(host, strip.FontFamily);
            foreach (var again in new[] { false, true })
            {
                if (again) strip.Again();
                host.Measure(new(ConfirmStrip.StripWidth, double.PositiveInfinity));
                host.Arrange(new(host.DesiredSize));
                host.UpdateLayout();
                Assert.InRange(host.DesiredSize.Height, 40, ConfirmStrip.MaxStripHeight);
                Assert.Equal(ConfirmStrip.StripWidth, host.DesiredSize.Width);
                foreach (var x in All<TextBlock>(root))
                {
                    Assert.True(System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(x) is null, $"{name}：“{x.Text}”被裁掉了一部分");
                    var need = new TextBlock { Text = x.Text, FontSize = x.FontSize, FontWeight = x.FontWeight, FontFamily = strip.FontFamily, TextWrapping = TextWrapping.NoWrap };
                    need.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(need.DesiredSize.Width <= x.ActualWidth + 1 && need.DesiredSize.Height <= x.ActualHeight + 1, $"{name}：“{x.Text}”需要 {need.DesiredSize}，只有 {x.RenderSize}");
                }
            }
            var words = All<TextBlock>(root).Select(x => x.Text).ToList();
            var both = string.Join("\n", words);
            Assert.All(must, m => Assert.Contains(m, both));
            foreach (var key in new[] { "core.brief.yes", "core.brief.no", "core.brief.details" }) Assert.Contains(t[key], words);
            Assert.True(both.Contains(t["core.brief.how"]) || both.Contains(t["core.brief.again"]) || both.Contains(t["core.brief.again_short"]), both); // 写明可以说什么
            column.Children.Add(new Border { Child = host, Padding = new(12) });
        }
        if (Environment.GetEnvironmentVariable("OMNIPILOT_SHOTS") is not { Length: > 0 } dir) return;
        column.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        column.Arrange(new(column.DesiredSize));
        column.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)(column.ActualWidth * scale), (int)(column.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(column);
        Directory.CreateDirectory(dir);
        using var file = File.Create(Path.Combine(dir, $"confirm-{language}-{scale * 100:0}.png"));
        new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } }.Save(file);
    });

    /// <summary>二.2：1、2、4、10 个收件人，普通和很长的地址，中英文：在真正的提示条上看得到人数、第一个地址的开头和域名，不换行也不被截掉。</summary>
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(4)] [InlineData(10)]
    public void RecipientsAreCountedOnTheStrip(int count) => OnUi(() =>
    {
        var press = new ActionItem(ActionKind.Click) { Node = 1 };
        var domain = string.Join("-", Enumerable.Repeat("long", 10)) + ".example.com"; // 很长的示例域名，在保留的 example.com 下
        string[] first = ["wang@example.com", "wang.xiaoming.finance.department.shanghai.office@example.com", $"li@{domain}"];
        foreach (var language in new[] { "zh", "en" })
            foreach (var name in first)
                foreach (var gap in new[] { "; ", "，", "\n", " " })
                {
                    var t = new TextCatalog { Language = language };
                    var to = string.Join(gap, Enumerable.Range(1, count - 1).Select(i => $"person{i}@example.com").Prepend(name));
                    var brief = ConfirmBriefs.Danger(t, "send", press, Node("Button", language == "zh" ? "发送" : "Send"), "发送", [], [], [(language == "zh" ? "收件人" : "To", to), (language == "zh" ? "主题" : "Subject", "报告")], "邮件");
                    if (count > 1) Assert.Contains(count.ToString(), brief.Detail);
                    var strip = new ConfirmStrip(t, ThemeName.Light, new("1", 1, true, "", "", [], "", "", "") { Brief = brief }, DateTimeOffset.Now.AddSeconds(60), (_, _) => { }, _ => { });
                    var root = (FrameworkElement)strip.Content;
                    strip.Content = null;
                    var host = new Border { Child = root, Width = ConfirmStrip.StripWidth };
                    System.Windows.Documents.TextElement.SetFontFamily(host, strip.FontFamily);
                    host.Measure(new(ConfirmStrip.StripWidth, double.PositiveInfinity));
                    host.Arrange(new(host.DesiredSize));
                    host.UpdateLayout();
                    Assert.InRange(host.DesiredSize.Height, 40, ConfirmStrip.MaxStripHeight);
                    var line = All<TextBlock>(root).Single(x => x.Text.Contains('@'));
                    if (count > 1) Assert.StartsWith(language == "zh" ? $"收件人 {count} 人：" : $"{count} recipients: ", line.Text);
                    else Assert.StartsWith(language == "zh" ? "收件人：" : "To: ", line.Text);
                    if (count > 1) Assert.Contains(language == "zh" ? " 等" : "etc.", line.Text);
                    Assert.Contains(name[..2], line.Text);
                    Assert.Contains(name.StartsWith("li") ? "@long-" : "@example.com", line.Text);
                    Assert.Contains("ple.com", line.Text); // 域名本身太长时，留它的开头和结尾
                    var need = new TextBlock { Text = line.Text, FontSize = line.FontSize, FontWeight = line.FontWeight, FontFamily = strip.FontFamily, TextWrapping = TextWrapping.NoWrap };
                    need.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(need.DesiredSize.Width <= line.ActualWidth + 1, $"“{line.Text}”需要 {need.DesiredSize.Width}，只有 {line.ActualWidth}");
                }
    });

    /// <summary>几个输入框（收件人、抄送）合在一起数；显示名里的逗号和重复的地址不多算。</summary>
    [Fact]
    public void RecipientsAreCountedOnce()
    {
        Assert.Equal(3, ConfirmBriefs.Recipients(["wang@example.com; li@example.com", "li@example.com, zhao@example.com"]).Count);
        Assert.Single(ConfirmBriefs.Recipients(["Smith, Jr <smith@example.com>"]));
        Assert.Equal(["王小明", "李小红"], ConfirmBriefs.Recipients(["王小明、李小红；"]));
        Assert.Empty(ConfirmBriefs.Recipients(["", " ; "]));
        // “姓, 名”：有分号时逗号不分开
        Assert.Equal(["Smith, John", "Doe, Jane"], ConfirmBriefs.Recipients(["Smith, John; Doe, Jane"]));
        Assert.Equal(["Smith, John", "Doe, Jane", "王小明"], ConfirmBriefs.Recipients(["Smith, John；Doe, Jane;\r\n王小明"]));
        Assert.Equal(2, ConfirmBriefs.Recipients(["Smith, John <john@example.com>; Doe, Jane <jane@example.com>"]).Count);
        // 一段里有几个地址，一定不是一个人，人数不能写少
        Assert.Equal(3, ConfirmBriefs.Recipients(["wang@example.com, li@example.com; zhao@example.com"]).Count);
        foreach (var (language, says) in new[] { ("zh", "收件人 2 人："), ("en", "2 recipients: ") })
        {
            var brief = ConfirmBriefs.Danger(new TextCatalog { Language = language }, "send", new ActionItem(ActionKind.Click) { Node = 1 }, Node("Button", "Send"), "Send", [], [], [("To", "Smith, John; Doe, Jane")], "Mail");
            Assert.StartsWith(says + "Smith, John", brief.Detail);
        }
    }

    /// <summary>五.2：点“删除”按钮时，收件人和窗口名都不是删除的对象；知道对象就写对象，不知道就写明按钮和窗口名。</summary>
    [Theory]
    [InlineData("zh")] [InlineData("en")]
    public void DeleteNamesTheRealObject(string language)
    {
        var t = new TextCatalog { Language = language };
        var click = new ActionItem(ActionKind.Click) { Node = 1 };
        string word = language == "zh" ? "删除" : "Delete";
        var button = Node("Button", word);
        (string, string)[] mail = [(language == "zh" ? "收件人" : "To", "wang@example.com"), (language == "zh" ? "主题" : "Subject", "季度报告")];

        var unknown = ConfirmBriefs.Danger(t, "delete", click, button, $"“{word}”", [button, Node("Text", "wang@example.com")], [button, Node("Text", "wang@example.com")], mail, "示例邮箱");
        Assert.Equal((t["core.brief.press"], t.Format("core.brief.button", word)), (unknown.Action, unknown.Object));
        Assert.Equal(t.Format("core.brief.window", "示例邮箱"), unknown.Detail);

        var picked = ConfirmBriefs.Danger(t, "delete", click, button, $"“{word}”", [button, Node("ListItem", "季度报告草稿", state: "selected")], [button], mail, "示例邮箱");
        Assert.Equal((word, "季度报告草稿"), (picked.Action, picked.Object));

        // 对话框里只有收件人地址：不能写成“删除 wang@example.com”
        var dialog = ConfirmBriefs.Danger(t, "delete", click, button, $"“{word}”", [button], [Node("Text", "wang@example.com")], mail, "示例邮箱");
        foreach (var b in new[] { unknown, picked, dialog })
        {
            Assert.DoesNotContain("wang", b.Action + b.Object + b.Tail + b.Detail);
            Assert.NotEqual("示例邮箱", b.Object);
        }
        var counted = ConfirmBriefs.Danger(t, "delete", click, button, $"“{word}”", [Node("Text", "已选中 3 个项目")], [Node("Text", "已选中 3 个项目")], [], "示例文件夹");
        Assert.Equal(t.Format("core.brief.count", 3), counted.Object);
        // 按 Delete 键、什么都不知道时
        var key = ConfirmBriefs.Danger(t, "delete", new(ActionKind.Keys), null, "delete", [], [], [], "示例窗口");
        Assert.Equal((t["core.brief.delete"], t["core.brief.unknown"]), (key.Action, key.Object));
        Assert.Contains("示例窗口", key.Detail);
    }

    // ---------- 摘要的内容 ----------

    private static UiNode Node(string type, string name, string? value = null, string state = "") => new(1, type, name, value, new(0, 0, 10, 10), true, false, false, "", "", state, "", name);

    [Fact]
    public void BriefsNameFilesCountsAndRecipients()
    {
        var t = new TextCatalog { Language = "zh" };
        var press = ActRequest.Parse(System.Text.Json.JsonDocument.Parse("""{"observation":1,"actions":[{"type":"keys","keys":"delete"}]}""").RootElement, 1).Actions[0];
        UiNode[] files = [Node("ListItem", "报告.docx", state: "selected"), Node("ListItem", "预算.xlsx", state: "selected"), Node("ListItem", "别的.txt")];
        var many = ConfirmBriefs.Danger(t, "delete", press, null, "delete", files, files, [], "示例文件夹");
        Assert.Equal((t["core.brief.delete"], "报告.docx", t.Format("core.brief.items", 2)), (many.Action, many.Object, many.Tail));
        var one = ConfirmBriefs.Danger(t, "delete", press, null, "delete", files[..1], files[..1], [], "示例文件夹");
        Assert.Equal(("报告.docx", ""), (one.Object, one.Tail));
        var send = ConfirmBriefs.Danger(t, "send", press, null, "发送", [], [], [("收件人", "王小明"), ("主题", "季度报告"), ("正文", "请看附件")], "邮件");
        Assert.Equal((t["core.brief.send"], "季度报告"), (send.Action, send.Object));
        Assert.Contains("王小明", send.Detail);
    }
}
