using System.Text.RegularExpressions;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Input;
using OmniPilot.Core.Screen;
using OmniPilot.Core.Tools;

namespace OmniPilot.Core.Safety;

/// <summary>
/// Category 是文字键 core.risk.* 的后半部分。Unknown 表示查不到控件信息：自动执行模式也要确认。
/// </summary>
public sealed record RiskVerdict(Risk Risk, string Category, bool Unknown = false)
{
    public static readonly RiskVerdict Normal = new(Risk.Normal, "normal");
    public RiskVerdict Max(RiskVerdict o)
    {
        var top = o.Risk > Risk ? o : this;
        return Unknown || o.Unknown ? top with { Unknown = true } : top;
    }
}

public sealed record RiskInput(ActionItem Action, WindowRef Window, ActionOrigin Origin)
{
    /// <summary>动作指向的控件；type 和 keys 没写控件时是当前焦点。发送按键之前，ActTool 会用实际焦点再判断一次。</summary>
    public UiNode? Target { get; init; }
    public UiNode? DropTarget { get; init; }
    public IReadOnlyList<UiNode> Nodes { get; init; } = [];
    public string? Url { get; init; }
    /// <summary>资源管理器隐藏了扩展名：看到的“报告.pdf”可能是“报告.pdf.exe”。</summary>
    public bool ExtensionsHidden { get; init; }
}

