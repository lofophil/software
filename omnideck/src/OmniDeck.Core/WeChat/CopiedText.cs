using System.Text.RegularExpressions;
using OmniDeck.Core.Accounts;

namespace OmniDeck.Core.WeChat;

/// <summary>What the user has copied in WeChat, read once after a click on a button.</summary>
public sealed partial class CopiedText
{
    private const int LongestTitle = 60;

    private CopiedText(string text)
    {
        Text = text;
        Links = [.. LinkPattern().Matches(text).Select(m => m.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '"', ')', ']', '}'))
            .Select(l => UrlRule.TryParse(l, out var url) ? url : null).OfType<Uri>().Distinct()];
        IsOnlyLink = Links.Count == 1 && LinkPattern().Match(text) is { Index: 0 } match && match.Length == text.Length;
    }

    public string Text { get; }

    /// <summary>The https addresses in the text.</summary>
    public IReadOnlyList<Uri> Links { get; }

    /// <summary>The text is one https address and nothing else.</summary>
    public bool IsOnlyLink { get; }

    /// <summary>The first line, shortened.</summary>
    public string Title
    {
        get
        {
            var line = Text.Split('\n').Select(l => l.Trim()).First(l => l.Length > 0);
            if (line.Length <= LongestTitle) return line;
            var end = char.IsHighSurrogate(line[LongestTitle - 1]) ? LongestTitle - 1 : LongestTitle; // not in the middle of a character
            return line[..end] + "…";
        }
    }

    /// <summary>Null when there is no text.</summary>
    public static CopiedText? Of(string? text) =>
        text?.Replace("\r\n", "\n").Replace("\0", "").Trim() is { Length: > 0 } tidy ? new CopiedText(tidy) : null;

    /// <summary>Chinese text often follows an address without a space.</summary>
    [GeneratedRegex(@"https://[^\s\p{IsCJKUnifiedIdeographs}\u3000-\u303F\uFF00-\uFFEF\u2018-\u201D<>""|\\^`]+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();
}
