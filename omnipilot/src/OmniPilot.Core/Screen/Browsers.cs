namespace OmniPilot.Core.Screen;

/// <summary>浏览器程序名。用来读取网址，以及判断地址栏中的 Enter 和网页游戏的按键。</summary>
public static class Browsers
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "360se", "360chrome", "360ChromeX", "QQBrowser", "SogouExplorer", "chromium",
        "iexplore", "arc", "librewolf", "waterfox", "thorium", "Maxthon", "UCBrowser", "2345Explorer", "liebao", "quark",
    };

    public static bool Is(string process) => Names.Contains(process);
}