public static partial class RiskRules
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // ---- 只能由用户做 ----
    [GeneratedRegex(@"付款|支付|转账|汇款|充值|提现|下单|购买|买入|卖出|平仓|开仓|划转|申购|赎回|结算|结账|去交易|交易密码|确认交易|确认订单|提交订单|打赏|\b(pay|payment|pay now|buy|purchase|(place|submit|confirm|complete|review) (your |my |an |the )?order|place (a |your )?bid|order now|(transfer|send|add|withdraw) (money|funds|cash|payment)|(bank|wire|e-?) ?transfer|send money|cash out|top[ -]?up|withdraw|deposit|donate|trade|sell)\b|\b(send|transfer)\b.{0,12}([$€£¥]\s?\d|\d\s?(usd|eur|gbp|aud|cny|btc|eth)\b)", I)]
    private static partial Regex Pay();
    /// <summary>可能是转账或结账，也可能是传文件或切换代码分支，要看窗口里写了什么。</summary>
    [GeneratedRegex(@"\b(transfers?|check ?out)\b", I)] private static partial Regex Either();
    [GeneratedRegex(@"\btransfers?\b|(?<!已|未|正在|停止|取消|暂停)(传输|传送)(?!中|完成|成功|失败|速度|速率|进度|记录|历史|列表)", I)] private static partial Regex Transfer();
    [GeneratedRegex(@"^((make|new|start|confirm|review|submit|complete|continue|begin|finish|instant|internal|quick)( to| a| an| the| your)* )?(transfers?|check ?out)( now| to\b.*| from\b.*)?$", I)] private static partial Regex EitherOnly();
    [GeneratedRegex(@"文件|照片|图片|视频|本地|远程|蓝牙|\b(files?|folders?|director(y|ies)|s?ftp|scp|uploads?|downloads?|photos?|pictures?|bluetooth|usb|learning|speed|rate|calls?|ownership|branch(es)?|commits?|git|repositor(y|ies)|repo|merge)\b", I)]
    private static partial Regex NotMoney();
    [GeneratedRegex(@"金额|余额|账户|账号|收款|付款|银行|汇率|支付|\b(amount|balance|accounts?|payees?|payments?|pay|bank|iban|bsb|swift|routing number|currency|usd|eur|gbp|aud|cny|money|funds|wallet|fees?|crypto|btc|eth|total|subtotal|cart|price|shipping)\b|[$€£¥]\s?\d", I)]
    private static partial Regex Money();
    [GeneratedRegex(@"密码|口令|验证码|校验码|动态码|安全码|取款码|助记词|私钥|卡号|信用卡|银行卡|\b(password|passcode|passphrase|pwd|pin|pin code|otp|cvv|cvc|verification code|security code|one[- ]time (code|password)|2fa code|authenticator code|card number|credit card|debit card|seed phrase|private key)\b", I)]
    private static partial Regex Secret();
    [GeneratedRegex(@"我不是机器人|人机(验证|身份验证)|滑动验证|拖动.{0,6}(验证|拼图)|captcha|i'?m not a robot|verify you are human|\bhuman verification\b", I)]
    private static partial Regex Captcha();

    // ---- 必须确认 ----
    [GeneratedRegex(@"(?<!已|未|定时|待)(发送|群发|寄出|转发)|\b(send|send now|reply all|forward)\b", I)] private static partial Regex Send();
    [GeneratedRegex(@"(?<!已|未|待)(发布|发表|发帖|分享|投稿|上传)|发朋友圈|\b(publish|post|tweet|share|upload|go live)\b", I)] private static partial Regex Publish();
    [GeneratedRegex(@"(?<!已|未|待)提交|报名|注册|登录|登陆|预订|预约|订阅|\b(submit|sign ?up|register|sign ?in|log ?in|subscribe|unsubscribe|book now|enrol|enroll)\b", I)] private static partial Regex Submit();
    [GeneratedRegex(@"(?<!已|未)删除|移除|清空|卸载|格式化|抹掉|永久|不保存|放弃更改|注销|恢复出厂|重置|结束任务|清除(数据|历史|记录|全部|缓存|浏览)|\b(delete|remove|erase|discard|don'?t save|uninstall|format|wipe|deactivate|reset|end task|empty (recycle bin|trash)|clear (all|data|history|browsing|cache))\b", I)]
    private static partial Regex Delete();
    [GeneratedRegex(@"(?<!已|未)安装|立即更新|更新并重|仍要运行|运行|保留危险|\b(install|run|run anyway|setup|update now|update and restart|keep anyway)\b", I)] private static partial Regex Install();
    [GeneratedRegex(@"应用|保存设置|保存更改|启用|停用|禁用|授权|允许|同意|接受|更改|\b(apply|save (settings|changes)|enable|disable|authorize|authorise|allow|grant|accept|agree|change)\b", I)]
    private static partial Regex Settings();
    [GeneratedRegex(@"关机|重启|重新启动|关闭计算机|\b(shut ?down|restart|reboot|sign ?out|log ?off|log ?out|hibernate)\b", I)] private static partial Regex Power();
    [GeneratedRegex(@"^(确定|确认|是|继续|好|下一步|完成|ok|yes|continue|confirm|next|finish|proceed|done)(\s*\([a-z]\))?$", I)] private static partial Regex Affirm();

    // ---- 个人信息 ----
    [GeneratedRegex(@"姓名|手机|电话|邮箱|邮件地址|收货|住址|地址|身份证|护照|生日|出生|驾照|社保|邮编|\b((first|last|full|given|family) ?name|phone|mobile|e-?mail|address|passport|ssn|social security|tax file|date of birth|birthday|postcode|zip( code)?|driver'?s? licen[cs]e)\b", I)]
    private static partial Regex PersonalField();
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}|(?<!\d)1[3-9]\d{9}(?!\d)|(?<!\d)\d{17}[\dXx](?!\d)")] private static partial Regex PersonalText();
    [GeneratedRegex(@"(?<!\d)(?:\d[ \-]?){13,19}(?!\d)")] private static partial Regex CardText();

    // ---- 环境 ----
    [GeneratedRegex(@"搜索|查找|\b(search|find|filter|query)\b|筛选", I)] private static partial Regex SearchName();
    [GeneratedRegex(@"search|find", I)] private static partial Regex SearchId();
    [GeneratedRegex(@"^(地址和搜索栏|address and search bar)$", I)] private static partial Regex Omnibox();
    [GeneratedRegex(@"^(地址栏|地址和搜索栏|address bar|address and search bar)$", I)] private static partial Regex BarName();
    [GeneratedRegex(@"omnibox|addressbar|urlbar", I)] private static partial Regex BarId();
    [GeneratedRegex(@"^(地址|address)$", I)] private static partial Regex ShellAddressName();
    [GeneratedRegex(@"^(转到|go to)\s*[""“‘「']", I)] private static partial Regex GoButton();
    [GeneratedRegex(@"^(打开|open)(\s*\([a-z]\))?$", I)] private static partial Regex OpenVerb();

    // ---- 可以直接打开的文件 ----
    // 只列出内容类文件，没有列出的一律确认。旧版 Office 格式和带 m 的格式可以有宏，网页和 SVG 可以有脚本，所以不列出。
    private const string SafeExt = "txt|md|log|csv|json|xml|pdf|docx|xlsx|pptx|png|jpg|jpeg|gif|bmp|webp|tif|tiff|heic|mp3|wav|m4a|flac|aac|ogg|mp4|m4v|mkv|mov|avi|webm|wmv|zip|7z|rar";
    [GeneratedRegex(@"\.(" + SafeExt + ")$", I)] private static partial Regex SafeName();
    /// <summary>资源管理器“类型”一栏中的安全类型。</summary>
    [GeneratedRegex(@"^(文件夹|file folder|folder|本地磁盘|local disk|文本文档|text document|(adobe acrobat |foxit )?pdf (文档|document)|(microsoft )?word (文档|document)|(microsoft )?excel (工作表|worksheet)|(microsoft )?powerpoint (演示文稿|presentation)|压缩\s*\(zipped\)\s*文件夹|compressed \(zipped\) folder)$|^\.?(" + SafeExt + @")\s*(文件|图片文件|图像|源文件|file|image|video|audio)$", I)]
    private static partial Regex SafeType();
    [GeneratedRegex(@"^(类型|type)$", I)] private static partial Regex TypeColumn();
    [GeneratedRegex(@"回收站|\b(recycle bin|trash)\b", I)] private static partial Regex Bin();
    [GeneratedRegex(@"/(checkout|payment|payments|pay|cashier|billing)(/|\?|$)", I)] private static partial Regex PayUrl();
    [GeneratedRegex(@"/(settings?|preferences|account|security|privacy|profile)(/|\?|#|$)", I)] private static partial Regex SettingsUrl();
    [GeneratedRegex(@"^(setup|install|uninst|unins\d*|msiexec)|(setup|installer)$", I)] private static partial Regex InstallerProcess();

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    { "cmd", "powershell", "pwsh", "powershell_ise", "WindowsTerminal", "conhost", "OpenConsole", "wsl", "bash", "mintty", "putty", "wt", "python", "node" };
    private static readonly HashSet<string> TerminalClasses = ["ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "PseudoConsoleWindow", "mintty"];
    /// <summary>开始菜单、系统搜索和常见的启动工具：在里面按 Enter 会启动程序或运行命令。</summary>
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "SearchHost", "SearchApp", "SearchUI", "Cortana", "StartMenuExperienceHost", "ShellExperienceHost", "StartAllBackX64", "Start11", "OpenShell", "StartMenu",
        "PowerToys.PowerLauncher", "Microsoft.CmdPal.UI", "Flow.Launcher", "Wox", "Listary", "uTools", "Everything", "Quicker", "Launchy", "Raycast",
    };
    /// <summary>Enter 只是换行的纯文字编辑器。名单固定，和用户的允许名单无关。</summary>
    private static readonly HashSet<string> PlainEditors = new(StringComparer.OrdinalIgnoreCase) { "notepad", "notepad++", "Notepad2", "Notepad3", "wordpad" };
    private static readonly HashSet<string> SettingsApps = new(StringComparer.OrdinalIgnoreCase)
    { "SystemSettings", "control", "mmc", "regedit", "rundll32", "msconfig", "gpedit", "UserAccountControlSettings", "SystemPropertiesAdvanced", "Taskmgr", "ServerManager", "SecHealthUI", "OptionalFeatures" };

    private static RiskVerdict Confirm(string c) => new(Risk.MustConfirm, c);
    private static RiskVerdict OnlyUser(string c) => new(Risk.UserOnly, c);

    public static bool IsTerminal(WindowRef w) => Terminals.Contains(w.Process) || TerminalClasses.Contains(w.ClassName);
    private static bool IsExplorer(WindowRef w) => w.Process.Equals("explorer", StringComparison.OrdinalIgnoreCase);
    private static bool IsRunDialog(WindowRef w) => IsExplorer(w) && w.ClassName == "#32770" && w.Title is "运行" or "Run";
    private static bool IsTaskbar(WindowRef w) => w.ClassName is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    /// <summary>开始菜单和搜索在有的系统中属于 explorer，要看窗口类。</summary>
    private static bool IsLauncher(WindowRef w) => Launchers.Contains(w.Process)
        || IsExplorer(w) && (IsTaskbar(w) || w.ClassName == "DV2ControlHost" || w.ClassName.StartsWith("Windows.UI.", StringComparison.Ordinal));
    /// <summary>不执行模型写的命令；用户直接说出的固定操作也要确认。</summary>
    private static RiskVerdict Command(RiskInput x) => x.Origin == ActionOrigin.Direct ? Confirm("command") : new(Risk.Forbidden, "command");

    /// <summary>判断一个动作的风险。调用方再与工具最低值和模型标注取最高值。</summary>
    public static RiskVerdict Assess(RiskInput x)
    {
        var a = x.Action;
        if (a.Kind == ActionKind.Wait) return RiskVerdict.Normal;
        if (a.Kind is ActionKind.Scroll or ActionKind.Move) return RiskVerdict.Normal;

        // 命令行窗口和“运行”对话框：不执行模型写的命令
        if (IsTerminal(x.Window) || IsRunDialog(x.Window)) return Command(x);

        var v = a.Kind switch
        {
            ActionKind.Click or ActionKind.Double or ActionKind.Right => Click(x, x.Target, a.Kind),
            ActionKind.Drag => Drag(x),
            ActionKind.Type or ActionKind.SetValue => Text(x),
            ActionKind.Keys => Keys(x),
            _ => throw new ArgumentOutOfRangeException(nameof(x)),
        };
        if (InstallerProcess().IsMatch(x.Window.Process)) v = v.Max(Confirm("install"));
        if (SettingsApps.Contains(x.Window.Process) && x.Target is not { Type: "ListItem" or "TabItem" or "TreeItem" or "Hyperlink" or "MenuItem" })
            v = v.Max(Confirm("settings"));
        return v;
    }

    /// <summary>按名称判断点击的风险。</summary>
    internal static RiskVerdict ByName(string name, RiskInput? x = null, bool button = true)
    {
        if (name.Length == 0) return RiskVerdict.Normal;
        if (Pay().IsMatch(name)) return OnlyUser("payment");
        if (button ? Either().IsMatch(name) : EitherOnly().IsMatch(name.Trim()))
        {
            bool files = NotMoney().IsMatch(name);
            if (!files || Money().IsMatch(name))
            {
                // 窗口里写的是文件或代码，并且没有提到钱，才不当作交易；看不出来时当作交易
                var around = x is null ? "" : string.Join('\n', x.Nodes.Select(n => n.Name.Length > 200 ? n.Name[..200] : n.Name).Prepend(x.Url ?? "").Prepend(x.Window.Title));
                if (!NotMoney().IsMatch(around) || Money().IsMatch(around)) return OnlyUser("payment");
            }
        }
        if (Captcha().IsMatch(name)) return OnlyUser("captcha");
        if (Power().IsMatch(name)) return Confirm("power");
        if (Send().IsMatch(name)) return Confirm("send");
        if (Publish().IsMatch(name)) return Confirm("publish");
        if (Delete().IsMatch(name)) return Confirm("delete");
        if (Install().IsMatch(name)) return Confirm("install");
        if (Submit().IsMatch(name)) return Confirm("submit");
        if (Settings().IsMatch(name)) return Confirm("settings");
        // 不是交易的“Transfer files”“传输”等：传文件等于发给别处。列表项和正文只是提到，不算
        if (button && Transfer().IsMatch(name)) return Confirm("send");
        return RiskVerdict.Normal;
    }

    private static RiskVerdict Click(RiskInput x, UiNode? n, ActionKind kind)
    {
        var v = ClickControl(x, n, kind);
        // 点开始菜单和搜索结果会启动程序
        return IsLauncher(x.Window) && !IsTaskbar(x.Window) && kind != ActionKind.Right && n is not { IsTextInput: true, IsButtonLike: false } ? v.Max(Confirm("install")) : v;
    }

    private static RiskVerdict ClickControl(RiskInput x, UiNode? n, ActionKind kind)
    {
        if (n is null || n.IsOpaque) return RiskVerdict.Normal with { Unknown = true };
        if (n.IsPassword) return OnlyUser("password");
        if (n.IsTextInput && !n.IsButtonLike) return Secret().IsMatch(n.Name) ? OnlyUser("password") : RiskVerdict.Normal;
        // 右键只打开菜单，菜单里的项目再单独判断
        if (kind == ActionKind.Right) return RiskVerdict.Normal;

        var v = RiskVerdict.Normal;
        // 列表项和正文可能很长，只有像按钮一样短的名称才按名称判断
        if (n.IsButtonLike || n.Type is "Image" or "Custom" or "Group" || n.Name.Length <= 24) v = ByName(n.Name, x, n.IsButtonLike || n.Type is "Image" or "Custom" or "Group");
        if (v.Risk == Risk.Normal && n.AutomationId.Length > 0 && n.Name.Length == 0) v = ByName(SplitId(n.AutomationId), x);
        if (n.IsButtonLike && n.Name.Length == 0 && n.AutomationId.Length == 0) v = v with { Unknown = true };

        if (x.Url is { } url)
        {
            if (PayUrl().IsMatch(url) && n.IsButtonLike) v = v.Max(OnlyUser("payment"));
            if (SettingsUrl().IsMatch(url) && n.Type is "CheckBox" or "RadioButton" or "ComboBox" or "Button" or "Slider") v = v.Max(Confirm("settings"));
        }
        // 地址栏旁边的“转到”等于在地址栏中按 Enter
        if (HasShellAddress(x.Window) && n.IsButtonLike && GoButton().IsMatch(n.Name)) v = v.Max(Command(x));
        // 右键菜单中的“打开”看不出打开的是什么
        if (IsExplorer(x.Window) && n.IsButtonLike && OpenVerb().IsMatch(n.Name.Trim())) v = v.Max(Confirm("install"));
        // “确定”“是”这类按钮看不出后果，要看对话框在问什么
        if (v.Risk == Risk.Normal && Affirm().IsMatch(n.Name.Trim())) v = v.Max(DialogRisk(x));
        if (IsExplorer(x.Window) && kind == ActionKind.Double) v = v.Max(OpenItem(x, n));
        return v;
    }

    private static string SplitId(string id) => Regex.Replace(id, @"([a-z])([A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|[_\-]", "$1 $2");

    private static RiskVerdict DialogRisk(RiskInput x)
    {
        var v = ByName(x.Window.Title, x, false);
        if (x.Window.ClassName != "#32770" && x.Nodes.Count > 40) return v; // 内容很多的普通窗口，正文里出现这些词不说明问题
        foreach (var n in x.Nodes.Where(n => n.Type is "Text" or "Edit" or "Document" or "Window"))
            v = v.Max(ByName(n.Name, x, false));
        return v;
    }

    /// <summary>在资源管理器中，只有文件夹和安全类型的文件直接打开；其他类型和看不出类型的都要确认。</summary>
    private static RiskVerdict OpenItem(RiskInput x, UiNode n)
    {
        bool SameRow(UiNode o) => o.Bounds.Center.Y >= n.Bounds.Y && o.Bounds.Center.Y < n.Bounds.Bottom;
        var type = x.Nodes.FirstOrDefault(o => TypeColumn().IsMatch(o.Name) && o.Value is not null && SameRow(o))?.Value;
        bool safe = type is not null ? SafeType().IsMatch(type.Trim()) : SafeName().IsMatch(n.Name.Trim()) && !x.ExtensionsHidden;
        return safe ? RiskVerdict.Normal : Confirm("install");
    }

    private static RiskVerdict Drag(RiskInput x)
    {
        if (x.Target is { } t && Captcha().IsMatch(t.Name) || x.Nodes.Any(n => n.Name.Length < 60 && Captcha().IsMatch(n.Name))) return OnlyUser("captcha");
        if (x.DropTarget is { } d && Bin().IsMatch(d.Name)) return Confirm("delete");
        return RiskVerdict.Normal with { Unknown = (x.Target is null || x.Target.IsOpaque) && (x.DropTarget is null || x.DropTarget.IsOpaque) };
    }

    /// <summary>资源管理器和“打开”“另存为”对话框的地址栏可以打开程序、运行命令。</summary>
    private static bool HasShellAddress(WindowRef w) => IsExplorer(w) || w.ClassName == "#32770";
    private static bool IsBar(UiNode n) => BarName().IsMatch(n.Name.Trim()) || BarId().IsMatch(n.AutomationId);
    private static bool IsShellAddress(RiskInput x, UiNode n) => HasShellAddress(x.Window) && n.IsTextInput && !n.IsPassword
        && (IsBar(n) || ShellAddressName().IsMatch(n.Name.Trim()) || n.AutomationId == "41477");

    /// <summary>搜索框，或浏览器的地址栏。其他软件的地址栏不算，它们可能启动程序。</summary>
    private static bool IsSearchBox(RiskInput x, UiNode n)
    {
        if (!n.IsTextInput || n.IsPassword || IsShellAddress(x, n)) return false;
        if (IsBar(n)) return Browsers.Is(x.Window.Process) || Omnibox().IsMatch(n.Name.Trim());
        return SearchName().IsMatch(n.Name) || SearchId().IsMatch(n.AutomationId) || SearchId().IsMatch(n.ClassName);
    }

    private static RiskVerdict Text(RiskInput x)
    {
        var n = x.Target;
        var text = x.Action.Text ?? "";
        bool enter = x.Action.Kind == ActionKind.Type && text.AsSpan().IndexOfAny('\n', '\r') >= 0; // 换行会发送 Enter
        // 写了目标但看不清是什么时会先点一下，取点击和输入中较高的风险
        if (n is null) return (enter ? Enter(x, n) : RiskVerdict.Normal).Max(x.Action.HasTarget ? Click(x, n, ActionKind.Click) : RiskVerdict.Normal) with { Unknown = true };
        if (n.IsPassword || Secret().IsMatch(n.Name) || n.Name.Length == 0 && Secret().IsMatch(SplitId(n.AutomationId))) return OnlyUser("password");
        // 焦点不在文字框时，每个字母都可能是快捷键，空格会按下它，所以不低于点击它的风险
        if (!n.IsTextInput) return (enter ? Enter(x, n) : RiskVerdict.Normal).Max(Click(x, n, ActionKind.Click)) with { Unknown = true };

        var v = RiskVerdict.Normal;
        bool search = IsSearchBox(x, n) || IsExplorer(x.Window) && IsShellAddress(x, n);
        if (!search)
        {
            if (PersonalField().IsMatch(n.Name)) v = v.Max(Confirm("personal"));
            if (PersonalText().IsMatch(text) || CardText().Matches(text).Any(m => Luhn(m.Value))) v = v.Max(Confirm("personal"));
        }
        if (x.Action.Kind == ActionKind.Type)
        {
            if (text.Contains('\t')) v = v.Max(RiskVerdict.Normal with { Unknown = true }); // Tab 之后文字会进入别的控件
            if (enter) v = v.Max(Enter(x, n));
            if (enter && text.Contains('\t') && !IsPlainEditor(x, n)) v = v.Max(Confirm("submit")); // Tab 之后的 Enter 会按下别的控件
        }
        return v;
    }

    private static bool Luhn(string s)
    {
        int sum = 0, i = 0;
        foreach (var c in s.Where(char.IsAsciiDigit).Reverse())
        {
            int d = c - '0';
            if (i++ % 2 == 1 && (d *= 2) > 9) d -= 9;
            sum += d;
        }
        return i >= 13 && sum % 10 == 0;
    }

    private static bool IsPlainEditor(RiskInput x, UiNode n) => PlainEditors.Contains(x.Window.Process) && x.Window.ClassName != "#32770" && n.IsTextInput && !n.IsPassword;

    /// <summary>
    /// 在 n 上按 Enter。只有搜索框、浏览器地址栏和纯文字编辑器的正文算普通操作；
    /// 开始菜单、系统搜索和资源管理器地址栏按运行命令处理，其他地方按提交处理。
    /// </summary>
    private static RiskVerdict Enter(RiskInput x, UiNode? n)
    {
        if (IsLauncher(x.Window) || n is not null && IsShellAddress(x, n)) return Command(x);
        if (n is null) return Confirm("submit").Max(DialogRisk(x));
        if (n.IsPassword) return OnlyUser("password");
        if (n.IsButtonLike) return Click(x, n, ActionKind.Click);
        if (IsSearchBox(x, n) || IsPlainEditor(x, n)) return RiskVerdict.Normal;
        if (n.Type is "ListItem" or "TreeItem" or "DataItem" && IsExplorer(x.Window)) return OpenItem(x, n);
        return Confirm("submit").Max(DialogRisk(x));
    }

    private static RiskVerdict Keys(RiskInput x)
    {
        var k = x.Action.Keys!;
        var n = x.Target;
        bool inText = n is { IsTextInput: true };

        if (k.Has(KeyChord.Win) || k.Main == KeyChord.Win)
            return k.Main switch
            {
                'R' when k.Modifiers.Count == 1 => Command(x),
                'X' or 'L' or 'U' or 'I' => Confirm("settings"),
                _ => RiskVerdict.Normal,
            };
        if (k.Main == KeyChord.F4 && k.Has(KeyChord.Alt)) return WindowService.IsShell(x.Window) ? Confirm("power") : RiskVerdict.Normal;

        if (k.Main == KeyChord.Enter)
        {
            var v = Enter(x, n);
            // Ctrl+Enter 在很多软件中是发送；在开始菜单中 Ctrl+Shift+Enter 是以管理员身份运行
            return k.Has(KeyChord.Ctrl) || k.Has(KeyChord.Alt) ? Confirm("send").Max(v) : v;
        }
        if (k.Main == KeyChord.Space && !inText) return n is null ? RiskVerdict.Normal with { Unknown = true } : Click(x, n, ActionKind.Click);
        if (k.Main == KeyChord.Delete || k.Main == 'D' && k.Is('D', KeyChord.Ctrl))
            return inText ? RiskVerdict.Normal : Confirm("delete");
        if (k.Main == 'S' && k.Is('S', KeyChord.Alt)) return Confirm("send");
        if (k.Is('V', KeyChord.Ctrl) && n is { IsPassword: true }) return OnlyUser("password");
        if (k.Is('V', KeyChord.Ctrl) && n is not null && Secret().IsMatch(n.Name)) return OnlyUser("password");

        // Alt+字母会按下带这个访问键的按钮
        if (k.Has(KeyChord.Alt) && k.Main is >= 0x30 and <= 0x5A)
        {
            var hit = x.Nodes.Where(o => o.AccessKey.EndsWith((char)k.Main + "", StringComparison.OrdinalIgnoreCase)
                || o.Name.Contains($"({(char)k.Main})", StringComparison.OrdinalIgnoreCase)).ToList();
            return hit.Count == 0 ? RiskVerdict.Normal with { Unknown = true }
                : hit.Aggregate(RiskVerdict.Normal, (top, o) => top.Max(Click(x, o, ActionKind.Click)));
        }
        // 没有修饰键的字母、数字，在文字框以外多半是快捷键
        if (k.NoModifiers && k.Main is >= 0x30 and <= 0x5A && !inText) return RiskVerdict.Normal with { Unknown = true };
        return RiskVerdict.Normal;
    }

    /// <summary>供 open_file 使用：只有列出的安全类型直接打开，其他一律确认。</summary>
    public static Risk ForFile(string path)
    {
        var name = Path.GetFileName(path.Trim());
        // 冒号后面是附加的数据流，打开的不是看到的那个文件
        return SafeName().IsMatch(name) && !name.Contains(':') ? Risk.Normal : Risk.MustConfirm;
    }

    /// <summary>供 open_url 使用：只有 http 和 https 是普通操作；付款页面由用户打开。</summary>
    public static Risk ForUrl(string url)
    {
        if (!Uri.TryCreate(url.Contains(':') ? url : "https://" + url, UriKind.Absolute, out var u)) return Risk.Forbidden;
        if (u.Scheme is not ("http" or "https")) return Risk.MustConfirm;
        return PayUrl().IsMatch(u.PathAndQuery) ? Risk.UserOnly : Risk.Normal;
    }
}
