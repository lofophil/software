using System.Text.RegularExpressions;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Safety;
using OmniPilot.Core.Input;
using OmniPilot.Core.Screen;
using OmniPilot.Engine.Tasks;

namespace OmniPilot.Engine.Direct;

public sealed record DirectStep(string Tool, object Args);
public sealed record DirectOption(string Text, DirectStep Step);
/// <summary>Options 不为空时，要由用户从同名的软件或文件中选一个。</summary>
public sealed record DirectPlan(string Title, IReadOnlyList<DirectStep> Steps, IReadOnlyList<DirectOption> Options);

/// <summary>
/// 固定操作的中英文规则。整句完全符合才算，其余一律返回 null 交给模型，宁可不匹配也不误操作。
/// </summary>
public sealed partial class DirectRules(IAppIndex apps, IFileIndex files, ISettings settings, ITextCatalog text, Func<string, WindowRef?>? findWindow = null, IWindowDesk? desk = null)
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"^(omnipilot[\s,，]*)?(请你?|麻烦你?|劳驾|帮我|帮忙|给我|please\s+|can you\s+|could you\s+)*", I)] private static partial Regex Polite();
    [GeneratedRegex(@"([,，\s]*(吧|一下|谢谢你?)|[\s,]+please|[\s,]+thanks|[\s,]+thank you)$", I)] private static partial Regex Tail();
    /// <summary>还有别的要求，或者是问句、否定句。</summary>
    [GeneratedRegex(@"[?？，,;；、\n]|(吗|呢|没有|了)$|然后|接着|并且|之后|以后|的时候|如果|不要|别|怎么|如何|为什么|\b(then|after|if|when|don'?t|not|how|why)\b", I)] private static partial Regex Complex();

    /// <summary>本机语音识别会在汉字之间加空格。</summary>
    [GeneratedRegex(@"(?<=\p{IsCJKUnifiedIdeographs})\s+(?=\p{IsCJKUnifiedIdeographs})")] private static partial Regex Gaps();

    [GeneratedRegex(@"^(关机|(把|让)?(电脑|计算机)(关机|关掉)|关闭(电脑|计算机)|关掉?电脑|把电脑关(了|掉)|shut ?down|(shut ?down|turn off) (the |my |this )?(computer|pc))$", I)] private static partial Regex ShutDown();
    [GeneratedRegex(@"^((重启|重新启动)(一下)?(电脑|计算机|系统)?|(把|让)?(电脑|计算机)(重启|重新启动)|(restart|reboot)( (the |my |this )?(computer|pc))?)$", I)] private static partial Regex Restart();

    [GeneratedRegex(@"^(把)?(系统|电脑)?(音量|声音)(调|设|开)?(到|成|为|至)?\s*(百分之)?(?<n>\d{1,3}|[零一二两三四五六七八九十百]{1,4})\s*%?$|^(set )?(the )?volume( to)? (?<n>\d{1,3})\s*(%|percent)?$", I)] private static partial Regex VolumeSet();
    [GeneratedRegex(@"^(把)?(音量|声音)(调|开|弄)?(大|高)(一?点儿?|一些)?$|^(调大|调高|增大)(音量|声音)$|^(turn (the )?volume up|turn up (the )?volume|volume up|louder)$", I)] private static partial Regex VolumeUp();
    [GeneratedRegex(@"^(把)?(音量|声音)(调|关|弄)?(小|低)(一?点儿?|一些)?$|^(调小|调低|减小)(音量|声音)$|^(turn (the )?volume down|turn down (the )?volume|volume down|quieter)$", I)] private static partial Regex VolumeDown();
    [GeneratedRegex(@"^(静音|关闭声音|关掉声音|mute( the (sound|volume))?)$", I)] private static partial Regex Mute();
    [GeneratedRegex(@"^((取消|解除|关闭)静音|打开声音|unmute)$", I)] private static partial Regex Unmute();

    [GeneratedRegex(@"^(页面|网页)?(向|往)?(?<d>上|下)(滚动?|翻动?|滑动?)(?<a>一?点儿?|一?页|一?屏|一下)?$|^scroll (?<d>up|down)( (?<a>a bit|a little|a page|one page))?$", I)] private static partial Regex Scroll();
    [GeneratedRegex(@"^((?<c>复制(一下)?(这个|(选中|这段|这些)的?(内容|文字|部分|话)?)?|copy( (this|that|it|the selection))?)|(?<v>粘贴(一下)?(到|在)?(这里|这儿)?|paste( (it|here|it here))?)|(?<x>剪切|cut)|(?<a>全选|select all)|(?<z>撤销|undo)|(?<y>重做|redo))$", I)] private static partial Regex Edit();

    private const string Side = "(?<s>左|右|上|下)(边|半边|侧|半屏)?";
    private const string EnSide = "(?<s>left|right|top|bottom)( (side|half))?";
    [GeneratedRegex(@"^(把|将)?(?<a>.{1,30}?)(和|与|跟)(?<b>.{1,30}?)(左右)?(并排|分屏)(显示|摆放|放置|排列|放)?$|^(put|place|show|arrange) (?<a>.{1,30}?) and (?<b>.{1,30}?) side by side$", I)] private static partial Regex Pair();
    [GeneratedRegex(@"^(把|将)?(?<a>.{1,30}?)(放|移|移动)(到|在)" + Side + @"$|^(put|move|snap) (?<a>.{1,30}?) (to|on) (the )?" + EnSide + "$", I)] private static partial Regex Place();
    [GeneratedRegex(@"^(把|将)?(?<a>.{1,30}?)(窗口)?(?<w>最大化|最小化|还原)$|^(?<w>最大化|最小化|还原)(?<a>.{0,30})$|^(?<w>maximi[sz]e|minimi[sz]e|restore)( (?<a>.{1,30}))?$", I)] private static partial Regex Size();
    [GeneratedRegex(@"^(关闭|关掉)(?<a>.{1,30})$|^(把|将)(?<b>.{1,30}?)(关闭|关掉|关上)$|^close (?<a>.{1,30})$", I)] private static partial Regex Close();
    [GeneratedRegex(@"^(切换到|切到|切换至)(?<a>.{1,30})$|^switch to (?<a>.{1,30})$", I)] private static partial Regex Switch();
    [GeneratedRegex(@"^(当前|这个|此)?窗口$|^(this|the|the current|current)( window)?$|^window$|^它$|^it$", I)] private static partial Regex ThisWindow();

    /// <summary>“这个文件夹”“刚才打开的软件”“this folder”：说的是眼前的窗口，不是名称。“文件夹”可以不说“这个”。</summary>
    [GeneratedRegex(@"^((当前|现在|这个?|此|那个?|刚才|刚刚|刚|打开)+的?(这个|那个)?(?<k>文件夹|目录|磁盘|文件|文档|网页|页面|标签页|选项卡|软件|程序|应用|窗口)|(?<k>文件夹|标签页|选项卡))$|^((the|this|that|current) )+(?<k>folder|drive|file|document|page|tab|app|program|window)$", I)] private static partial Regex ThisThing();

    // ---- 磁盘。整句就是一个磁盘的名称，前面最多有“打开”“我的电脑”：“D盘”“打开：D 盘”“打开，D盘”“我的电脑D盘”“本地磁盘D”“D drive” ----
    private const string DriveWord = "(?<k>本地磁盘|本地硬盘|磁盘|硬盘|驱动器|盘符|local disk|disk|drive)";
    [GeneratedRegex(@"^((把|将)\s*)?((打开|开启|进入|显示|浏览|查看|看看|看一下|转到|切换到|去|open( up)?|go to|show( me)?)[\s:：,，、]*)?(一下|the\b)?\s*((我的|这台|此)?(电脑|计算机)(上|里面?|中)?的?|(文件)?资源管理器(里面?|中)?的?|(my computer|this pc)\b)?[\s:：,，、\\/]*(the\b\s*)?"
        + "(" + DriveWord + @"\s*[(（]?\s*(?<d>[a-z])\s*[:：]?\s*[)）]?\\?(盘|\s*drive)?|(?<d>[a-z])\s*[:：]?\s*(?<k>盘符?|磁盘|硬盘|驱动器|\s*drive|\s*disk)|(?<d>[a-z])\s*(?<k>[:：]\\?))\s*(打开)?$", I)] private static partial Regex Drive();

    // ---- 新开一个 ----
    [GeneratedRegex(@"^(再(次)?(打开|启动|开|新建|来)一?个|(再|重新|另外|另)?(新建|新开|另开)(一?个)?(新的)?|另外?再?(打开|启动|开)一?个|(打开|启动|开)(一?个)?(新的?|另一个|另外一个))\s*(?<t>.{0,60})$|^(open|launch|start|create)\s+((up )?(a|one) (new|second)|another|one more)\b\s*(?<t>.{0,60})$|^new\s+(?<t>.{1,60})$", I)] private static partial Regex OpenNew();

    // ---- 记录 ----
    [GeneratedRegex(@"^(?<in>(请?(在|到))?(刚才的?|这个|那个|当前)?记事本(里面?|中|上面?|内)\s*)?(把|将)?(?>记录下来|记录一下|记录下(?![午周雨雪个次月班])|记录(?!片|仪|员)|记下来|记一下|记下(?![午周个次月])|写下来|写下|写上|(?<ty>输入(?!法|框|设备|密码|验证码|的|了|过|成本|输出|量|端|源|速度|电压|信号|功率|流)|键入)|写(?=[:：])|(?<w>写))(?<c>\s*[:：]\s*)?[\s,，]*(?<t>.+)$|^(?<in>in (the )?notepad,?\s+)?(write down|note down|jot down|take a note|(?<ty>type(?!\s+(of|is|was|in|with|like)\b))|write(?=:))\b(?<c>:)?\s*(?<t>.+)$", I | RegexOptions.Singleline)] private static partial Regex Note();
    /// <summary>不是把原话写进去：要先查看、生成或继续做别的事，交给模型。写了冒号的，后面一定是原话。</summary>
    [GeneratedRegex(@"[?？]$|(吗|呢)$|这[个段句篇些]|那[个段句篇些]|选中|剪贴板|屏幕|网页|窗口|刚才|刚刚|以下|上面|然后|接着|并且|保存|发给|翻译|总结|哪里|哪儿|哪个|哪些|什么|怎么|如何|为什么|多少|几[个点时]|^(一下)?.{0,8}[的天在前](天气|日期|时间|温度|气温|价格|股价|汇率|新闻|内容)$|^一?(首|篇|段|封|份|个)|\b(this|that|the (screen|page|window|selection|current)|then|summary|translate)\b|^(a|an) (poem|letter|story|email|summary|note)\b", I)] private static partial Regex NotLiteral();

    /// <summary>“输入你好到搜索框”“输入我的邮箱”：说了写在哪里，或者要先知道内容，交给模型。</summary>
    [GeneratedRegex(@"(到|进|在)[^，。,]{0,14}(框|栏|里面?|中|上面?|窗口|页面|文档|单元格)$|\b(in|into|on)\s+(the|this|that|my)\b[^,.]{0,30}$|我的|你的|密码|验证码|\b(my|your|password|passcode)\b", I)] private static partial Regex Somewhere();
    /// <summary>“输入你好然后按回车”。</summary>
    [GeneratedRegex(@"[\s,，。]*(然后|接着|并且|并|再)\s*(按|敲|点)(一下|下)?\s*(回车键?|enter键?)[。.]?$|[\s,]*\b(and then|then|and)\s+(press|hit)\s+(the\s+)?(enter|return)( key)?[.]?$", I)] private static partial Regex ThenEnter();

    // ---- 按键 ----
    [GeneratedRegex(@"^(连续)?(按|敲)(?<n>[一两二三四五六七八2-8]\s*[下次遍])\s*(?<k>.{1,24})$|^(按下(?!箭头|方向|翻页|键$)|按|敲下|敲|摁)(一下)?\s*(?<k>.{1,24}?)(?<n>[一两二三四五六七八2-8]\s*[下次遍])?$|^(press|hit)\s+(the\s+)?(?<k>.{1,24}?)(\s+key)?(\s+(?<n>twice|two times|three times|[2-8] times))?$", I)] private static partial Regex PressKey();
    [GeneratedRegex(@"\s*(?:加上?|和|\+|-|plus)\s*|\s+", I)] private static partial Regex KeyGap();
    private static readonly Dictionary<string, string> KeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["回车"] = "enter", ["空格"] = "space", ["退格"] = "backspace", ["删除键"] = "delete", ["退出键"] = "esc", ["制表"] = "tab", ["上"] = "up", ["下"] = "down", ["左"] = "left", ["右"] = "right",
        ["向上"] = "up", ["向下"] = "down", ["向左"] = "left", ["向右"] = "right", ["上箭头"] = "up", ["下箭头"] = "down", ["左箭头"] = "left", ["右箭头"] = "right", ["上方向"] = "up", ["下方向"] = "down", ["左方向"] = "left", ["右方向"] = "right",
        ["上翻页"] = "pageup", ["下翻页"] = "pagedown", ["向上翻页"] = "pageup", ["向下翻页"] = "pagedown", ["行首"] = "home", ["行尾"] = "end", ["控制"] = "ctrl", ["control"] = "ctrl", ["return"] = "enter", ["escape"] = "esc", ["徽标"] = "win", ["windows"] = "win",
        ["spacebar"] = "space", ["space bar"] = "space", ["up arrow"] = "up", ["down arrow"] = "down", ["left arrow"] = "left", ["right arrow"] = "right", ["page up"] = "pageup", ["page down"] = "pagedown",
    };

    // ---- 鼠标 ----
    private const string Mouse = "(鼠标(指针|箭头|光标)?|指针)";
    [GeneratedRegex("^(把|将|让)?" + Mouse + @"\s*((移动?|挪|放|走|滑)(动)?(到|至|在|去)|到|去)\s*(屏幕|桌面)?的?(最)?(?<p>左上|右上|左下|右下|左|右|上|下|正?中间?|正?中央|正?中心|顶|底)(角|边|面|侧|方|部|端|边上|角上)?(的?位置|去)?$|^(移动?|挪)(动)?" + Mouse + @"(到|至)\s*(屏幕|桌面)?的?(最)?(?<p>左上|右上|左下|右下|左|右|上|下|正?中间?|正?中央|正?中心|顶|底)(角|边|面|侧|方|部|端)?$"
        + @"|^(move|put) (the |my )?(mouse|cursor|pointer)( pointer| cursor)? to (the )?(far )?(?<p>(top|upper|bottom|lower)[ -](left|right)|left|right|top|bottom|center|centre|middle)( (side|corner|edge|half))?( of (the |my )?screen)?$", I)] private static partial Regex MouseTo();
    private const string Step = @"(?<n>一?点点儿?|一?点儿?|一?些|一?下|少许|很?多一?点?儿?|(?<x>\d{1,4}|[一二两三四五六七八九十百]{1,4})\s*个?像素(点)?)";
    [GeneratedRegex("^(把|将|让)?" + Mouse + @"\s*(再)?((移动?|挪)?(往|向|朝)(?<d>左|右|上|下)(边|面|方)?(再)?(移动?|挪动?|走|滑动?)?|(?<d>左|右|上|下)移动?|(移动?|挪动?)?(?<d>左|右|上|下)(?=一?[点些])|(移动?|挪动?)?到(?<d>左|右|上|下)(边|面|方)?(?=一?[点些]))" + Step + "?$"
        + @"|^move (the |my )?(mouse|cursor|pointer)( pointer| cursor)? (to the )?(?<d>left|right|up|down)( (by )?(?<n>a (little )?bit|a little|slightly|a lot|(?<x>\d{1,4}) pixels?))?$", I)] private static partial Regex MouseBy();

    [GeneratedRegex(@"^(用|在)浏览器(里|中|上)?(搜索|搜一下|搜|查一下|查)\s*(?<q>.+)$|^(百度|必应|谷歌)(搜索|搜一下|搜|一下)\s*(?<q>.+)$|^(google|bing) (?<q>.+)$|^search (the web|the browser|online) for (?<q>.+)$", I)] private static partial Regex Search();
    /// <summary>没有写“用浏览器”的“搜索 …”“搜一下 …”，也直接打开搜索网址。</summary>
    [GeneratedRegex(@"^(上网|网上)?(搜索一下|搜索|搜一下|搜搜|搜一搜)[\s:：]*(?<q>.+)$|^search (for )?(?<q>.+)$", I)] private static partial Regex PlainSearch();
    /// <summary>要找的是电脑里的东西，搜索之后还有别的要求，或“搜索引擎”这样的名称：交给模型。</summary>
    [GeneratedRegex(@"^搜索(量|引擎|结果|记录|历史|框|栏)|这[个篇段页份张]|那[个篇段页份张]|当前|选中|本地|本机|(文件夹?|文档|桌面|电脑|[a-z]\s*盘|邮箱|邮件|聊天记录|微信|记事本|窗口|页面|网页|表格|相册)(里|中|上|内)|[，,;；\n]|然后|接着|并且|并?(告诉我|总结|整理成|发给|发到|保存到|写到|写进|写在)|再(把|给|告|总|整|发|写)|\.\w{2,4}$|\b(this|that|my|the) (page|file|folder|documents?|computer|pc|desktop|window|e-?mails?|inbox|text)\b|\b(files?|folders?)$|\b(then|and (tell|send|save|summari[sz]e|write|open|copy))\b", I)] private static partial Regex NotJustSearch();
    [GeneratedRegex(@"^(打开|启动|开启|运行)\s*(一?个)?(?<k>文件夹|文件|软件|应用|程序|网站|网页|网址)?\s*(?<t>.{1,290})$|^(open|launch|start|run)\s+(up\s+)?(the\s+)?(?<k>file|folder|app|website)?\s*(?<t>.{1,290})$", I)] private static partial Regex Open();
    [GeneratedRegex(@"^(https?://\S+|([a-z0-9][a-z0-9\-]*\.)+(com|cn|org|net|edu|gov|io|ai|dev|app|co|me|tv|info|uk|jp|de|fr|au|ca|hk|tw|xyz|site|top)(:\d+)?(/\S*)?)$", I)] private static partial Regex Address();
    [GeneratedRegex(@"\s*(软件|应用|程序|窗口|网站|\s(app|window|website))$", I)] private static partial Regex Kind();

    private WindowRef? Window(string name)
    {
        name = Kind().Replace(name.Trim(), "");
        if (name.Length == 0) return null;
        return apps.Names(name).Select(n => (findWindow is null ? WindowService.Find(n) : findWindow(n))).FirstOrDefault(w => w is not null);
    }

    private static DirectPlan One(string title, string tool, object args) => new(title, [new(tool, args)], []);
    private string T(string key, params object[] args) => text.Format("engine.direct." + key, args);

    /// <summary>打开磁盘。盘符不存在时也从这里走，由 open_file 说明原因，不交给模型。</summary>
    private DirectPlan? OpenDrive(string s, bool another = false)
    {
        if (Drive().Match(s) is not { Success: true } m) return null;
        char d = char.ToUpperInvariant(m.Groups["d"].Value[0]);
        return One(T("drive", d), "open_file", another ? new { path = d + @":\", @new = true } : new { path = d + @":\" });
    }

    /// <summary>“再打开一个记事本”“新建记事本”。没有说是什么时，指刚才操作的那个软件。认不出名称的交给模型。</summary>
    private DirectPlan? Another(string s)
    {
        if (OpenNew().Match(s) is not { Success: true } m) return null;
        var name = Kind().Replace(m.Groups["t"].Value.Trim().Trim('“', '”', '"', '「', '」'), "").Trim();
        if (name.Length == 0)
        {
            if (desk?.Current() is not { Process.Length: > 0 } w) return null;
            name = w.Process;
        }
        if (OpenDrive(name, true) is { } drive) return drive;
        if (files.Folder(name) is { } folder) return One(T("open_new", name), "open_file", new { path = folder, @new = true });
        return apps.Find(name, out bool exact) is [var app, ..] && exact ? One(T("open_new", app.Name), "open_app", new { name = app.Name, @new = true }) : null;
    }

    /// <summary>
    /// “记录”“记下”写进刚才的记事本，没有打开的记事本时交给模型。“输入”“键入”“type”只在当前窗口是记事本，或说了“在记事本里”时写进记事本，其他时候写到当前窗口的光标处。
    /// </summary>
    private DirectPlan? WriteNote(string said)
    {
        if (Note().Match(said) is not { Success: true } m) return null;
        var words = m.Groups["t"].Value.Trim();
        // 语音识别会在句末加句号；内容里还有别的句子时保留
        if (words.IndexOf('。') == words.Length - 1) words = words.TrimEnd('。');
        bool literal = m.Groups["c"].Success, type = m.Groups["ty"].Success, there = m.Groups["in"].Success, enter = false;
        if (type && ThenEnter().Match(words) is { Success: true } e) (words, enter) = (words[..e.Index].Trim(), true);
        if (words.Length == 0 || !literal && NotLiteral().IsMatch(words) || m.Groups["w"].Success && !m.Groups["in"].Success) return null;
        // “输入错了”“记录丢了”“type something”是随口说的，不是要写的内容
        if (!literal && WriteRules.Of(words, type || m.Groups["w"].Success) != Remark.None) return null;
        if (type && !literal && Somewhere().IsMatch(words)) return null;
        if (type && !there)
        {
            if (desk?.Current() is not { } now) return null;
            if (!now.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)) return One(T("type", Cut(words)), "act", new { observation = 0, actions = enter ? new object[] { new { type = "type", text = words }, new { type = "keys", keys = "enter" } } : [new { type = "type", text = words }] });
        }
        if (enter && desk?.Notes() is not null)
            return new(T("note", Cut(words)), [new("note", new { text = words }), new("act", new { observation = 0, actions = new[] { new { type = "keys", keys = "enter" } } })], []);
        return desk?.Notes() is null ? null : One(T("note", Cut(words)), "note", new { text = words });
    }

    private static string Cut(string s) => s.Length > 20 ? s[..20] + "…" : s;

    /// <summary>“按回车”“按 Ctrl+S”“按两下退格”“press enter”。认不出的键交给模型。</summary>
    private static DirectPlan? Press(string s)
    {
        if (PressKey().Match(s) is not { Success: true } m) return null;
        var name = m.Groups["k"].Value.Trim();
        // “按左键”说的是鼠标；“按确定”“按取消”多半是屏幕上的按钮，都要先看屏幕
        if (name is "左键" or "右键" or "中键") return null;
        static string Key(string k) => KeyNames.TryGetValue(k, out var whole) ? whole : k.Length > 1 && k.EndsWith('键') ? KeyNames.GetValueOrDefault(k[..^1], k[..^1]) : k;
        var keys = Key(name);
        if (keys == name || !KeyChord.TryParse(keys, out _)) keys = string.Join('+', KeyGap().Split(name).Where(k => k.Length > 0).Select(Key));
        if (!KeyChord.TryParse(keys, out _)) return null;
        var n = m.Groups["n"].Value.TrimEnd('下', '次', '遍', ' ').ToLowerInvariant();
        int times = n switch { "" or "一" => 1, "twice" => 2, _ when n.StartsWith("two") => 2, _ when n.StartsWith("three") => 3, _ when char.IsAsciiDigit(n[0]) => n[0] - '0', _ => Math.Max(1, Number(n)) };
        return new(s, [new("act", new { observation = 0, actions = Enumerable.Repeat(new { type = "keys", keys }, times) })], []);
    }

    /// <summary>“鼠标移到左边”“鼠标往下一点”。只移动，不点击，也不用看屏幕。</summary>
    private static DirectPlan? MoveMouse(string s)
    {
        DirectPlan Move(object how) => new(s, [new("act", new { observation = 0, actions = new[] { how } })], []);
        if (MouseTo().Match(s) is { Success: true } m)
        {
            var p = m.Groups["p"].Value.ToLowerInvariant().Replace('-', ' ').Replace("upper", "top").Replace("lower", "bottom");
            return Move(new
            {
                type = "move",
                to = p switch
                {
                    "左上" or "top left" => "top_left", "右上" or "top right" => "top_right", "左下" or "bottom left" => "bottom_left", "右下" or "bottom right" => "bottom_right",
                    "左" or "left" => "left", "右" or "right" => "right", "上" or "顶" or "top" => "top", "下" or "底" or "bottom" => "bottom", _ => "center",
                },
            });
        }
        if (MouseBy().Match(s) is not { Success: true } b) return null;
        int step = b.Groups["x"].Success ? Number(b.Groups["x"].Value) : b.Groups["n"].Value.ToLowerInvariant() switch { "" => 150, var n when n.Contains('多') || n == "a lot" => 300, _ => 80 };
        if (step <= 0) return null;
        return b.Groups["d"].Value.ToLowerInvariant() switch
        {
            "左" or "left" => Move(new { type = "move", dx = -step }), "右" or "right" => Move(new { type = "move", dx = step }),
            "上" or "up" => Move(new { type = "move", dy = -step }), _ => Move(new { type = "move", dy = step }),
        };
    }

    public DirectPlan? Match(string input) => MatchPlain(input) ?? (IntentRules.Plain(input) is { Length: > 0 } plain && plain != input ? MatchPlain(plain) : null);

    private DirectPlan? MatchPlain(string input)
    {
        if (WriteNote(Gaps().Replace(Polite().Replace(input.Trim(), "", 1), "")) is { } note) return note;
        var s = input.Trim().TrimEnd('。', '.', '!', '！', '~', ' ', ',', '，');
        s = Polite().Replace(s, "", 1);
        for (int i = 0; i < 3; i++) s = Tail().Replace(s, "").TrimEnd(' ', ',', '，');
        if (s.Length == 0 || s.Length > (s.Contains(@":\") ? 300 : 140)) return null; // 完整路径可以更长

        if (OpenDrive(Gaps().Replace(s, "")) is { } drive) return drive;

        // 搜索词可以包含任何文字，所以先于“有没有别的要求”的检查
        var q = Search().Match(s);
        if (!q.Success && !NotJustSearch().IsMatch(s)) q = PlainSearch().Match(s);
        if (q.Success)
        {
            var words = q.Groups["q"].Value.Trim();
            var url = settings.Get(EngineKeys.SearchUrl, "https://www.bing.com/search?q={0}");
            if (!url.Contains("{0}") || !url.StartsWith("https://", StringComparison.Ordinal)) url = "https://www.bing.com/search?q={0}";
            return One(T("search", words), "open_url", new { url = url.Replace("{0}", Uri.EscapeDataString(words)) });
        }
        if (!s.Contains(@":\")) s = Gaps().Replace(s, "");
        if (Unmute().IsMatch(s)) return One(T("unmute"), "volume", new { action = "unmute" });
        if (Complex().IsMatch(s)) return null;
        if ((MoveMouse(s) ?? Press(s)) is { } hand) return hand;
        if (ShutDown().IsMatch(s)) return One(T("shutdown"), "power", new { action = "shutdown" });
        if (Restart().IsMatch(s)) return One(T("restart"), "power", new { action = "restart" });
        if (VolumeSet().Match(s) is { Success: true } v && Number(v.Groups["n"].Value) is >= 0 and <= 100 and var n) return One(T("volume", n), "volume", new { action = "set", value = n });
        if (VolumeUp().IsMatch(s)) return One(T("volume_up"), "volume", new { action = "up" });
        if (VolumeDown().IsMatch(s)) return One(T("volume_down"), "volume", new { action = "down" });
        if (Mute().IsMatch(s)) return One(T("mute"), "volume", new { action = "mute" });
        if (Scroll().Match(s) is { Success: true } sc)
        {
            bool down = sc.Groups["d"].Value.ToLowerInvariant() is "下" or "down", page = sc.Groups["a"].Value is var a && (a.Contains('页') || a.Contains('屏') || a.Contains("page", StringComparison.OrdinalIgnoreCase));
            return One(T(down ? "scroll_down" : "scroll_up"), "act", new { observation = 0, actions = new[] { new { type = "scroll", dy = (down ? 1 : -1) * (page ? 8 : 3) } } });
        }
        if (Edit().Match(s) is { Success: true } e)
        {
            var key = new[] { "c", "v", "x", "a", "z", "y" }.First(k => e.Groups[k].Success);
            return One(s, "act", new { observation = 0, actions = new[] { new { type = "keys", keys = "ctrl+" + key } } });
        }
        return Windows(s) ?? Another(s) ?? OpenSomething(s);
    }

    /// <summary>0 到 100 的数字，也可以是“五十”“二十五”“一百”；不是时为 -1。</summary>
    private static int Number(string s)
    {
        if (s.Length > 1 && s[^1] == '百' && Number(s[..^1]) is > 0 and < 10 and var hundreds) return hundreds * 100;
        if (int.TryParse(s, out var n)) return n;
        if (s is "百" or "一百") return 100;
        static int Digit(string d) => d.Length == 1 ? "零一二三四五六七八九".IndexOf(d == "两" ? '二' : d[0]) : -1;
        if (s.Split('十') is not [var tens, var ones]) return Digit(s);
        int a = tens.Length == 0 ? 1 : Digit(tens), b = ones.Length == 0 ? 0 : Digit(ones);
        return a < 1 || b < 0 || b == 0 && ones.Length > 0 ? -1 : a * 10 + b;
    }

    private static readonly string[] BasicZh =
    [
        "静音", "取消静音", "声音大一点", "声音小一点", "调大音量", "调小音量", "向上滚动", "向下滚动", "上一页", "下一页", "向上翻页", "向下翻页",
        "复制", "复制选中的内容", "粘贴", "粘贴到这里", "剪切", "全选", "撤销", "重做", "最大化", "最小化", "还原窗口", "关闭窗口", "关闭当前窗口",
        "把窗口放到左边", "把窗口放到右边", "再打开一个记事本", "新建记事本", "关机", "关闭电脑", "重启电脑", "打开下载", "打开桌面", "打开文档", "打开图片",
        "鼠标移到左边", "鼠标移到右边", "鼠标移到上面", "鼠标移到下面", "鼠标移到中间", "鼠标移到左上角", "鼠标移到右上角", "鼠标移到左下角", "鼠标移到右下角",
        "鼠标往左一点", "鼠标往右一点", "鼠标往上一点", "鼠标往下一点", "鼠标往左移", "鼠标往右移", "鼠标往上移", "鼠标往下移",
        "按回车", "按空格", "按退格", "按退出键", "按上箭头", "按下箭头", "音量能不能调低一点", "音量能不能调高一点", "声音能小一点吗", "声音能大一点吗",
    ];
    private static readonly string[] BasicEn =
    [
        "mute", "unmute", "volume up", "volume down", "turn up the volume", "turn down the volume", "scroll up", "scroll down", "scroll up a page", "scroll down a page",
        "copy", "copy this", "paste", "paste here", "cut", "select all", "undo", "redo", "maximize this window", "minimize this window", "restore this window", "close this window",
        "move this window to the left", "move this window to the right", "shut down the computer", "restart the computer", "open downloads", "open desktop", "open documents", "open pictures",
        "move the mouse to the left side", "move the mouse to the right side", "move the mouse to the top", "move the mouse to the bottom", "move the mouse to the center", "move the mouse to the top left", "move the mouse to the bottom right",
        "move the mouse left a bit", "move the mouse right a bit", "move the mouse up a bit", "move the mouse down a bit", "press enter", "press space", "press backspace", "press escape",
    ];
    private static readonly string[] TensZh = ["零", "十", "二十", "三十", "四十", "五十", "六十", "七十", "八十", "九十", "一百"];

    /// <summary>
    /// 不用模型也能执行的常用说法，给本机语音识别作词表。每一句都能通过 Match，识别到的原文直接作为要求提交，确认规则和其他要求相同。
    /// 第一次调用要读软件列表，不要在界面线程中调用。
    /// </summary>
    public IReadOnlyList<string> Phrases(bool english)
    {
        var all = (english ? BasicEn : BasicZh)
            .Concat(Enumerable.Range(0, 11).Select(i => english ? $"set the volume to {i * 10} percent" : "音量调到" + (i == 0 ? "零" : "百分之" + TensZh[i])))
            .Concat(files.Drives.SelectMany(d => english ? new[] { $"{d} drive", $"open {d} drive", $"open the {d} drive", $"open drive {d}" } : [$"{d}盘", $"打开{d}盘", $"打开我的电脑{d}盘", $"本地磁盘{d}", $"打开本地磁盘{d}"]))
            .Concat(apps.All.Where(n => n.Length is > 1 and <= 40).Select(n => (english ? "open " : "打开") + n));
        // 这几句要看当时打开了什么窗口，说出来时再判断
        string[] here = english ? ["close this folder", "close the folder"] : ["关闭这个文件夹", "关闭文件夹", "把这个文件夹关掉"];
        return [.. all.Distinct(StringComparer.OrdinalIgnoreCase).Where(s => Match(s) is { Options.Count: 0 }), .. here];
    }

    private static string SideOf(string s) => s.ToLowerInvariant() switch { "左" or "left" => "left", "右" or "right" => "right", "上" or "top" => "top", _ => "bottom" };

    private DirectPlan? Windows(string s)
    {
        if (Pair().Match(s) is { Success: true } p && Window(p.Groups["a"].Value) is { } a && Window(p.Groups["b"].Value) is { } b && a.Hwnd != b.Hwnd)
            return new(T("pair", a.Title, b.Title), [new("window", new { action = "left", window = a.Title }), new("window", new { action = "right", window = b.Title, beside = a.Title })], []);

        DirectPlan? On(string name, string action)
        {
            if (name.Length == 0 || ThisWindow().IsMatch(name)) return One(text["core.window." + action], "window", new { action });
            if (ThisThing().Match(name) is { Success: true } this_) return OnThis(this_.Groups["k"].Value.ToLowerInvariant(), action);
            return Window(name) is { } w ? One($"{text["core.window." + action]} {w.Title}", "window", new { action, window = w.Title }) : null;
        }
        if (Place().Match(s) is { Success: true } m) return On(m.Groups["a"].Value.Trim(), SideOf(m.Groups["s"].Value));
        if (Size().Match(s) is { Success: true } z)
        {
            var w = z.Groups["w"].Value.ToLowerInvariant();
            return On(z.Groups["a"].Value.Trim(), w is "最大化" || w.StartsWith("maxi") ? "maximize" : w is "最小化" || w.StartsWith("mini") ? "minimize" : "restore");
        }
        if (Close().Match(s) is { Success: true } c)
        {
            // “把灯关掉”“把门关上”可能是旁人说的，不能按名称去找窗口
            if (c.Groups["b"].Success && c.Groups["b"].Value.Trim() is var it && !ThisWindow().IsMatch(it) && !ThisThing().IsMatch(it)) return null;
            return On((c.Groups["b"].Success ? c.Groups["b"] : c.Groups["a"]).Value.Trim(), "close");
        }
        if (Switch().Match(s) is { Success: true } sw && Window(sw.Groups["a"].Value) is { } to) return One(T("switch", to.Title), "window", new { action = "activate", window = to.Title });
        return null;
    }

    /// <summary>
    /// 对眼前的窗口操作。“文件夹”只认资源管理器的窗口：先看刚才操作的，再看最上层的，不会错关别的软件。
    /// 关闭文件夹、文件和标签页时，窗口里还有别的标签页就保留它们。
    /// </summary>
    private DirectPlan? OnThis(string kind, string action)
    {
        var title = text["core.window." + action];
        var now = desk?.Current();
        bool close = action == "close";
        static bool Folder(WindowRef w) => w.ClassName is "CabinetWClass" or "ExploreWClass";
        switch (kind)
        {
            case "文件夹" or "目录" or "磁盘" or "folder" or "drive":
                if (now is not null && Folder(now)) return One($"{title} {now.Title}", "window", close ? new { action, tab = true } : new { action });
                if (desk?.All().FirstOrDefault(w => Folder(w) && !w.Minimized) is not { } top) return null;
                return One($"{title} {top.Title}", "window", close ? new { action, window = top.Title, tab = true } : new { action, window = top.Title });
            case "网页" or "页面" or "标签页" or "选项卡" or "page" or "tab" when close:
                if (now is null) return null;
                if (Browsers.Is(now.Process)) return One(T("close_tab"), "act", new { observation = 0, actions = new[] { new { type = "keys", keys = "ctrl+w" } } });
                return kind is "标签页" or "选项卡" or "tab" && (Folder(now) || now.Process.Equals("notepad", StringComparison.OrdinalIgnoreCase)) ? One(T("close_tab"), "window", new { action, tab = true }) : null;
            case "文件" or "文档" or "file" or "document" when close: return now is null || Folder(now) ? null : One($"{title} {now.Title}", "window", new { action, tab = true });
            default: return now is null ? null : One($"{title} {now.Title}", "window", new { action });
        }
    }

    private DirectPlan? OpenSomething(string s)
    {
        if (Open().Match(s) is not { Success: true } m) return null;
        var kind = m.Groups["k"].Value.ToLowerInvariant();
        var name = m.Groups["t"].Value.Trim().Trim('“', '”', '"', '「', '」', '《', '》');
        if (name.Length == 0) return null;
        // “文件资源管理器”“应用商店”是软件的名称，不是“文件：资源管理器”
        if (m.Groups["k"].Success && apps.Find(s[m.Groups["k"].Index..], out var whole) is [var named, ..] && whole) return One(T("open", named.Name), "open_app", new { name = named.Name });
        bool web = kind is "网站" or "网页" or "网址" or "website", onlyFile = kind is "文件" or "文件夹" or "file" or "folder", onlyApp = kind is "软件" or "应用" or "程序" or "app";
        if (Address().IsMatch(name)) return One(T("open", name), "open_url", new { url = name.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? name : "https://" + name });
        if (web) return null;

        DirectOption App(AppEntry a) => new(a.Name, new("open_app", new { name = a.Name }));
        DirectOption File(string f) => new($"{Path.GetFileName(f)}（{Path.GetFileName(Path.GetDirectoryName(f))}）", new("open_file", new { path = f }));
        if (!onlyApp)
        {
            if (Path.IsPathFullyQualified(name)) return !name.StartsWith(@"\\") && !name.StartsWith("//") && Path.Exists(name) ? One(T("open", Path.GetFileName(name.TrimEnd('\\'))), "open_file", new { path = name }) : null;
            if (files.Folder(name) is { } folder) return One(T("open", name), "open_file", new { path = folder });
        }
        var short_ = Kind().Replace(name, "");
        bool sameApp = false, sameFile = false;
        var foundApps = onlyFile ? [] : apps.Find(short_.Length > 0 ? short_ : name, out sameApp).Select(App).ToList();
        if (sameApp) return One(T("open", foundApps[0].Text), foundApps[0].Step.Tool, foundApps[0].Step.Args);
        var foundFiles = onlyApp ? [] : files.Find(name, out sameFile).Select(File).ToList();
        var options = sameFile ? foundFiles : [.. foundApps, .. foundFiles];
        return options.Count switch
        {
            0 => null,
            1 => One(T("open", options[0].Text), options[0].Step.Tool, options[0].Step.Args),
            _ => new(T("choose", name), [], [.. options.Take(8)]),
        };
    }

    /// <summary>输入条的建议：能直接执行的操作和名称开头相同的软件。</summary>
    public IReadOnlyList<DirectPlan> Suggest(string input, int max = 4)
    {
        var s = input.Trim();
        if (s.Length is 0 or > 60) return [];
        var list = new List<DirectPlan>();
        if (Match(s) is { } p)
        {
            if (p.Options.Count == 0) list.Add(p);
            else list.AddRange(p.Options.Select(o => new DirectPlan(T("open", o.Text), [o.Step], [])));
        }
        var name = Open().Match(s) is { Success: true } m ? m.Groups["t"].Value : s;
        list.AddRange(apps.StartingWith(name, max).Select(a => One(T("open", a.Name), "open_app", new { name = a.Name })));
        return [.. list.DistinctBy(x => x.Title).Take(max)];
    }
}
