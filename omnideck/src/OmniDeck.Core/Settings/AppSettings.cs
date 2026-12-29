using OmniDeck.Core.Data;

namespace OmniDeck.Core.Settings;

public enum AppTheme { Light, Dark }

/// <summary>What the user chose in the settings window. A missing or unknown value counts as the default.</summary>
public sealed class AppSettings(Database db)
{
    public const string DefaultLanguage = "zh-CN";
    public static readonly IReadOnlyList<string> Languages = [DefaultLanguage, "en-US"];

    public string Language
    {
        get => db.GetSetting("language") is { } saved && Languages.Contains(saved) ? saved : DefaultLanguage;
        set
        {
            if (!Languages.Contains(value)) throw new ArgumentOutOfRangeException(nameof(value));
            db.SetSetting("language", value);
        }
    }

    public AppTheme Theme
    {
        get => db.GetSetting("theme") == "dark" ? AppTheme.Dark : AppTheme.Light;
        set => db.SetSetting("theme", value == AppTheme.Dark ? "dark" : "light");
    }

    /// <summary>Closing the last window keeps the program in the notification area.</summary>
    public bool CloseToTray
    {
        get => db.GetSetting("close_to_tray") == "1";
        set => db.SetSetting("close_to_tray", value ? "1" : "0");
    }

    /// <summary>A search puts its keywords on the clipboard where the user has to paste them. That replaces what was there.</summary>
    public bool CopiesWords
    {
        get => db.GetSetting("copy_words") != "0";
        set => db.SetSetting("copy_words", value ? "1" : "0");
    }

    /// <summary>A search adds the column for articles of WeChat accounts as long as there is none.</summary>
    public bool AddsArticles
    {
        get => db.GetSetting("ask_articles") != "0";
        set => db.SetSetting("ask_articles", value ? "1" : "0");
    }
}
