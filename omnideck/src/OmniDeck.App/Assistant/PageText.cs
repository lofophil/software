using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace OmniDeck.App.Assistant;

/// <param name="IsWhole">False when the end was left out because the text is very long.</param>
internal sealed record ReadText(string Text, bool IsWhole);

/// <summary>
/// Reads words that are on a page, once, at the moment the user asks for it. Only what the page has already loaded is read:
/// nothing is clicked, scrolled, changed or left behind in the page. What is typed into fields, such as passwords, is not part of it.
/// </summary>
internal static class PageText
{
    /// <summary>About as much as fits into a request of every service, and enough for the first screens of a feed.</summary>
    public const int LongestPage = 20_000;

    /// <summary>A click on an empty place finds the box around many posts. That is not one text any more.</summary>
    public const int LongestPart = 5_000;

    /// <summary>A page that shows a message or has stopped would never answer.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private const string PageScript = "document.body ? document.body.innerText : ''";

    /// <summary>
    /// The paragraph at a place: from the innermost element outwards to the first one that is a block of its own and has text.
    /// Pages are drawn in units that depend on zoom and screen, hence the division.
    /// </summary>
    private const string PartScript = """
        ((left, top) => {
          const x = left / devicePixelRatio, y = top / devicePixelRatio;
          let e = document.elementFromPoint(x, y);
          for (let inner; e && e.shadowRoot && (inner = e.shadowRoot.elementFromPoint(x, y)) && inner !== e;) e = inner;
          if (!e || e.tagName === 'IFRAME' || e.tagName === 'FRAME') return ''; // a page within the page cannot be asked
          for (; e && e !== document.body && e !== document.documentElement; e = e.parentElement || (e.getRootNode() || {}).host) {
            const text = (e.innerText || '').trim();
            if (text && !getComputedStyle(e).display.startsWith('inline')) return text;
          }
          return '';
        })
        """;

    /// <returns>Null when the page does not answer.</returns>
    public static async Task<ReadText?> ReadPageAsync(CoreWebView2 core) =>
        await RunAsync(core, PageScript) is { } text ? Shorten(Tidy(text), LongestPage) : null;

    /// <param name="x">Place in the page in pixels of the screen, as the right-click menu gives it.</param>
    /// <returns>Empty when there is no single text at this place.</returns>
    public static async Task<string> ReadPartAsync(CoreWebView2 core, int x, int y)
    {
        var text = Tidy(await RunAsync(core, $"({PartScript})({x}, {y})") ?? "");
        return text.Length <= LongestPart ? text : "";
    }

    /// <returns>Null when the page does not answer.</returns>
    public static async Task<int?> LengthAsync(CoreWebView2 core) =>
        await RunAsync(core, $"String(({PageScript}).trim().length)") is { } length ? int.Parse(length) : null;

    /// <summary>Whether a field for a password can be seen. What is typed there is not read.</summary>
    public static async Task<bool> AsksForPasswordAsync(CoreWebView2 core) =>
        await RunAsync(core, "String([...document.querySelectorAll('input[type=password]')].some(e => e.offsetWidth > 0))") == "true";

    private static async Task<string?> RunAsync(CoreWebView2 core, string script)
    {
        try
        {
            return JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(script).WaitAsync(Patience));
        }
        catch (Exception e) when (e is TimeoutException or COMException or InvalidOperationException or JsonException)
        {
            return null; // the caller tells the user
        }
    }

    /// <summary>Without empty lines, and without lines that only repeat the one before, as menus often do.</summary>
    internal static string Tidy(string text)
    {
        var tidy = new StringBuilder();
        var before = "";
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line == before) continue;
            if (tidy.Length > 0) tidy.Append('\n');
            tidy.Append(before = line);
        }
        return tidy.ToString();
    }

    internal static ReadText Shorten(string text, int longest) => text.Length <= longest
        ? new ReadText(text, true)
        : new ReadText(text[..(char.IsHighSurrogate(text[longest - 1]) ? longest - 1 : longest)], false);
}
