using System.Windows;
using System.Windows.Media;

namespace OmniPilot.Core.Contracts;

/// <summary>主题颜色键名。各模块用 DynamicResource 引用这些键，不写死颜色。</summary>
public static class ThemeKeys
{
    public const string Window = "Omni.Window";
    public const string Panel = "Omni.Panel";
    public const string Border = "Omni.Border";
    public const string Track = "Omni.Track";
    public const string Text = "Omni.Text";
    public const string TextMuted = "Omni.TextMuted";
    public const string Accent = "Omni.Accent";
    public const string AccentSoft = "Omni.AccentSoft";
    public const string OnAccent = "Omni.OnAccent";
    public const string Active = "Omni.Active";
    public const string ActiveSoft = "Omni.ActiveSoft";
    public const string Danger = "Omni.Danger";
    public const string DangerSoft = "Omni.DangerSoft";
    public const string Warning = "Omni.Warning";
    public const string WarningSoft = "Omni.WarningSoft";
    public const string Success = "Omni.Success";
}

public enum ThemeName { Light, Dark }

public static class ThemePalette
{
    private static readonly Dictionary<string, (string Light, string Dark)> Colors = new()
    {
        [ThemeKeys.Window] = ("#FFFFFF", "#1E2524"),
        [ThemeKeys.Panel] = ("#F2F4F3", "#151A19"),
        [ThemeKeys.Border] = ("#D5DCDA", "#3A4643"),
        [ThemeKeys.Track] = ("#E3E8E6", "#313B39"),
        [ThemeKeys.Text] = ("#17211F", "#E8EEEC"),
        [ThemeKeys.TextMuted] = ("#56635F", "#A9B6B2"),
        [ThemeKeys.Accent] = ("#0B6B64", "#5CC4B8"),
        [ThemeKeys.AccentSoft] = ("#DDEFEC", "#1F3B38"),
        [ThemeKeys.OnAccent] = ("#FFFFFF", "#06201D"),
        [ThemeKeys.Active] = ("#C93D08", "#FF8A57"),
        [ThemeKeys.ActiveSoft] = ("#FCE6DC", "#432719"),
        // 下面几种颜色的深色版按同样的明暗关系选取
        [ThemeKeys.Danger] = ("#B3261E", "#FF9A92"),
        [ThemeKeys.DangerSoft] = ("#FBE3E0", "#4A2320"),
        [ThemeKeys.Warning] = ("#8F4D00", "#F0B35C"),
        [ThemeKeys.WarningSoft] = ("#FBEBD3", "#42301A"),
        [ThemeKeys.Success] = ("#1E7A3C", "#7BCB91"),
    };

    public static Color Color(string key, ThemeName theme)
    {
        var (light, dark) = Colors[key];
        return (Color)ColorConverter.ConvertFromString(theme == ThemeName.Dark ? dark : light);
    }

    public static SolidColorBrush Brush(string key, ThemeName theme)
    {
        var b = new SolidColorBrush(Color(key, theme));
        b.Freeze();
        return b;
    }

    /// <summary>界面模块把它合并到 Application.Resources，切换主题时整体替换。</summary>
    public static ResourceDictionary Build(ThemeName theme)
    {
        var d = new ResourceDictionary();
        foreach (var key in Colors.Keys) d[key] = Brush(key, theme);
        return d;
    }
}
