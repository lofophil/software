using OmniPilot.Core.Screen;

namespace OmniPilot.Core.Safety;

/// <summary>
/// 有反作弊或条款禁止代操作的网络游戏：只能看画面和标注指导，不发送鼠标和按键，避免账号被处罚。
/// 名单固定，不能在设置中放开。
/// </summary>
public static class OnlineGames
{
    private static readonly HashSet<string> Processes = new(StringComparer.OrdinalIgnoreCase)
    {
        "YuanShen", "GenshinImpact", "StarRail", "BH3", "ZenlessZoneZero", "Endfield", "VALORANT", "VALORANT-Win64-Shipping", "League of Legends", "LeagueClient", "LeagueClientUx",
        "cs2", "csgo", "dota2", "Overwatch", "FortniteClient-Win64-Shipping", "r5apex", "r5apex_dx12", "TslGame", "RainbowSix", "RainbowSix_BE", "crossfire", "DNF",
        "DeltaForceClient-Win64-Shipping", "NarakaBladepoint", "EscapeFromTarkov", "destiny2", "RobloxPlayerBeta",
    };

    private static readonly string[] Titles =
    [
        "原神", "Genshin Impact", "星穹铁道", "Honkai: Star Rail", "绝区零", "Zenless Zone Zero", "鸣潮", "Wuthering Waves", "终末地", "英雄联盟", "无畏契约", "穿越火线", "地下城与勇士",
        "三角洲行动", "永劫无间", "王者荣耀", "和平精英", "绝地求生",
    ];

    /// <summary>游戏窗口常见的写法：只有名称，或前面加“云·”、“崩坏：”。</summary>
    private static readonly string[] Prefixes = ["", "云·", "云", "崩坏：", "明日方舟："];

    /// <summary>就是游戏自己的窗口。网页和文档的标题中提到游戏名称时不算，例如“原神攻略 - 浏览器”。</summary>
    public static bool IsGameWindow(WindowRef w)
    {
        if (Processes.Contains(w.Process)) return true;
        var title = w.Title.Trim();
        return Titles.Any(t => title.EndsWith(t, StringComparison.OrdinalIgnoreCase) && Prefixes.Contains(title[..^t.Length]));
    }

    /// <summary>窗口可能是这些游戏，包括在浏览器中玩的云游戏。用于要不要连续按住按键，宁可多拦。</summary>
    public static bool MayBeGame(WindowRef w) => IsGameWindow(w) || Titles.Any(t => w.Title.Contains(t, StringComparison.OrdinalIgnoreCase));
}
