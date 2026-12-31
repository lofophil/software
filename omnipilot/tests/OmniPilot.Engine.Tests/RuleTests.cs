using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Engine.Direct;
using OmniPilot.Engine.Sources;
using OmniPilot.Engine.Tasks;
using OmniPilot.Mocks;

namespace OmniPilot.Engine.Tests;

/// <summary>AT6-05：哪些要求必须看画面，哪些回答是在说自己看不到。</summary>
public class SightTests
{
    [Theory]
    [InlineData("看一下示例窗口的画面里画了什么")]
    [InlineData("看一下“示例”窗口的画面里画了什么")]
    [InlineData("看看这张图片")]
    [InlineData("帮我看看照片里有几个人")]
    [InlineData("这张图是什么意思")]
    [InlineData("这个图标是什么")]
    [InlineData("图中的人在做什么")]
    [InlineData("描述一下这张照片")]
    [InlineData("识别图片里的文字")]
    [InlineData("翻译图片中的文字")]
    [InlineData("总结这张图")]
    [InlineData("截图看看屏幕上有什么")]
    [InlineData("截个图，然后告诉我画面里有什么")]
    [InlineData("确定按钮是什么颜色")]
    [InlineData("这个窗口长什么样")]
    [InlineData("分析一下这个图表")]
    [InlineData("屏幕上画的是什么")]
    [InlineData("这张图怎么理解")]
    [InlineData("看图回答问题")]
    [InlineData("看一下屏幕截图，告诉我：有几个人")]
    [InlineData("能看一下这张图吗")]
    [InlineData("what is in this picture?")]
    [InlineData("describe the screenshot")]
    [InlineData("What color is the button?")]
    [InlineData("read the text in this image")]
    [InlineData("how many people are in the photo")]
    public void MustSeeThePicture(string s) => Assert.True(IntentRules.NeedsPicture(s));

    [Theory]
    [InlineData("打开图片文件夹")]
    [InlineData("把这张图片复制到桌面")]
    [InlineData("删除这张照片")]
    [InlineData("图片怎么压缩")]
    [InlineData("插入图片的方法")]
    [InlineData("搜索猫的图片")]
    [InlineData("把图片发给张三")]
    [InlineData("截图")]
    [InlineData("截图快捷键")]
    [InlineData("识别图片的软件有哪些")]
    [InlineData("看一下图片的大小")]
    [InlineData("图标怎么改大小")]
    [InlineData("屏幕上有什么")]
    [InlineData("总结这个网页")]
    [InlineData("在地图中找到北京")]
    [InlineData("天空为什么是蓝色")]
    [InlineData("把字体颜色改成红色")]
    [InlineData("你能看图片吗？")]
    [InlineData("翻译：这张图片里有什么")]
    [InlineData("翻译成英文：图里有几个人")]
    [InlineData("网页看不到图片怎么办")]
    [InlineData("看书的好处")]
    [InlineData("你觉得我该画什么")]
    [InlineData("截图发给他看")]
    [InlineData("这张图片怎么压缩")]
    [InlineData("看一下这个图标文件的位置")]
    [InlineData("看看这个文件")]
    [InlineData("图书馆几点开门")]
    [InlineData("不用看图片")]
    [InlineData("计划里有什么")]
    [InlineData("看一下照片在哪")]
    [InlineData("open the picture folder")]
    [InlineData("copy this image to the desktop")]
    [InlineData("what is the image format")]
    [InlineData("what is a screenshot")]
    [InlineData("can you see images?")]
    [InlineData("add an image to the document")]
    [InlineData("see the image folder")]
    public void WorksWithoutThePicture(string s) => Assert.False(IntentRules.NeedsPicture(s));

    [Theory]
    [InlineData("我看不到图片。")]
    [InlineData("很抱歉，我无法查看图片内容。")]
    [InlineData("作为文本模型，我无法直接查看屏幕截图。")]
    [InlineData("我目前不能看图片，请描述一下。")]
    [InlineData("看不到画面，所以不能回答。")]
    [InlineData("抱歉，我没有看图的能力。")]
    [InlineData("当前模型不支持识别图片。")]
    [InlineData("I can’t see images.")]
    [InlineData("Sorry, I'm unable to view the screenshot.")]
    public void SaysItCannotSee(string s) => Assert.True(ReplyRules.CannotSee(s));

