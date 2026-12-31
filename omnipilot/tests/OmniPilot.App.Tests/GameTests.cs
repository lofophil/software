using System.Text.Json;
using OmniPilot.App.Games;
using OmniPilot.Core.Contracts;

namespace OmniPilot.App.Tests;

/// <summary>辅助打游戏：键盘和游戏窗口都是替身。真实游戏没有测试。</summary>
[Trait("Kind", "Ui")]
public class GameTests
{
    private static object Step(int ms, params string[] keys) => new { keys, ms };

    private static Task<ToolResult> Press(Rig r, params object[] steps) => Press(r, new(){ TaskId = r.Core.History.BeginTask("玩游戏", "text", "codex"), Origin = ActionOrigin.Model }, steps);
    private static Task<ToolResult> Press(Rig r, ActionContext c, params object[] steps) =>
        Task.Run(() => r.Core.Gate.InvokeAsync(GameTool.Name, JsonSerializer.SerializeToElement(new { steps }), c, CancellationToken.None));

    [Fact]
    public Task FirstUseAsksThenRemembers() => UiHost.Run(async r =>
    {
        r.Core.Permission = PermissionMode.Auto;
        await Press(r, Step(40, "w"));
        var asked = Assert.Single(r.Prompt.Asked);
        Assert.True(asked.Danger);
        Assert.Contains(asked.Items, i => i.Text.Contains("SampleRacer"));
        Assert.Equal(["SampleRacer"], r.Host.Games.Allowed);
        Assert.Equal("+W -W", r.Game.Keys);

        await Press(r, Step(40, "w")); // 已经同意过
        Assert.Single(r.Prompt.Asked);
        r.Core.Permission = PermissionMode.AskEach; // 每步确认时仍然要问
        await Press(r, Step(40, "w"));
        Assert.Equal(2, r.Prompt.Asked.Count);
        r.Host.Games.Forget("sampleracer");
        Assert.Empty(r.Host.Games.Allowed);
    });

    [Fact]
    public Task RefusalPressesNothing() => UiHost.Run(async r =>
    {
        r.Prompt.Answer = ConfirmAnswer.Denied;
        Assert.Equal(ResultCode.Denied, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Host.Games.Allowed);
        r.Core.Permission = PermissionMode.ViewOnly;
        Assert.Equal(ResultCode.ViewOnly, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Game.Sent);
    });

    /// <summary>网络游戏不能按键，写进允许名单也不行。</summary>
    [Theory]
    [InlineData("YuanShen", "原神")]
    [InlineData("GenshinImpact", "Genshin Impact")]
    [InlineData("Client-Win64-Shipping", "鸣潮  ")]
    [InlineData("cs2", "Counter-Strike 2")]
    public Task OnlineGamesAreGuideOnly(string process, string title) => UiHost.Run(async r =>
    {
        r.Core.Permission = PermissionMode.Auto;
        r.Core.Settings.Set(AppKeys.Games, new[] { process });
        r.Game.Window = FakeGame.Make(process, title);
        Assert.Equal(ResultCode.UserOnly, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Prompt.Asked);
        Assert.Empty(r.Game.Sent);
    });

    [Fact]
    public Task KeysStayDownAcrossSteps() => UiHost.Run(async r =>
    {
        await Press(r, Step(60, "up"), Step(60, "up", "left"), Step(50), Step(40, "space"));
        Assert.Equal("+26 +25 -26 -25 +20 -20", r.Game.Keys);
        var at = r.Game.Sent.ToArray();
        Assert.True(at[2].At - at[0].At >= 110, "上键应一直按住到第二步结束");
    });

    [Theory]
    [InlineData("ctrl")]
    [InlineData("alt")]
    [InlineData("win")]
    [InlineData("enter")]
    [InlineData("delete")]
    [InlineData("f4")]
    [InlineData("esc")]
    [InlineData("；")]
    public Task OtherKeysAreRejected(string key) => UiHost.Run(async r =>
    {
        Assert.Equal(ResultCode.BadArgs, (await Press(r, Step(40, key))).Code);
        Assert.Empty(r.Prompt.Asked);
        Assert.Empty(r.Game.Sent);
    });

