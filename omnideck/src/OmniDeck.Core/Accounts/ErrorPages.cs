namespace OmniDeck.Core.Accounts;

/// <summary>
/// Pages on which a platform says that it could not show anything. They arrive like any other page, so the browser reports no failure,
/// but the words around the message are only menus and say nothing about any question.
/// </summary>
public static class ErrorPages
{
    /// <summary>A page with results has more text than this, or no such message.</summary>
    private const int Longest = 600;

    /// <summary>The message stands on a line of its own. A post in which somebody writes about an error is usually longer.</summary>
    private const int LongestLine = 80;

    /// <summary>With so little text not even a button to try again is needed to see what the page is.</summary>
    private const int NothingElse = 100;

    private static readonly string[] Messages =
    [
        "出错了", "出現錯誤", "发生错误", "發生錯誤", "出了点问题", "出了點問題", "出现问题", "出現問題", "服务器错误", "伺服器錯誤", "服务器开小差", "服务异常", "系统繁忙", "系統繁忙",
        "加载失败", "載入失敗", "请求失败", "网络异常", "网络错误", "访问过于频繁", "操作过于频繁",
        "something went wrong", "an error occurred", "an error has occurred", "something isn't working", "page isn't working", "internal server error",
        "service unavailable", "too many requests", "rate limit exceeded", "blocked by network security",
    ];

    /// <summary>The whole line, as the button beside the message says it.</summary>
    private static readonly HashSet<string> TryAgain = new(StringComparer.OrdinalIgnoreCase)
    {
        "重试", "重試", "重新加载", "重新載入", "刷新", "刷新页面", "点击重试", "再试一次", "retry", "try again", "reload", "refresh", "reload page",
    };

    /// <param name="text">All text of the page, with the lines as they are seen.</param>
    public static bool IsOnlyError(string text)
    {
        text = text.Trim().Replace('\u2019', '\'');
        if (text.Length is 0 or > Longest) return false;
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var messages = lines.Count(l => l.Length <= LongestLine && Messages.Any(m => l.Contains(m, StringComparison.OrdinalIgnoreCase)));
        return messages > 0 && (text.Length <= NothingElse || lines.Any(TryAgain.Contains));
    }
}
