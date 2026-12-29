using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using OmniDeck.Core.Accounts;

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

    /// <summary>
    /// The articles in a list of Sogou: for each its title, and the lines that stand in the same box. How the list is built is not laid
    /// down anywhere, so this relies only on the addresses of the links. The box of an article is the largest one without a second title.
    /// </summary>
    private const string ArticlesScript = """
        (() => {
          const clean = s => (s || '').replace(/\s+/g, ' ').trim();
          if (!/(^|\.)sogou\.com$/.test(location.hostname)) return '[]';
          const isList = /^weixin\./.test(location.hostname) || /^\/i?weixin(\/|$)/.test(location.pathname) || /[?&]tab=weixin/.test(location.search)
            || /搜狗微信|微信公众号文章/.test(document.title);
          const leadsToArticle = a => {
            try {
              const to = new URL(a.href);
              return to.hostname === 'mp.weixin.qq.com' ? /^\/s(\/|$)/.test(to.pathname)
                : isList && /(^|\.)sogou\.com$/.test(to.hostname) && /^\/link(\/|$)/.test(to.pathname);
            } catch { return false; }
          };
          const links = [...document.querySelectorAll('a[href]')].filter(a => leadsToArticle(a) && a.getClientRects().length > 0 && clean(a.innerText));
          const headings = links.filter(a => a.closest('h1,h2,h3,h4,h5,h6'));
          const titles = [];
          for (const a of headings.length ? headings : links) if (!titles.some(t => t.href === a.href)) titles.push(a);
          return JSON.stringify(titles.slice(0, 40).map(a => {
            let box = a;
            for (let next = a.parentElement; next && next !== document.body && !/^(UL|OL|MAIN)$/.test(next.tagName); next = next.parentElement) {
              if (titles.some(t => t !== a && next.contains(t)) || clean(next.innerText).length > 1000) break;
              box = next;
              if (/^(LI|ARTICLE)$/.test(box.tagName)) break;
            }
            const account = box.querySelector('.account, .all-time-y2');
            return { title: clean(a.innerText), account: account ? clean(account.innerText) : '', lines: (box.innerText || '').split('\n').map(clean).filter(Boolean) };
          }));
        })()
        """;

    /// <returns>Null when the page does not answer. Empty when it shows no list of articles.</returns>
    public static async Task<IReadOnlyList<FoundArticle>?> ReadArticlesAsync(CoreWebView2 core) =>
        await RunAsync(core, ArticlesScript) is { } found ? ArticleSearch.Parse(found) : null;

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
