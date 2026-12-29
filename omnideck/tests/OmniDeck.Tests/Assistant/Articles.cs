using System.IO;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace OmniDeck.Tests.Assistant;

/// <summary>
/// Stands for Sogou and for the articles of WeChat accounts. The real Sogou is never opened. How its list is really built was not seen,
/// because it answers a program with a check; so two different forms are used here.
/// </summary>
internal static class Articles
{
    /// <summary>Nobody but the user may see this.</summary>
    public const string CaptchaWords = "此验证码用于确认这些请求是您的正常行为而不是自动程序发出的，需要您协助验证。";
    public const string Menu = "搜狗的菜单和广告";

    /// <summary>What the search address answers: results, none, captcha, blank, menu (a page without a list) or later (a list that appears after a while).</summary>
    public static string Answer { get; set; } = "results";

    /// <summary>The addresses that were asked for, without pictures and the like.</summary>
    public static List<string> Asked { get; } = [];

    public static void Reset(string answer)
    {
        Answer = answer;
        Asked.Clear();
    }

    public static void Serve(CoreWebView2 core)
    {
        string[] hosts = ["www.sogou.com", "weixin.sogou.com", "mp.weixin.qq.com"];
        foreach (var scheme in new[] { "https", "http" })
            foreach (var host in hosts) core.AddWebResourceRequestedFilter($"{scheme}://{host}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = new Uri(e.Request.Uri);
            if (!hosts.Contains(uri.Host)) return;
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document) Asked.Add(e.Request.Uri);
            if (uri.AbsolutePath == "/iweixin" && Answer == "captcha")
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 302, "Found", "Location: https://www.sogou.com/captcha?from=test");
                return;
            }
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8>" + Page(uri))), 200, "OK", "Content-Type: text/html; charset=utf-8");
        };
    }

    private static string Page(Uri uri) => (uri.Host, uri.AbsolutePath) switch
    {
        ("mp.weixin.qq.com", _) => "<title>文章</title><h1>一篇文章的标题</h1><p id=text>文章的正文，说的是明天的天气。</p><a href='https://mp.weixin.qq.com/s/other'>相关文章</a>",
        (_, "/link") => "<title>跳转</title><script>location.replace('https://mp.weixin.qq.com/s/1')</script>",
        ("www.sogou.com", "/captcha") => $"<title>搜狗搜索</title><p>{CaptchaWords}</p><p>验证码：</p><input>",
        ("www.sogou.com", "/") => "<title>搜狗搜索引擎</title><p>网页 微信 图片</p><input id=query><a id=wechat target=_blank href='http://weixin.sogou.com/weixin?type=2&query=1'>微信</a>",
        ("www.sogou.com", "/web") => $"<title>天气 - 搜狗搜索</title><p>{Menu}</p><h3><a href='/link?url=web'>一个普通网页</a></h3>",
        ("weixin.sogou.com", _) => Old,
        _ => Answer switch
        {
            "none" => $"<title>微信</title><p>{Menu}</p><p>抱歉，没有找到相关的文章。</p>",
            "blank" => "<title></title>",
            "menu" => $"<title>微信</title><p>{Menu}</p>",
            "later" => $"<title>微信</title><p>{Menu}</p><div id=list></div><script>setTimeout(() => list.innerHTML = `{New}`, 900)</script>",
            _ => $"<title>微信</title><p>{Menu}</p>{New}",
        },
    };

    /// <summary>Titles that are headings, with the names Sogou has used for years.</summary>
    private const string Old = $"""
        <title>天气的相关微信公众号文章 – 搜狗微信搜索</title><p>{Menu}</p>
        <ul class=news-list>
          <li><div class=img-box><a target=_blank href='/link?url=one'><img alt=''></a></div>
            <div class=txt-box><h3><a id=one target=_blank href='/link?url=one'>明天<em>天气</em>转冷</a></h3><p class=txt-info>气温下降十度，请注意保暖。</p>
              <div class=s-p><span class=all-time-y2>城市天气</span><span class=s2><script>document.write('2026-12-27')</script></span></div></div></li>
          <li><div class=txt-box><h3><a target=_blank href='/link?url=two'>周末出行提醒</a></h3><p class=txt-info>周末有雨。</p>
              <div class=s-p><span class=all-time-y2>交通之声</span><span class=s2>3小时前</span></div></div></li>
        </ul><p>下一页</p>
        """;

    /// <summary>Links that lead to the articles themselves, without any known name around them.</summary>
    private const string New = """
        <div class=a1><div class=b><a id=one target=_blank href='https://mp.weixin.qq.com/s?src=11&id=1'>寒潮来了</a><div>全国多地降温。</div><div><span>气象播报</span> <span>昨天</span></div></div>
        <div class=b><a target=_blank href='http://mp.weixin.qq.com/s?src=11&id=2'>下雪前要做的事</a><div>先检查供暖。</div><div>生活小帮手</div><div>2026年12月26日</div></div></div>
        """;
}