    [Fact]
    public Task TimeIsLimited() => UiHost.Run(async r =>
    {
        Assert.Equal(ResultCode.BadArgs, (await Press(r, Step(5001, "w"))).Code);
        Assert.Equal(ResultCode.BadArgs, (await Press(r, [.. Enumerable.Repeat(Step(4000, "w"), 4)])).Code);
        Assert.Equal(ResultCode.BadArgs, (await Press(r)).Code);
        Assert.Empty(r.Game.Sent);
    });

    /// <summary>停止后马上松开，之后不再按下任何键。</summary>
    [Fact]
    public Task StopReleasesKeys() => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(AppKeys.Games, new[] { "SampleRacer" });
        r.Core.Permission = PermissionMode.Auto;
        var run = Press(r, Step(3000, "w", "shift"), Step(3000, "a"));
        await Until.True(() => r.Game.Sent.Count == 2, "按下");
        long t0 = Environment.TickCount64;
        await Task.Run(() => r.Core.Stop.Stop(StopReason.EscTwice));
        Assert.Empty(r.Game.Held);
        Assert.True(r.Game.Sent.Last().At - t0 < 300);
        Assert.Equal(ResultCode.Stopped, (await run).Code);
        await Task.Delay(200);
        Assert.Equal(4, r.Game.Sent.Count);
    });

    [Fact]
    public Task LosingTheWindowReleasesKeys() => UiHost.Run(async r =>
    {
        r.Game.OnSend = n => { if (n == 1) r.Game.Front = false; };
        var result = await Press(r, Step(2000, "w"), Step(40, "a"));
        Assert.Equal(ResultCode.WindowChanged, result.Code);
        Assert.Equal("+W -W", r.Game.Keys);
    });

    /// <summary>用户确认的是一个程序，执行时变成另一个，就不按键。</summary>
    [Fact]
    public Task SwitchingTheWindowAfterConfirmIsRefused() => UiHost.Run(async r =>
    {
        r.Prompt.Before = () => r.Game.Window = FakeGame.Make("OtherApp", "别的软件", 2);
        Assert.Equal(ResultCode.WindowChanged, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Game.Sent);
        Assert.Empty(r.Host.Games.Allowed);
    });

    /// <summary>同意一次不等于以后任何网页都能按键：浏览器每次都问，也不进允许名单。</summary>
    [Fact]
    public Task BrowsersAskEveryTime() => UiHost.Run(async r =>
    {
        r.Core.Permission = PermissionMode.Auto;
        r.Core.Settings.Set(AppKeys.Games, new[] { "chrome" }); // 以前的版本可能记下过
        (r.Game.Window, r.Game.Url) = (FakeGame.Make("chrome", "示例网页游戏 - Google Chrome"), "https://game.example.com/play");
        for (int i = 1; i <= 3; i++)
        {
            await Press(r, Step(40, "w"));
            Assert.Equal(i, r.Prompt.Asked.Count);
        }
        Assert.All(r.Prompt.Asked, q => Assert.True(q.Danger && q.Items.Any(i => i.Text.Contains("game.example.com"))));
        Assert.Equal("+W -W +W -W +W -W", r.Game.Keys);
        Assert.Empty(r.Host.Games.Allowed);
    });

    [Theory]
    [InlineData("https://www.alipay.com/")]
    [InlineData("shop.alipay.com/pay")]
    public Task ForbiddenPagesGetNoKeys(string url) => UiHost.Run(async r =>
    {
        (r.Game.Window, r.Game.Url) = (FakeGame.Make("msedge", "网页"), url);
        Assert.Equal(ResultCode.ForbiddenWindow, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Game.Sent);
    });

    /// <summary>确认的是一个网站，执行时变成另一个，就不按键；同一网站内换页可以。</summary>
    [Theory]
    [InlineData("https://other.example.com/", true)]
    [InlineData("https://game.example.com/level/2", false)]
    [InlineData(null, true)]
    public Task ChangingThePageAfterConfirmIsRefused(string? then, bool refused) => UiHost.Run(async r =>
    {
        (r.Game.Window, r.Game.Url) = (FakeGame.Make("firefox", "网页"), "https://game.example.com/level/1");
        r.Prompt.Before = () => r.Game.Url = then;
        var result = await Press(r, Step(40, "w"));
        Assert.Equal(refused, result.Code == ResultCode.WindowChanged);
        Assert.Equal(refused ? "" : "+W -W", r.Game.Keys);
    });

    [Fact]
    public Task ForbiddenAndElevatedWindowsAreRefused() => UiHost.Run(async r =>
    {
        r.Game.Window = FakeGame.Make("WeChat", "微信");
        Assert.Equal(ResultCode.ForbiddenWindow, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Host.Games.Allowed); // 禁止的程序不会记入允许名单
        r.Game.Window = FakeGame.Make("SampleRacer", "示例赛车");
        r.Game.Refuse = ResultCode.ElevatedWindow;
        Assert.Equal(ResultCode.ElevatedWindow, (await Press(r, Step(40, "w"))).Code);
        Assert.Empty(r.Game.Sent);
    });

    /// <summary>语音中不是指令的话，不能引起按键。</summary>
    [Fact]
    public Task ChatterNeverPressesKeys() => UiHost.Run(async r =>
    {
        var c = new ActionContext { TaskId = r.Core.History.BeginTask("闲聊", "voice", "codex"), Origin = ActionOrigin.Model, Channel = InputChannel.Voice, IsCommand = false };
        Assert.Equal(ResultCode.NotCommand, (await Press(r, c, Step(40, "w"))).Code);
        Assert.Empty(r.Game.Sent);
    });
}

