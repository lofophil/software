using System.IO.Enumeration;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Store;

namespace OmniPilot.Core.Safety;

/// <summary>
/// 软件名单。本软件自己的窗口固定禁止，不在表中，也不能修改。
/// 允许某个程序，只用来排除按标题误判的情况；不会放开网址规则，普通操作仍按权限确认。
/// </summary>
public sealed class AppRules : IAppRules
{
    private readonly IDatabase _db;
    private readonly object _lock = new();
    private List<AppRule> _rules;

    private static readonly (AppRuleKind Kind, bool Allow, string Group, string[] Patterns)[] Defaults =
    [
        (AppRuleKind.Process, false, "wechat", ["WeChat", "Weixin", "WeChatAppEx", "WeChatApp", "WXWork"]),
        (AppRuleKind.Url, false, "wechat", ["wx.qq.com", "web.wechat.com", "filehelper.weixin.qq.com"]),
        (AppRuleKind.Process, false, "password", ["1Password*", "Bitwarden*", "KeePass*", "LastPass*", "Dashlane*", "Enpass*", "NordPass*"]),
        (AppRuleKind.Title, false, "password", ["Bitwarden", "1Password", "KeePass", "LastPass", "Dashlane", "Enpass", "NordPass"]),
        (AppRuleKind.Url, false, "password", ["vault.bitwarden.com", "my.1password.com", "lastpass.com", "app.dashlane.com", "passwords.google.com"]),
        (AppRuleKind.Process, false, "bank", ["Alipay*", "PayPal*", "*NetBank*", "*EBank*", "ICBC*", "CMBC*", "CMBChina*", "BOCNet*", "ABChina*", "CCBNet*"]),
        (AppRuleKind.Title, false, "bank", ["网上银行", "网银", "手机银行", "个人银行", "企业银行", "支付宝", "收银台", "Internet Banking", "Online Banking", "NetBank", "PayPal"]),
        (AppRuleKind.Url, false, "bank", ["alipay.com", "paypal.com", "pay.weixin.qq.com", "tenpay.com", "95516.com", "unionpay.com", "icbc.com.cn", "ccb.com", "ccb.com.cn",
            "boc.cn", "bankofchina.com","abchina.com", "cmbchina.com", "bankcomm.com", "psbc.com", "spdb.com.cn", "citicbank.com", "cebbank.com", "cmbc.com.cn", "cib.com.cn",
            "pingan.com", "hsbc.com*", "commbank.com.au", "westpac.com.au", "anz.com*", "nab.com.au", "chase.com", "bankofamerica.com", "wellsfargo.com",
            "citi.com", "wise.com", "checkout.stripe.com", "pay.google.com", "revolut.com"]),
        (AppRuleKind.Process, true, "user", ["notepad", "calc", "win32calc", "CalculatorApp", "Calculator"]),
    ];

    public AppRules(IDatabase db, ISettings settings)
    {
        _db = db;
        const string seeded = "core.app_rules_seeded";
        if (!settings.Get(seeded, false))
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            foreach (var (kind, allow, group, patterns) in Defaults)
                foreach (var p in patterns) Insert(c, kind, p, allow, group);
            tx.Commit();
            settings.Set(seeded, true);
        }
        _rules = Load();
    }

    private static long Insert(Microsoft.Data.Sqlite.SqliteConnection c, AppRuleKind kind, string p, bool allow, string group) =>
        c.Scalar("INSERT INTO app_rules(kind,pattern,allow,grp) VALUES($k,$p,$a,$g) RETURNING id",
            ("$k", (int)kind), ("$p", p), ("$a", allow ? 1 : 0), ("$g", group));

    private List<AppRule> Load()
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT id,kind,pattern,allow,grp FROM app_rules ORDER BY id");
        using var r = cmd.ExecuteReader();
        var list = new List<AppRule>();
        while (r.Read()) list.Add(new(r.GetInt64(0), (AppRuleKind)r.GetInt32(1), r.GetString(2), r.GetInt64(3) == 1, r.GetString(4)));
        return list;
    }

    public IReadOnlyList<AppRule> All { get { lock (_lock) return [.. _rules]; } }

    public long Add(AppRuleKind kind, string pattern, bool allow, string group = "user")
    {
        if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("规则不能为空", nameof(pattern));
        lock (_lock)
        {
            using var c = _db.Open();
            var id = Insert(c, kind, pattern.Trim(), allow, group);
            _rules = Load();
            return id;
        }
    }

    public void Update(AppRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Pattern)) throw new ArgumentException("规则不能为空", nameof(rule));
        lock (_lock)
        {
            using var c = _db.Open();
            c.Exec("UPDATE app_rules SET kind=$k,pattern=$p,allow=$a,grp=$g WHERE id=$i", ("$k", (int)rule.Kind), ("$p", rule.Pattern.Trim()),
                ("$a", rule.Allow ? 1 : 0), ("$g", rule.Group), ("$i", rule.Id));
            _rules = Load();
        }
    }

    public void Delete(long id)
    {
        lock (_lock)
        {
            using var c = _db.Open();
            c.Exec("DELETE FROM app_rules WHERE id=$i", ("$i", id));
            _rules = Load();
        }
    }

    private static bool Wild(string pattern, string name) => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true);

    private static string Strip(string pattern) => pattern.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? pattern[..^4] : pattern;

    public bool IsProcessForbidden(string name)
    {
        var file = Strip(Path.GetFileName(name.Trim()));
        return All.Any(r => !r.Allow && (r.Kind == AppRuleKind.Process && Wild(Strip(r.Pattern), file)
            || r.Kind == AppRuleKind.Title && name.Contains(r.Pattern, StringComparison.OrdinalIgnoreCase)))
            || name.Trim() is "微信" or "企业微信";
    }

    public bool IsUrlForbidden(string url)
    {
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var host = u.IdnHost;
        return All.Any(r => r is { Kind: AppRuleKind.Url, Allow: false } && (Wild(r.Pattern, host) || Wild("*." + r.Pattern, host)))
            || host.Split('.').Any(p => p is "bank" or "ebank" or "netbank" or "onlinebanking");
    }

    /// <summary>窗口是否禁止操作。url 只在浏览器窗口中有值。</summary>
    public bool IsForbidden(WindowRef w, string? url)
    {
        if (w.IsOwn) return true;
        var rules = All;
        if (rules.Any(r => r is { Kind: AppRuleKind.Process, Allow: false } && Wild(Strip(r.Pattern), w.Process))) return true;
        if (url is { Length: > 0 } && IsUrlForbidden(url)) return true;
        if (IsAllowedApp(w)) return false;
        return rules.Any(r => r is { Kind: AppRuleKind.Title, Allow: false } && w.Title.Contains(r.Pattern, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>名单中明确允许的程序，例如记事本。只用来排除按标题误判，不减少确认。</summary>
    public bool IsAllowedApp(WindowRef w) =>
        w.Process.Length > 0 && All.Any(r => r is { Kind: AppRuleKind.Process, Allow: true } && Wild(Strip(r.Pattern), w.Process));
}
