using OmniPilot.Core.Safety;
using OmniPilot.Core.Screen;

namespace OmniPilot.Core.Tests;

public class OnlineGamesTests
{
    private static WindowRef Window(string process, string title) => new(1, 2, 3, process, title, "Sample", new(0, 0, 800, 600), false);

    [Theory]
    [InlineData("YuanShen", "")]
    [InlineData("yuanshen", "任意标题")]
    [InlineData("launcher", "原神")]
    [InlineData("Client-Win64-Shipping", "鸣潮  ")]
    [InlineData("launcher", "云·原神")]
    [InlineData("launcher", "崩坏：星穹铁道")]
    [InlineData("launcher", "genshin impact")]
    public void 游戏自己的窗口(string process, string title)
    {
        Assert.True(OnlineGames.IsGameWindow(Window(process, title)));
        Assert.True(OnlineGames.MayBeGame(Window(process, title)));
    }

    /// <summary>查攻略、写文档时标题中有游戏名称，仍然可以操作；但不能在里面连续按住按键。</summary>
    [Theory]
    [InlineData("msedge", "原神攻略 - 浏览器")]
    [InlineData("notepad", "英雄联盟笔记.txt - 记事本")]
    [InlineData("chrome", "网页：原神")]
    public void 只是提到游戏的窗口(string process, string title)
    {
        Assert.False(OnlineGames.IsGameWindow(Window(process, title)));
        Assert.True(OnlineGames.MayBeGame(Window(process, title)));
    }

    [Theory]
    [InlineData("SampleRacer", "示例赛车")]
    [InlineData("notepad", "无标题 - 记事本")]
    public void 其他窗口不受影响(string process, string title)
    {
        Assert.False(OnlineGames.IsGameWindow(Window(process, title)));
        Assert.False(OnlineGames.MayBeGame(Window(process, title)));
    }
}