/// <summary>用真实按键操作自制测试窗口。需要已解锁的桌面。</summary>
[Trait("Kind", "Desktop")]
public class GameDesktopTests
{
    [Fact]
    public Task KeysReachARealWindow() => UiHost.Run(async r =>
    {
        r.Core.Permission = PermissionMode.Auto;
        var title = "OmniPilot 游戏测试 " + Guid.NewGuid().ToString("N")[..6];
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniPilot.TestWindow.exe"), ["--title", title]) { UseShellExecute = false })!;
        try
        {
            await Until.True(() => Core.Screen.WindowService.Find(title) is not null, "测试窗口");
            await Task.Delay(800);
            var c = new ActionContext { TaskId = r.Core.History.BeginTask("玩游戏", "text", "codex"), Origin = ActionOrigin.Model };
            Task<ToolResult> Do(string tool, object args) => Task.Run(() => r.Core.Gate.InvokeAsync(tool, JsonSerializer.SerializeToElement(args), c, CancellationToken.None));
            using var seen = JsonDocument.Parse((await Do("observe", new { window = title })).Json);
            var data = seen.RootElement.GetProperty("data");
            var line = data.GetProperty("untrusted_data").GetString()!.Split('\n').First(l => l.Contains("备注") && l.Contains("Edit"));
            int node = int.Parse(System.Text.RegularExpressions.Regex.Match(line, @"\d+").Value);
            var click = await Do("act", new { observation = data.GetProperty("observation").GetInt64(), actions = new[] { new { type = "click", node } } });
            Assert.True(click.Ok, click.Json);
            var result = await Do(GameTool.Name, new { window = title, steps = new[] { Step(60, "4"), Step(60, "2"), Step(60, "7") } });
            Assert.True(result.Ok, result.Json);
            Assert.Contains("427", result.Json);
            Assert.NotNull(result.ImagePng);
            Assert.Single(r.Prompt.Asked); // 第一次为这个程序按键
        }
        finally { p.Kill(); }
    }, realKeys: true);

    private static object Step(int ms, string key) => new { keys = new[] { key }, ms };
}