    [Theory]
    [InlineData("网页看不到图片，可能是网络不好。")]
    [InlineData("看不到图片时，先检查网络。")]
    [InlineData("画面里有一只猫。")]
    [InlineData("我看到图片里有一只猫。")]
    [InlineData("这个软件不能处理图片。")]
    [InlineData("你可以把图片发给我。")]
    [InlineData("The page cannot display images.")]
    [InlineData("")]
    public void DoesNotSayItCannotSee(string s) => Assert.False(ReplyRules.CannotSee(s));
}

/// <summary>真正的软件索引和文件索引，只读测试自己建立的文件夹。</summary>
public class IndexTests
{
    private static void Shortcut(string lnk, string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")!;
        var shell = Activator.CreateInstance(type)!;
        var link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [lnk])!;
        link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, [target]);
        link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, []);
    }

    /// <summary>AT1-02：软件索引更新、内存回收以后再找最近使用的文件，曾经因为用了旧线程中的对象让整个软件退出。</summary>
    [Fact]
    public void RecentFilesAreFoundAgainAfterTheIndexIsRefreshed()
    {
        var dir = Bench.NewDir();
        try
        {
            string docs = Directory.CreateDirectory(Path.Combine(dir, "docs")).FullName, recent = Directory.CreateDirectory(Path.Combine(dir, "recent")).FullName;
            var apps = new AppIndex();
            var files = new FileIndex([], recent);
            for (int i = 1; i <= 4; i++)
            {
                var file = Path.Combine(docs, $"sample-report{i}.txt");
                File.WriteAllText(file, "");
                Shortcut(Path.Combine(recent, $"sample-report{i}.lnk"), file);
                Assert.Equal([file], files.Find($"sample-report{i}.txt", out bool exact));
                Assert.True(exact);
                apps.Reload();
                Assert.NotEmpty(apps.Find("记事本", out _));
                files.Expire();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>更新软件索引的同时查找文件：两边各在自己的线程里读，互不影响。</summary>
    [Fact]
    public async Task BothIndexesCanBeReadAtTheSameTime()
    {
        var dir = Bench.NewDir();
        try
        {
            for (int i = 0; i < 5; i++)
            {
                File.WriteAllText(Path.Combine(dir, $"sample{i}.txt"), "");
                Shortcut(Path.Combine(dir, $"link{i}.lnk"), Path.Combine(dir, $"sample{i}.txt"));
            }
            var apps = new AppIndex();
            await Task.WhenAll(Enumerable.Range(0, 4).Select(n => Task.Run(() =>
            {
                var files = new FileIndex([], dir);
                for (int i = 0; i < 25; i++)
                {
                    if (n == 0 && i % 5 == 0) apps.Reload();
                    if (n == 1 && i % 5 == 0) GC.Collect();
                    files.Expire();
                    Assert.Single(files.Find($"sample{i % 5}.txt", out _));
                }
            })));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>读取时不管出什么错，都只记录并用原来的结果，不能让软件退出。</summary>
    [Fact]
    public void AnErrorOnTheReadingThreadIsNotFatal() => Assert.Equal("原来的", Names.OnSta<string>(() => throw new System.Runtime.InteropServices.InvalidComObjectException("x"), "原来的"));
}

public class IntentTests
{
    [Theory]
    [InlineData("打开微信")]
    [InlineData("帮我把这段话复制到记事本")]
    [InlineData("请把窗口最大化")]
    [InlineData("能不能帮我打开微信？")]
    [InlineData("我想打开微信")]
    [InlineData("好，点击保存")]
    [InlineData("在这里输入你好")]
    [InlineData("在记事本里写：今天开会吗？")]
    [InlineData("在计算器里点 5")]
    [InlineData("在这个文档中找到第三段")]
    [InlineData("请在桌面上新建一个文件夹")]
    [InlineData("in Notepad, type: what is this?")]
    [InlineData("in the calculator press 5")]
    [InlineData("翻译：what is this?")]
    [InlineData("open Notepad and type hello")]
    [InlineData("can you close this window?")]
    [InlineData("please scroll down")]
    public void Commands(string s) => Assert.Equal(Intent.Command, IntentRules.Classify(s));

    [Theory]
    [InlineData("这个按钮是什么意思？")]
    [InlineData("怎样打开设置？")]
    [InlineData("怎么把表格居中")]
    [InlineData("你好用英语怎么说")]
    [InlineData("今天天气怎么样")]
    [InlineData("how do I open the settings")]
    [InlineData("what is this window?")]
    [InlineData("在记事本里怎么换行")]
    [InlineData("在桌面上有什么")]
    public void Questions(string s) => Assert.Equal(Intent.Question, IntentRules.Classify(s));

    [Theory]
    [InlineData("我不想打开微信")]
    [InlineData("不要关闭窗口")]
    [InlineData("他昨天打开了一家店")]
    [InlineData("嗯，好的")]
    [InlineData("谢谢你")]
    [InlineData("don't open it")]
    [InlineData("he opened the door yesterday")]
    [InlineData("yeah ok")]
    public void Chatter(string s) => Assert.Equal(Intent.Chatter, IntentRules.Classify(s));

    [Theory]
    [InlineData("打开了窗户以后凉快多了")]
    [InlineData("明天下午三点在公司门口见")]
    [InlineData("the meeting is at three")]
    [InlineData("在这里输入你好")]
    public void NotSure(string s)
    {
        Assert.Equal(Intent.Unsure, IntentRules.Classify(s, voice: true));
        Assert.True(IntentRules.Classify(s) is Intent.Command or Intent.Question); // 打字一定是对软件说的
    }

    [Theory]
    [InlineData("在记事本里写：今天开会")]
    [InlineData("在记事本里写：怎么办？")]
    [InlineData("打开 omni-test-note.txt")]
    [InlineData("能不能帮我打开微信？")]
    [InlineData("我想打开微信")]
    [InlineData("把这个文件发给他")]
    [InlineData("帮我把桌面整理好")]
    [InlineData("总结这篇文章，然后保存到桌面")]
    [InlineData("新建一个文件夹")]
    [InlineData("把计算器移到左边")]
    [InlineData("删除第三行")]
    [InlineData("open Notepad and type hello")]
    [InlineData("can you close this window?")]
    [InlineData("write hello in Notepad")]
    [InlineData("查找并替换所有的错字")]
    [InlineData("看看邮件并回复他")]
    [InlineData("查看这封邮件，然后回复他")]
    [InlineData("检查列表，把第一项勾选")]
    [InlineData("check the box")]
    [InlineData("check the second box next to Agree")]
    [InlineData("find and replace foo with bar")]
    [InlineData("look at the email and reply to him")]
    public void AsksOperation(string s) => Assert.True(IntentRules.AsksOperation(s));

    [Theory]
    [InlineData("翻译这段话")]
    [InlineData("把“打开窗口”翻译成英文")]
    [InlineData("把这段话翻译成英文")]
    [InlineData("总结这篇文章")]
    [InlineData("解释一下这个按钮")]
    [InlineData("帮我写一句问候")]
    [InlineData("帮我写一份开店的方案")]
    [InlineData("怎么保存这个文件？")]
    [InlineData("打开了哪些窗口")]
    [InlineData("明天天气")]
    [InlineData("删除测试文件之前先告诉我它有多大")]
    [InlineData("把这个文件的内容整理成表格")]
    [InlineData("how do I open the settings")]
    [InlineData("summarize this page")]
    [InlineData("看看他有没有回复")]
    [InlineData("查一下回复率")]
    [InlineData("找出替换的方法")]
    [InlineData("检查一下这段话的语法")]
    [InlineData("check the box office results")]
    [InlineData("check the grammar and spelling")]
    [InlineData("find a recipe and tell me the steps")]
    public void OnlyNeedsAnAnswer(string s) => Assert.False(IntentRules.AsksOperation(s));

    /// <summary>开头是动词、说的却是一件事的名称：要的是回答，不是现在就操作。</summary>
    [Theory]
    [InlineData("安装 Python 的步骤")]
    [InlineData("截图快捷键")]
    [InlineData("重启和关机的区别")]
    [InlineData("复制粘贴的快捷键")]
    [InlineData("删除文件夹的命令")]
    [InlineData("下载速度慢的原因")]
    [InlineData("播放量最高的视频")]
    [InlineData("发送邮件的礼仪")]
    [InlineData("在 Excel 里合并单元格的快捷键")]
    [InlineData("请帮我说说卸载软件的方法")]
    [InlineData("打开记事本的快捷键。")]
    [InlineData("安装路由器需要多久")]
    [InlineData("install python steps")]
    [InlineData("open source licenses comparison")]
    [InlineData("copy and paste shortcuts")]
    [InlineData("print screen vs snipping tool")]
    public void NamesOfThingsOnlyNeedAnAnswer(string s)
    {
        Assert.False(IntentRules.AsksOperation(s));
        Assert.True(IntentRules.AsksReply(s));
        Assert.NotEqual(Intent.Chatter, IntentRules.Classify(s));
    }

    [Theory]
    [InlineData("复制这条命令")]
    [InlineData("删除多余的步骤")]
    [InlineData("下载最新的视频")]
    [InlineData("打开安装 Python 的步骤")]
    [InlineData("运行刷新网络的命令")]
    [InlineData("把下载速度调到最快")]
    [InlineData("在文档里写安装 Python 的步骤")]
    [InlineData("播放列表里的第一首歌")]
    [InlineData("在记事本写一句读书会改期")]
    [InlineData("点替身测试窗口的“点击我”")]
    [InlineData("记事本里写上读书会改到周三")]
    [InlineData("勾选替身测试窗口的选项甲")]
    [InlineData("把第二个选项勾上")]
    [InlineData("第二个选项勾上")]
    [InlineData("写一句读书会改期到记事本里")]
    [InlineData("在搜索框输入读书会")]
    [InlineData("copy this command")]
    [InlineData("open the guide")]
    [InlineData("tick the second checkbox")]
    public void StillAsksOperation(string s)
    {
        Assert.True(IntentRules.AsksOperation(s));
        Assert.Equal(Intent.Command, IntentRules.Classify(s));
    }

    /// <summary>语音中没有把握的，仍由模型判断；不会因此能操作电脑。</summary>
    [Theory]
    [InlineData("安装 Python 的步骤", Intent.Question)]
    [InlineData("删除文件夹的命令", Intent.Question)]
    [InlineData("打开心结的方法", Intent.Unsure)]
    public void HeardNamesOfThings(string s, Intent expected) => Assert.Equal(expected, IntentRules.Classify(s, voice: true));

    [Theory]
    [InlineData("已经完成。", true)]
    [InlineData("好的，已经写好了。", true)]
    [InlineData("读书会改期已经写到记事本里了。", true)]
    [InlineData("点好了", true)]
    [InlineData("我已经帮你点击了“点击我”。", true)]
    [InlineData("Done. I typed it into Notepad.", true)]
    [InlineData("The file has been deleted.", true)]
    [InlineData("你好！有什么可以帮你？", false)]
    [InlineData("1. 打开官方网站。2. 下载安装包。3. 安装完成后重启电脑。", false)]
    [InlineData("按 Win+Shift+S 截图。", false)]
    [InlineData("没有找到这个文件，请告诉我它在哪里。", false)]
    [InlineData("Press Ctrl+C to copy.", false)]
    public void ClaimsAreRecognized(string s, bool claims) => Assert.Equal(claims, ReplyRules.Claims(s));

    [Theory]
    [InlineData("好的。", true)]
    [InlineData("没问题，我来写。", true)]
    [InlineData("正在打开记事本…", true)]
    [InlineData("OK, let me do that.", true)]
    [InlineData("", true)]
    [InlineData("按 Win+Shift+S。", false)]
    [InlineData("好的，读书会改到周三，地点不变。", false)]
    public void RepliesThatSayNothing(string s, bool empty) => Assert.Equal(empty, ReplyRules.IsEmpty(s));

    /// <summary>语音中只有动词、没有电脑上的对象：旁人也会这样说，先判断。打字时仍然是命令。</summary>
    [Theory]
    [InlineData("把窗户关上")]
    [InlineData("关上门")]
    [InlineData("把灯打开")]
    [InlineData("帮我把快递拿进来")]
    [InlineData("你能把门关上吗")]
    [InlineData("打开电视")]
    [InlineData("把手机屏幕关掉")]
    [InlineData("把桌面擦一下")]
    [InlineData("把那份文件给我")]
    [InlineData("提醒我带伞")]
    [InlineData("帮我整理一下")]
    [InlineData("close the door")]
    [InlineData("open the window")]
    [InlineData("can you turn on the light")]
    public void HeardWordsWithoutAComputerThingAreNotSure(string s)
    {
        Assert.Equal(Intent.Unsure, IntentRules.Classify(s, voice: true));
        Assert.NotEqual(Intent.Unsure, IntentRules.Classify(s));
    }

    [Theory]
    [InlineData("把窗口关上")]
    [InlineData("帮我把桌面整理好")]
    [InlineData("帮我整理窗口")]
    [InlineData("改成写到第二个输入框")]
    [InlineData("帮我写一句问候")]
    [InlineData("总结这篇文章")]
    [InlineData("搜索明天的天气")]
    [InlineData("帮我翻译这一段")]
    [InlineData("把这个文件发给他")]
    [InlineData("能不能帮我打开微信？")]
    [InlineData("打开 Photoshop")]
    [InlineData("删除第三行")]
    [InlineData("open Notepad and type hello")]
    [InlineData("can you close this window?")]
    [InlineData("please scroll down")]
    public void HeardComputerCommands(string s) => Assert.Equal(Intent.Command, IntentRules.Classify(s, voice: true));

    [Theory]
    [InlineData("我不想打开微信", Intent.Chatter)]
    [InlineData("他昨天打开了一家店", Intent.Chatter)]
    [InlineData("怎样打开设置？", Intent.Question)]
    public void VoiceDoesNotChangeOtherResults(string s, Intent expected) => Assert.Equal(expected, IntentRules.Classify(s, voice: true));

    [Theory]
    [InlineData("停止", true)]
    [InlineData("Stop!", true)]
    [InlineData("停车场在哪", false)]
    public void Stop(string s, bool stop) => Assert.Equal(stop, IntentRules.IsStop(s));

    [Theory]
    [InlineData("帮我证明勾股定理", ModelTier.Strong)]
    [InlineData("写一份开店的方案", ModelTier.Strong)]
    [InlineData("把这句话翻译成英文", ModelTier.Fast)]
    [InlineData("打开计算器", ModelTier.Fast)]
    public void Tier(string s, ModelTier tier) => Assert.Equal(tier, IntentRules.TierFor(s));
}

public class DirectRuleTests
{
    private static WindowRef Win(nint h, string title) => new(h, 1, 1, title, title, "", new(0, 0, 100, 100), false);

    private static DirectRules Rules(Bench b) => new(new FakeApps("记事本", "计算器", "Google Chrome", "Google Earth"),
        new FakeFiles(@"C:\sample\报告.docx", @"C:\sample\旧\报告.docx", @"C:\sample\说明.pdf"), b.Core.Settings, b.Core.Text,
        n => n switch { "记事本" => Win(1, "记事本"), "计算器" => Win(2, "计算器"), _ => null });

    [Theory]
    [InlineData("打开记事本", "open_app", "记事本")]
    [InlineData("请帮我打开计算器。", "open_app", "计算器")]
    [InlineData("open 计算器 please", "open_app", "计算器")]
    [InlineData("打开 chrome", "open_app", "Google Chrome")]
    [InlineData("打开说明", "open_file", "说明.pdf")]
    [InlineData("打开 example.com", "open_url", "https://example.com")]
    [InlineData("用浏览器搜索 怎么煮饭", "open_url", "bing.com/search")]
    [InlineData("搜索 今天的天气", "open_url", "bing.com/search?q=%E4%BB%8A")]
    [InlineData("搜一下怎么煮饭", "open_url", "bing.com/search")]
    [InlineData("帮我搜索明天的天气", "open_url", "bing.com/search")]
    [InlineData("search for rice cooker reviews", "open_url", "bing.com/search?q=rice")]
    [InlineData("音量调到50%", "volume", "50")]
    [InlineData("volume 30", "volume", "30")]
    [InlineData("声音大一点", "volume", "up")]
    [InlineData("调小音量", "volume", "down")]
    [InlineData("静音", "volume", "mute")]
    [InlineData("取消静音", "volume", "unmute")]
    [InlineData("向下滚动", "act", "\"dy\":3")]
    [InlineData("往上翻一页", "act", "\"dy\":-8")]
    [InlineData("scroll down", "act", "\"dy\":3")]
    [InlineData("复制", "act", "ctrl+c")]
    [InlineData("粘贴一下", "act", "ctrl+v")]
    [InlineData("undo", "act", "ctrl+z")]
    [InlineData("把记事本放到左边", "window", "left")]
    [InlineData("最大化窗口", "window", "maximize")]
    [InlineData("把计算器最小化", "window", "minimize")]
    [InlineData("关闭记事本", "window", "close")]
    [InlineData("切换到计算器", "window", "activate")]
    [InlineData("关机", "power", "shutdown")]
    [InlineData("重启电脑", "power", "restart")]
    [InlineData("shut down the computer", "power", "shutdown")]
    public async Task Matches(string text, string tool, string part)
    {
        await using var b = new Bench();
        var p = Rules(b).Match(text);
        Assert.NotNull(p);
        var step = Assert.Single(p.Steps);
        Assert.Equal(tool, step.Tool);
        Assert.Contains(part, JsonSerializer.Serialize(step.Args, CoreJson.Options));
    }

    [Theory]
    [InlineData("打开记事本并输入你好")]
    [InlineData("搜索明天的天气，然后写到记事本")]
    [InlineData("搜索桌面上的报告")]
    [InlineData("搜索这个文档里的错字")]
    [InlineData("搜索结果里的第一个")]
    [InlineData("搜索引擎的区别")]
    [InlineData("搜索")]
    [InlineData("不要搜索天气")]
    [InlineData("search this page for prices")]
    [InlineData("怎么打开记事本")]
    [InlineData("打开记事本了吗")]
    [InlineData("不要打开记事本")]
    [InlineData("别关机")]
    [InlineData("他把电脑关机了")]
    [InlineData("打开天窗说亮话")]
    [InlineData("关闭蓝牙")]
    [InlineData("音量调到500")]
    [InlineData("open Notepad then type hello")]
    [InlineData("下")]
    [InlineData("把窗户关上")]
    [InlineData("关上门")]
    [InlineData("把灯打开")]
    [InlineData("帮我把快递拿进来")]
    [InlineData("明天关机的时候提醒我")]
    [InlineData(@"打开 \\server\share\a.docx")]
    public async Task LeavesToModel(string text)
    {
        await using var b = new Bench();
        Assert.Null(Rules(b).Match(text));
    }

    [Fact]
    public async Task SideBySideAndChoices()
    {
        await using var b = new Bench();
        var pair = Rules(b).Match("把记事本和计算器左右并排");
        Assert.Equal(2, pair!.Steps.Count);
        Assert.Equal(2, Rules(b).Match("打开报告")!.Options.Count);
        Assert.Equal(2, Rules(b).Match("打开google")!.Options.Count);
        Assert.Contains(Rules(b).Suggest("计"), s => s.Title.Contains("计算器"));
    }
}
