using System.Text.RegularExpressions;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Engine.Tasks;

/// <summary>
/// Command：要求操作电脑或完成一件事；Question：提问，只能查看；Chatter：与电脑无关的话；Unsure：规则判断不了，由模型先判断。
/// </summary>
public enum Intent { Command, Question, Chatter, Unsure }

/// <summary>
/// 区分命令话语和非命令话语。规则只在有把握时下结论；语音中没有把握的，闸门在模型确认是命令之前不放行操作。
/// </summary>
public static partial class IntentRules
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Verb = "记录(?!片|仪|员)|记下|记一下|打开|关闭|关掉|关上|启动|运行|切换|切到|最大化|最小化|还原|点击|点一下|点开|单击|双击|右键|输入|填写|填入|填上|写入|写到|写在|键入|复制|粘贴|剪切|保存|另存|删除|删掉|发送|发给|发到|回复|转发|新建|创建|添加|加上|移动|移到|拖动|拖到|放到|滚动|往下|往上|向下|向上|翻到|翻译|搜索|搜一下|查找|查一下|找到|找一下|找出|下载|上传|安装|卸载|播放|暂停|调大|调小|调高|调低|调到|设置|设为|改成|改为|修改|整理|重命名|截图|排列|全选|撤销|刷新|返回|登录|提交|导出|导入|打印|转换|替换|选中|选择|勾选|勾上|取消勾选|写上|写下|退出|总结|概括|检查|看一下|看看|读一下|解释|标出|提醒|关机|重启|锁定|静音";
    private const string EnVerb = "open|close|launch|start|run|switch|maximi[sz]e|minimi[sz]e|restore|click|double[- ]click|right[- ]click|type|enter|fill|write|copy|paste|cut|save|delete|remove|send|reply|forward|create|add|move|drag|scroll|translate|search|find|look up|download|upload|install|uninstall|play|pause|turn|set|change|edit|rename|arrange|select|undo|redo|refresh|go to|go back|submit|export|import|print|convert|replace|quit|summari[sz]e|check|explain|show me|remind|mute|unmute|restart|shut down|put|make";

    [GeneratedRegex(@"^(omnipilot|嘿|喂|hey|ok|okay|好的?|那|那么|现在|然后|接着|再|顺便|麻烦你?|请你?|帮我|帮忙|给我|替我|你|把它|please|now|then|and|also|just|[\s,，。、])+", I)] private static partial Regex Lead();
    [GeneratedRegex(@"^(我|咱|我们)?(现在|今天|暂时|还)?(不想|不要|别|先别|先不|不用|不需要|没必要|不打算|不准备)|^(i )?(don'?t|do not|never|no need to|won'?t)\b", I)] private static partial Regex Negative();
    [GeneratedRegex(@"^(嗯|啊|哦|噢|呃|额|哈|呵|嘿|是|对|好|行|的|了|吧|呀|哎|唉|谢谢你?|再见|拜拜|没事|没关系|算了|知道了|明白了?|ok|okay|yeah|yep|yes|uh|um|hmm+|mm+|oh|ah|thanks|thank you|bye|right|sure|never ?mind|[\s,，。.!！、])+$", I)] private static partial Regex Filler();
    [GeneratedRegex(@"^(他|她|他们|她们|老板|同事|朋友|我妈|我爸|我老婆|我老公|昨天|前天|上周|上次|刚才|刚刚|之前|以前|小时候|我昨天|我刚才|我刚刚|我上次|我之前)[^?？]*(了|过|的|啊|呢)?$|^(he|she|they|my (boss|friend|wife|husband|mom|dad|colleague)|yesterday|last (week|night|time)|i (was|went|had|did|already))\b[^?]*$", I)] private static partial Regex Story();
    [GeneratedRegex(@"^(你)?(能不能|能否|可不可以|可以|能|会不会)?(请|帮我|给我|替我|把|将)|^(can|could|would|will) you\s+(please\s+)?(" + EnVerb + @")\b|^i('d like you to| want you to| need you to)\b|^我(想要|需要|想|要)(你|让你|" + Verb + ")", I)] private static partial Regex Asking();
    [GeneratedRegex(@"[?？]$|(吗|呢|么)[。.]?$|怎么|怎样|如何|为什么|为啥|什么|哪个|哪里|哪些|哪儿|是谁|谁是|多少|多久|多长时间|几点|几个|是不是|有没有|对不对|会不会|^(what|why|how|who|whose|when|where|which|is|are|was|were|does|do|did|has|have|should|may|can i|could i)\b", I)] private static partial Regex Asks();
    [GeneratedRegex("^(把|将)|^(" + Verb + ")(?!了|过|的)|^(" + EnVerb + @")\b", I)] private static partial Regex Starts();
    [GeneratedRegex("^(" + Verb + ")(了|过|的)", I)] private static partial Regex Past();
    [GeneratedRegex(@"^(停|停止|停下来?|快停|停止操作|停止任务|别动了?|stop|stop it|halt|abort)[。.!！]*$", I)] private static partial Regex Stops();

    /// <summary>“停”“stop”等，要立即停止屏幕操作。</summary>
    public static bool IsStop(string text) => Stops().IsMatch(text.Trim());

    // ---- 是不是电脑上的事。麦克风会听到旁人说“关上门”“把灯打开”，只有动词时不能当作命令 ----
    [GeneratedRegex(@"搜索|搜一下|截图|截屏|双击|单击|点击|右键|最大化|最小化|重命名|下载|上传|另存|全选|勾选|键入|输入|撤销|卸载|\b(search (for|the web)|google|screenshot|(double[- ]|right[- ])?click|scroll|maximi[sz]e|minimi[sz]e|rename|download|upload|uninstall|undo|redo|translate)\b", I)] private static partial Regex ComputerVerb();
    [GeneratedRegex(@"窗口|网页|网站|网址|链接|浏览器|软件|程序|应用|文件|文档|目录|桌面|表格|单元格|幻灯片|图片|照片|视频|音乐|邮件|邮箱|消息|标签页|页面|按钮|菜单|输入框|文本框|搜索框|对话框|地址栏|任务栏|标题|文章|文字|正文|内容|字体|字号|段落|句子|代码|光标|鼠标|键盘|剪贴板|电脑|屏幕|音量|声音|亮度|蓝牙|网络|无线网|设置|插件|记事本|计算器|资源管理器|微信|钉钉|飞书|英文|中文|[这那一]段|[这那一]句|第.{1,3}[行列段页格]", I)] private static partial Regex ComputerThing();
    /// <summary>中文里夹着的英文多半是软件名或文件名，例如“打开 Chrome”。</summary>
    [GeneratedRegex(@"\p{IsCJKUnifiedIdeographs}.*[A-Za-z]{2}|[A-Za-z]{2}.*\p{IsCJKUnifiedIdeographs}")] private static partial Regex LatinName();
    [GeneratedRegex(@"\b(files?|folders?|documents?|e-?mails?|browser|tabs?|web ?sites?|web ?pages?|links?|apps?|applications?|programs?|desktop|screen|menus?|buttons?|text ?box|paragraph|sentence|title|cells?|spreadsheet|slides?|volume|mouse|cursor|clipboard|computer|laptop|pc|settings|notepad|calculator|excel|powerpoint|chrome|edge|wechat|outlook)\b|\b(this|that|the|selected) (text|page|article)\b|\b(this|that|these|current|active|all) windows?\b", I)] private static partial Regex ComputerThingEn();
    /// <summary>要用手做的事和别的电器：“把手机屏幕关掉”“把文件拿给我”里虽然有电脑上的词，也不算。</summary>
    [GeneratedRegex(@"拿|递给|搬|擦(?!除)|扔|洗|晾|扫地|打扫|收拾|挂(在|到)墙|端(来|上来|过来|走)|(?<![发传转寄])给(我|你|他|她)[吧。！]?$|快递|外卖|手机|电视|空调|冰箱|洗衣机|微波炉|风扇|灯|窗户|窗帘|房门|大门|车门|车窗|柜子|抽屉|黑板|墙上|\b(doors?|lights?|lamp|car|fridge|tv|phone|drawer|curtains?|package|parcel|bring|hand (me|him|her)|pick up)\b", I)] private static partial Regex ByHand();

    private static bool OnComputer(string s) => !ByHand().IsMatch(s)
        && (ComputerVerb().IsMatch(s) || ComputerThing().IsMatch(s) || ComputerThingEn().IsMatch(s) || LatinName().IsMatch(s));

    // ---- 对象说在前面的请求：“音量能不能调低一点？”“记事本能关一下吗？”“声音能小一点吗”。虽然是问句，但是在要求操作 ----
    private const string More = "(一?点点?儿?|一?些)";
    /// <summary>动词后面只能是“一下”“一点”“到……”这样的补充。后面还有别的东西（“Excel 能不能打开 csv 文件”）是在问能力。only：说的不一定是电脑上的事，要看前面的对象。</summary>
    [GeneratedRegex("^(请问|麻烦问一下)?(?<a>(?!你|您|我|他|她|谁|咱|这样|为什么|怎么|什么|哪|能|可以|可不|可否)[^，。,；;?？!！：:]{1,24}?)(?<able>能不能|能否|可不可以|可以|能)(请|帮我|给我|替我|帮忙|再|先|直接)*("
        + "(?<v>打开|关闭|关掉|关上|启动|最大化|最小化|还原|静音|删除|删掉|暂停|调大|调小|调高|调低|关|开(?!机)|删)(?<r>掉|上|一下|" + More + ")?"
        + "|(?<v>" + Op + ")(?<r>一下)|(?<v>调到|切到|切换|移动|移到|拖动|拖到|放到|发送|发到|发给|转发|复制)(?<r>(到|成|为|给)?[^，。,;；?？]{1,16}?)"
        + "|(?<only>(?<v>(调|弄|放|移|挪|变|改)(?=大|小|高|低|到|成|为|在|回|去|亮|暗|响|轻))(?<r>[^，。,;；?？]{1,16}?)|(?<v>(更|再)?(大|小|高|低|亮|暗|响|轻))(?<r>" + More + "|声" + More + "?)?))(?<q>吗|么|嘛)?[。\\s]*(?<q>[?？]+)?$", I)] private static partial Regex ObjectFirst();
    [GeneratedRegex(@"^(can|could) (?<a>(?!(i|you|we|he|she|they|it|that|someone|anyone)\b)[^,.?]{1,40}?) (be|go)( a (little|bit))?( bit)? (?<v>opened|closed|shut|turned (up|down|off)|muted|unmuted|minimi[sz]ed|maximi[sz]ed|restored|moved|deleted|removed|lowered|raised|louder|quieter|lower|higher|up|down)(?<r> to [^,?]{1,30})?( a (little|bit)( bit)?| now| please)*\s*\??$", I)] private static partial Regex ObjectFirstEn();
    [GeneratedRegex(@"字|图|[行列]$|音乐|歌|\b(sound|music|font|text)\b", I)] private static partial Regex OtherThing();
    /// <summary>“能打开记事本吗”“可以把音量调低一点吗”“can you open Notepad?”只认几种常用的动词，“你能复制吗”可能是在问能力。</summary>
    [GeneratedRegex(@"^(你|您)?(能不能|能否|可不可以|可以|能)(请|帮我|给我|替我|帮忙|再)*(?<x>(把|将|打开|启动|关闭|关掉|切换到|调[大小高低])[^?？]+?)(?<q>吗|么|嘛)?[。\s]*(?<q>[?？]+)?$|^(can|could|would|will) you\s+(please\s+)?(?<x>(open|close|launch|start|turn|mute|unmute|move|switch to|minimi[sz]e|maximi[sz]e|restore)\b[^?]*?)\s*(?<q>\?)$", I)] private static partial Regex VerbFirst();

    private static Match? Object(string s)
    {
        if (ObjectFirst().Match(s) is { Success: true } m && (m.Groups["able"].Value is "能不能" or "能否" or "可不可以" || m.Groups["q"].Success))
        {
            var a = m.Groups["a"].Value;
            return HowTo().IsMatch(s) || NamesAThing(s) || m.Groups["only"].Success && !(ComputerThing().IsMatch(a) || OnScreen().IsMatch(a) || OtherThing().IsMatch(a)) ? null : m;
        }
        if (ObjectFirstEn().Match(s) is not { Success: true } e) return null;
        var what = e.Groups["a"].Value;
        return ComputerThingEn().IsMatch(what) || OtherThing().IsMatch(what) || !what.Contains(' ') ? e : null;
    }

    /// <summary>
    /// 把请求的问句改成直接的说法，用来匹配固定操作：“记事本能关一下吗”→“关闭记事本”，“声音能小一点吗”→“声音小一点”。不是这样的句子时返回 null。
    /// </summary>
    internal static string? Plain(string text)
    {
        var s = text.Trim();
        if (Object(s) is { } m)
        {
            string a = m.Groups["a"].Value.Trim(), v = m.Groups["v"].Value.ToLowerInvariant(), r = m.Groups["r"].Value;
            if (char.IsAscii(v[0]))
            {
                bool sound = a.Contains("volume", StringComparison.OrdinalIgnoreCase) || a.Contains("sound", StringComparison.OrdinalIgnoreCase);
                return v switch
                {
                    "opened" => "open " + a, "closed" or "shut" => "close " + a, "muted" => "mute", "unmuted" => "unmute", "moved" => $"move {a}{r}",
                    "turned up" or "raised" or "louder" or "higher" or "up" => sound ? "volume up" : null, "turned down" or "lowered" or "quieter" or "lower" or "down" => sound ? "volume down" : null,
                    _ when v.StartsWith("minimi") => "minimize " + a, _ when v.StartsWith("maximi") => "maximize " + a, "restored" => "restore " + a, _ => null,
                };
            }
            r = r.EndsWith("一下") ? r[..^2] : r;
            if (r is "掉" or "上" && v is "关" || r.Length == 0 && v is "关" or "关闭" or "关掉" or "关上") return (a is "声音" or "音量" ? "关闭声音" : "关闭" + a);
            return r.Length == 0 && v is "开" or "打开" or "启动" ? "打开" + a : a + v + r;
        }
        return VerbFirst().Match(s) is { Success: true } x && (x.Groups["q"].Success || s.Contains("能不能") || s.Contains("能否") || s.Contains("可不可以")) ? x.Groups["x"].Value.Trim() : null;
    }

    /// <summary>
    /// voice=true 时要求更严：只有动词、没有电脑上的对象的话是 Unsure，由模型再判断。
    /// 打字一定是对软件说的，所以不会得到 Unsure。
    /// </summary>
    public static Intent Classify(string text, bool voice = false)
    {
        var s = text.Trim();
        if (!voice && AsksWithContent(s)) return Intent.Command;
        if (s.Length == 0 || Filler().IsMatch(s) || Negative().IsMatch(s)) return Intent.Chatter;
        // “能不能帮我……”“can you open……”虽然是问句，但是在要求操作
        bool asking = Asking().IsMatch(s);
        var body = Lead().Replace(s, "", 1);
        if (body.Length == 0) return Intent.Chatter;
        if (Negative().IsMatch(body)) return Intent.Chatter;
        // 旁人也会说“打开心结的方法”，没有电脑上的词时仍由模型判断
        if (NamesAThing(s)) return voice && !OnComputer(s) ? Intent.Unsure : Intent.Question;
        bool question = Asks().IsMatch(body) || s.EndsWith('?') || s.EndsWith('？');
        var command = voice && !OnComputer(s) ? Intent.Unsure : Intent.Command;
        if (asking && !HowTo().IsMatch(s) || Object(s) is not null) return command;
        if (question) return Intent.Question;
        if (Past().IsMatch(body)) return voice ? Intent.Unsure : Intent.Question;
        // “输入错了”“记录丢了”“type something”：动词在前面，但不是有把握的命令
        if (WriteRules.InSentence(body) is not Remark.None and var remark) return voice ? Intent.Unsure : remark == Remark.State ? Intent.Question : Intent.Command;
        if (Starts().IsMatch(body)) return command;
        return Story().IsMatch(s) ? Intent.Chatter : voice ? Intent.Unsure : Intent.Command;
    }

    /// <summary>冒号、引号和换行后面是要写入或处理的内容，里面的问号和动词不能用来判断。</summary>
    [GeneratedRegex(@"[：“”""「『\r\n]|:(?![\\/])")] private static partial Regex ContentStart();
    /// <summary>“在记事本里写”“在计算器中点”“in Notepad, type”。</summary>
    [GeneratedRegex(@"^在[^，。,?？!！]{1,30}?(里面?|中|上面?|内)\s*(请|帮我|直接|再)?(把|将|写|输|点|按|敲|打|算|填|画|选|搜|找|查|粘|插|加|删|改|" + Verb + @")|^(in|on|into)\b(?!.*\b(what|why|how|which|who|where)\b).{1,40}?[, ]\s*(" + EnVerb + @")\b", I)] private static partial Regex InPlace();

    private static string Head(string s) => ContentStart().Match(s) is { Success: true } m ? s[..m.Index] : s;

    private static bool AsksWithContent(string s)
    {
        var head = Head(s).Trim();
        var body = Lead().Replace(head, "", 1);
        if (body.Length == 0 || HowTo().IsMatch(head) || Asks().IsMatch(body) || Negative().IsMatch(head) || Negative().IsMatch(body) || NamesAThing(s)) return false;
        return InPlace().IsMatch(body) || head.Length < s.Length && Starts().IsMatch(body);
    }

    // ---- 开头是动词，说的却是一件事的名称：“安装 Python 的步骤”“播放量最高的视频” ----
    private const string About = "步骤|方法|办法|方式|流程|过程|原因|理由|区别|差别|不同|异同|命令|指令|快捷键|热键|组合键|推荐|教程|技巧|窍门|礼仪|规范|意思|含义|定义|概念|原理|用法|用途|作用|影响|后果|风险|好处|坏处|优点|缺点|优缺点|利弊|注意事项|要点";
    private const string EnAbout = "steps?|shortcuts?|hot ?keys?|comparisons?|differences?|commands?|tips|reasons?|causes?|alternatives?|recommendations?|etiquette|requirements?|meaning|best practices|pros and cons|procedures?|methods?|tutorials?|guides?|instructions|examples?";
    /// <summary>看起来是动词，其实是名称的一部分，例如“下载速度”“搜索引擎”。“播放列表”“安装程序”也可以是操作的对象，不算。</summary>
    [GeneratedRegex(@"^(播放(量|次数)|下载(量|速度|进度|地址)|搜索(量|引擎|结果|记录|历史)|安装(包|量|目录|位置)|打印(机|份数)|登录(名|密码|状态|记录)|运行(速度|内存|环境)|启动(速度|项|时间|顺序)|保存(位置|格式)|打开(方式|速度)|上传(速度|进度)|刷新率|点击(量|率)|输入法|(播放|下载|搜索|安装|点击)(量|次数)?最[多少高低快慢])|^open[- ]source (licen[sc]es?|software|projects?|code|tools?|alternatives?|community|models?|librar(y|ies)|apps?)\b|^(print screen|start menu)\b", I)] private static partial Regex Compound();
    /// <summary>名称后面还有动作：“启动项全部关掉”。</summary>
    [GeneratedRegex(@"删掉|删除|打开|关掉|关闭|清空|清除|卸载|发给|发到|移到|放到|改到|改成|改为|换成|切换|设为|调到|调高|调低|复制|导出", I)] private static partial Regex ThenDo();
    /// <summary>“……的步骤”。前面是“多余的”“文档里的”时，说的是眼前的一样东西，要操作它。</summary>
    [GeneratedRegex("(?<!多余|没用|无用|错误|正确|重复|最后|最新|上面|下面|前面|后面|里|里面|中|其他|所有|全部|不要|不需要|选中|我|你|他|她|旧)的\\s*(最佳|常用|正确)?(" + About + ")$", I)] private static partial Regex EndsWithAbout();
    /// <summary>“截图快捷键”“卸载方法”：中间没有“的”，只认不会是文件或内容的几种。</summary>
    [GeneratedRegex("(?<!的\\s*|(这|那|该|此|第.{1,3}|一)[个条些种步]?)(方法|步骤|流程|原因|区别|快捷键|热键|组合键|技巧|礼仪|用法|注意事项)$", I)] private static partial Regex EndsWithPlainAbout();
    [GeneratedRegex(@"\b(vs\.?|versus)\s|\b(" + EnAbout + ")$", I)] private static partial Regex EndsWithAboutEn();
    [GeneratedRegex(@"^\S+( \S+)?\s+(the|this|that|these|those|my|your|our|his|her|its|it|them|all|selected|first|last|next)\b|^(open|close|play|download|print|save|send|delete|run)\s+\S+$", I)] private static partial Regex OneThingEn();
    /// <summary>说的是眼前的一样东西，或者动作的对象本身就是“怎样做”的内容：“打开安装 Python 的步骤”“运行刷新网络的命令”。</summary>
    [GeneratedRegex("^(把|将)|^(" + Verb + @")\s*(一下|一?个|一?份)?\s*(这|那|该|此|当前|刚才|第.{1,3}[个条步]|选中)|^(打开|复制|保存|另存|发送|打印|删除|删掉|粘贴|播放)\s*(安装|卸载|启动|重启|设置|登录|配置|下载|新建|使用|操作)|^(运行|写入|写到|写在|写上|写下|发给|发到)", I)] private static partial Regex OneThing();
    [GeneratedRegex(@"^(播放|发送|转发|输入|键入|填写|填入|填上|打印)", I)] private static partial Regex Content();
    [GeneratedRegex(@"(原因|理由|推荐|教程|要点|意思)$", I)] private static partial Regex CanBeContent();
    /// <summary>“在 Excel 里合并单元格的快捷键”。“在文档里写……的步骤”是要写进去。</summary>
    [GeneratedRegex(@"^在[^，。,]{1,30}?(里面?|中|上面?|内)(?!\s*(请|帮我|直接|再)?(把|将|写|输|键|填|记|敲|粘|选|勾|点|找|搜|删|标|画|复制|加))", I)] private static partial Regex InSomewhere();
    /// <summary>句子最后说的是遇到的问题：“Chrome 下载失败”。</summary>
    [GeneratedRegex(@"(失败|不了|报错|出错|没有?反应|没有?声音|[很太]慢|卡住|卡顿|打不开|不能用|无法[^，。]{0,6})$|\b(not working|won'?t \w+|fails?|failed)$", I)] private static partial Regex Trouble();

    private static bool NamesAThing(string s)
    {
        if (ContentStart().IsMatch(s)) return false;
        var body = Lead().Replace(s, "", 1).TrimEnd('。', '.', '!', '！', '~', ' ');
        if (Compound().Match(body) is { Success: true } m) return !ThenDo().IsMatch(body[m.Length..]);
        if (InSomewhere().IsMatch(body)) return EndsWithAbout().IsMatch(body);
        if (!Starts().IsMatch(body)) return false;
        if (EndsWithAboutEn().IsMatch(body)) return !OneThingEn().IsMatch(body);
        if (OneThing().IsMatch(body)) return false;
        return (EndsWithAbout().IsMatch(body) || EndsWithPlainAbout().IsMatch(body)) && !(Content().IsMatch(body) && CanBeContent().IsMatch(body));
    }

    // ---- 是不是要求操作电脑。翻译、总结、解释这类只需要回答的要求不算 ----
    private const string Op = "打开|关闭|关掉|关上|启动|运行|切换|切到|最大化|最小化|还原|点击|点一下|点开|单击|双击|右键|键入|输入|填写|填入|填上|写入|写到|写在|写进|复制|粘贴|剪切|保存|另存|删除|删掉|发送|发给|发到|转发|移动|移到|拖动|拖到|放到|滚动|下载|上传|安装|卸载|播放|暂停|调大|调小|调高|调低|调到|重命名|截图|截屏|排列|全选|撤销|刷新|登录|提交|导出|打印|选中|勾选|勾上|取消勾选|选上|打勾|写上|写下|记到|退出|关机|重启|锁定|静音";
    private const string EnOp = "tick|untick|uncheck|press|open|close|launch|maximi[sz]e|minimi[sz]e|restore|click|double[- ]click|right[- ]click|type|copy|paste|save|delete|send|forward|move|drag|scroll|download|upload|install|uninstall|play|pause|rename|undo|redo|refresh|submit|export|print|quit|mute|unmute|restart|shut down";
    /// <summary>可以在里面写字、点击的地方，前面不一定有“在”，后面不一定有“里”。</summary>
    private const string Place = "(记事本|写字板|备忘录|便签|计算器|资源管理器|浏览器|输入框|文本框|搜索框|地址栏|对话框|单元格|表格|文档|文件|窗口|软件|页面|网页|word|excel|notepad)";
    private const string Hand = "(写|输(?!出)|点(?!评)|按|敲|打(?!不|开|印|包)|填|画|选|勾|粘|贴|插入|加上|记(?!录|得))";
    [GeneratedRegex("^点(?!评|菜|餐|外卖|歌|名|心|子)|^(在)?[^，。,]{0,20}?" + Place + @"\s*(里面?|中|上面?|内)?\s*(请|帮我|直接|再)?(把|将)?" + Hand + "|^(写|记|填).{0,60}(到|进|在|入)[^，。,]{0,12}" + Place + "(里面?|中|上面?|内)?[吧。！]?$|.(勾上|选上|勾选上?|打上?勾)[吧。！]?$", I)] private static partial Regex OperatesIn();
    [GeneratedRegex("^(" + Op + ")(?!了|过|的)|^(把|将).{1,60}?(" + Op + @")|^在(?!回答|回复|答案)[^，。,]{1,30}?(里面?|中|上面?|内)\s*(请|帮我|直接|再)?(把|将)?(写|点|按|敲|打|画|粘|插入|加上|新建|创建|" + Op + @")|^(新建|创建|添加|设置|设为|修改).{0,20}(文件夹|文件|窗口|音量|亮度|壁纸|快捷方式|标签页|单元格)|^((把|将).{0,10})?(整理|排好).{0,6}(桌面|窗口)|^(把|将).{0,6}(桌面|窗口|音量|亮度|壁纸).{0,10}(整理|改成|改为|设为|设置|换成)"
        + "|^(" + EnOp + @")\b|^(write|put|enter|add|fill)\b.*\b(in|into|to)\b.*\b(notepad|window|document|file|box|field|cell|page)\b|^(in|on|into)\b.{1,40}?[, ]\s*(write|enter|put|" + EnOp + @")\b", I)] private static partial Regex Operates();
    [GeneratedRegex(@"[\s,，;；。]*(然后|接着|并且|并(?!排)|之后|再(?!见|次))|\b(and then|and|then)\b", I)] private static partial Regex Joins();
    [GeneratedRegex(@"^(can|could|would|will) you\s+(please\s+)?|^i('d like| want| need)( you)? to\s+|^我(想要|需要|想|要)(你|让你)?(帮我)?|^(你)?(能不能|能否|可不可以|可以|能|会不会)?(请|帮我|帮忙|给我|替我|\s)*", I)] private static partial Regex Polite();
    /// <summary>“删除之前先告诉我多大”：先要回答，不是现在就操作。</summary>
    [GeneratedRegex(@"(之前|以前)[，,]?\s*(请|先)|^before\b", I)] private static partial Regex AnswerFirst();

    /// <summary>以查看开头，后面还要替换、回复或勾选：“查找并替换所有的错字”“看看邮件并回复他”。</summary>
    [GeneratedRegex(@"^(查(找|看|一下)?|看(一下|看)?|找(到|出|一下)?|搜索|检查|核对|读(一下)?)(?!书).{0,80}?([，,、；;\s]|并且?|然后|接着|再|之后|以后|后|顺便)\s*(请|帮我|全部|都|逐个|用.{1,6}?)*((把|将).{1,30}?)?(替换|更换|换成|(回复|回信|答复)(?!(一下|给)?我(?!的|们|老板|同事|经理|主管|客户|朋友|领导|爸|妈|哥|姐|弟|妹)|(一下)?(这段|它|他|她)?的?(大意|意思|含义|要点|重点|结论|结果|答案|摘要|概要))|勾选|勾上|打勾|选中|标为|标记|归档)(?!了|过|的|率|速度|方法|方式|内容|模板|记录|没有|什么|要|时|里)"
        + @"|^(check|find|look (at|for|up)|see|read|review|search)\b.{0,80}?(\band( then)?|\bthen|,)\s+(please\s+)?(replace|(reply|respond)(?! (to )?me\b| with (the|a|its|their) (\w+ )?(gist|meaning|summary|answer|translation|main|key|point))|swap|tick|mark|archive|check (the|this|that|all|every) (\w+ ){0,2}box(es)?)\b(?!\s+(me|whether|if)\b)", I)] private static partial Regex LookThenDo();
    /// <summary>“check the box”是勾选，不是查看。“check the box office”不算。</summary>
    [GeneratedRegex(@"^check\s+(\w+ ){1,4}?(check ?)?(?<!mail )box(es)?(?=\s*[.!]*$|\s+(for|next|that|label+ed|named|called|in|on|at|beside|and|then|before)\b)", I)] private static partial Regex ChecksBox();
    /// <summary>说到了屏幕上的东西，或者要改动什么。只在模型说“已经做了”时用来判断。</summary>
    [GeneratedRegex(@"窗口|按钮|选项|复选框|单选框|勾|菜单|标签页|输入框|文本框|搜索框|对话框|地址栏|任务栏|单元格|光标|鼠标|桌面|屏幕|页面|网页|浏览器|文件夹|记事本|计算器|音量|亮度|壁纸|图标|弄[大小高低好]|调[大小高低]|改到|改成|改为|换成|\b(windows?|buttons?|check ?box(es)?|options?|menus?|tabs?|text ?box|cursor|desktop|screen|browser|folders?|notepad|calculator|volume|icons?|bold|bigger|smaller)\b", I)] private static partial Regex OnScreen();
    internal static bool MentionsScreen(string text) => OnScreen().IsMatch(Head(text.Trim()));

    /// <summary>原话是不是要求操作电脑（打开、写入、点击、移动、删除等）。这样的要求没有实际操作就不能算完成。</summary>
    public static bool AsksOperation(string text)
    {
        if (Classify(text) != Intent.Command) return false;
        if (Object(text.Trim()) is not null) return true;
        var head = Head(text.Trim());
        var whole = Lead().Replace(Polite().Replace(Lead().Replace(head.Length > 300 ? head[..300] : head, "", 1), "", 1), "", 1).Trim();
        if (LookThenDo().IsMatch(whole) || ChecksBox().IsMatch(whole)) return true;
        foreach (var part in Joins().Replace(head.Length > 300 ? head[..300] : head, "\n").Split('\n'))
        {
            var body = Lead().Replace(part.Trim(), "", 1);
            body = Lead().Replace(Polite().Replace(body, "", 1), "", 1);
            if ((Operates().IsMatch(body) || OperatesIn().IsMatch(body)) && !AnswerFirst().IsMatch(body)) return true;
        }
        return false;
    }

    [GeneratedRegex(@"告诉我|说一下|讲一下|讲讲|多少|几[个点条份]|什么|哪[个里些儿]|为什么|怎么|是不是|有没有|结果|总结|概括|解释|翻译|念给|读给|念一下|读一下|念出来|读出来|回答|\b(tell me|let me know|what|which|why|how|who|when|summari[sz]e|explain|translate|read (it|this|that|them|aloud|out))\b", I)] private static partial Regex Answers();
    /// <summary>操作之外还想知道结果，例如“打开计算器算 12×3，告诉我是多少”。</summary>
    public static bool WantsAnswer(string text) => Answers().IsMatch(Head(text.Trim()));

    [GeneratedRegex(@"^(写|起草|草拟|拟|编|作|列|想|生成|润色|改写|续写|缩写|扩写|整理|归纳|对比|比较|分析|推荐|介绍|证明|推导|设计|翻译|说(?!明书)|讲|聊|算|计算|检查|核对|校对|查|看|读(?!书)|念|找|求|解(?!锁|压)|出题)|(天气|气温|新闻|汇率|股价|价格|时间|日期|意思|攻略|菜谱|食谱|行情|比分|快递|路线|电话|地址)$|^(write|draft|compose|list|suggest|recommend|compare|analy[sz]e|calculate|check|find|look up|give me|say|describe|define|review|proofread|generate|count|read)\b", I)] private static partial Regex Writing();
    [GeneratedRegex("(" + Op + @")(?!了|过|的)|点一?[下击]|勾[选上掉]|\b(" + EnOp + @")\b", I)] private static partial Regex AnyOperation();

    /// <summary>明确只要回答：提问、翻译、总结、写作、查询，或者说的是一件事的名称。这样的要求给出回答就是完成。</summary>
    public static bool AsksReply(string text)
    {
        if (AsksOperation(text)) return false;
        var s = text.Trim();
        if (Classify(s) is Intent.Question or Intent.Chatter || WantsAnswer(s)) return true;
        var body = Lead().Replace(Head(s).Trim(), "", 1);
        body = Lead().Replace(Polite().Replace(body, "", 1), "", 1).TrimEnd('。', '.', '!', '！', ' ');
        return Writing().IsMatch(body) || Trouble().IsMatch(body) || EndsWithAbout().IsMatch(body) || EndsWithPlainAbout().IsMatch(body) || EndsWithAboutEn().IsMatch(body);
    }

    /// <summary>句子里有操作电脑的词，但不能确定是不是要求操作。</summary>
    internal static bool MayAskOperation(string text) => !AsksReply(text) && AnyOperation().IsMatch(Head(text.Trim()));
    [GeneratedRegex(@"按|敲|点(?=确|取|一)|重新|\b(press|hit)\b", I)] private static partial Regex Presses();
    /// <summary>“输入完了按回车”“记录丢了，重新打开”：说完情况以后还要做事。</summary>
    internal static bool HasMoreToDo(string rest) => AnyOperation().IsMatch(rest) || Presses().IsMatch(rest);
    /// <summary>句子里有操作电脑的词，提问也算。</summary>
    internal static bool MentionsOperation(string text) => AnyOperation().IsMatch(Head(text.Trim()));

    // ---- 是不是必须看画面：图片、颜色和样子在控件信息里读不到。不确定时不算，由模型的回答判断 ----
    private const string Picture = "(图片|图像|照片|相片|截图|截屏|画面|插图|漫画|海报|图标|图表|示意图|流程图|曲线图|折线图|柱状图|饼图)";
    /// <summary>说的是图片文件、图片软件或怎样处理图片，不是图里的内容。</summary>
    private const string NotFile = "(?!的?(文件|目录|素材|软件|工具|程序|应用|插件|网站|网址|链接|大小|尺寸|格式|分辨率|位置|路径|名称|名字|设置|质量|比例|库|处理|编辑|压缩|查看器|浏览器|快捷键|方法|步骤|功能|权限)|在哪|有?多大|有?(几|多少)[张个])", NotContent = NotFile + "(?!怎么|如何|为什么)";
    /// <summary>眼前的一张图：“这张图”“图里”“图片中”“第二个图标”。</summary>
    private const string Shown = "((这|那|此|该(?!画)|上面|下面|左边|右边|第.{1,3}|当前|屏幕上|窗口(里|中|上)?)的?(一)?[张幅个些]?(" + Picture + "|图(?![书形案层标])|画(?!图|廊))|" + Picture + "(里|中|上(?!传)|内)|(?<![地企试意力版蓝构])图(里|中|上(?!传))|画(里|中)(?!文))";
    [GeneratedRegex("(?<!不用|不要|不必|无需|别|没有?)(看|瞧|观察)(一?[下看眼]|一看|清楚?|懂)?[^，。,;；并]{0,16}?(" + Picture + NotContent + "|" + Shown + NotFile + ")|看图(?![书片标像表软工])"
        + "|(描述|形容|识别|辨认|分析|解释|说明|总结|概括|翻译|朗读|读出?|念出?|读取|提取|数一?数?)(一下)?[^，。,;；并和]{0,8}?(" + Picture + NotContent + "|" + Shown + NotFile + ")"
        + "|" + Shown + NotFile + "[^，。,;；]{0,20}?(什么|啥|谁|几|多少|哪|怎么?(理解|看|读|解释|样|回事)|是不是|有没有|颜色|文字|的字|内容|意思)"
        + "|(截图|截屏|截个图|截一?张图)(?!发|传|给|保存|放|贴)[^，。,;；]{0,6}[，,]?(之?后|然后|再|来|并)?(看(?!器)|告诉我|描述|分析|识别)"
        + "|画(了|着|出了|的是?|了?的是)(什么|啥|谁)(?!时候)"
        + "|(这|那|屏幕|窗口|界面|页面|按钮|图标|背景|文字|标题)[^，。,;；]{0,16}?((是|用的?|显示)?(什么|哪种|啥)(颜色|形状)|颜色是(什么|啥)|长(得)?(什么|啥|怎么?)样)"
        + @"|\b(look at|see|describe|read|analy[sz]e|explain|identify|recogni[sz]e|translate|summari[sz]e|what|who|how many|which|where)\b[^.,;?]{0,40}?\b(the|this|that|these|those|my|attached|current)\s+(\w+\s+){0,2}?(pictures?|photos?|images?|screenshots?|charts?|graphs?|drawings?|diagrams?|icons?)\b(?!\s+(files?|folders?|formats?|sizes?|viewers?|editors?|paths?|names?|settings?|tools?|library))"
        + @"|\btake a screenshot\b.{0,10}\b(tell|describe|look|see|say)\b|\bwhat colou?rs?\s+(is|are)\s+(the|this|that|these|those)\b.{0,30}\b(buttons?|icons?|windows?|screen|background|text|bar|page|title)\b", I)] private static partial Regex Seeing();
    [GeneratedRegex("[“\"「『《][^”\"」』》]*[”\"」』》]")] private static partial Regex Quoted();
    [GeneratedRegex(@"[：\r\n]|:(?![\\/])")] private static partial Regex Given();
    [GeneratedRegex("^(请问)?(你|omnipilot|软件|这个模型)?(能不能|能否|可不可以|可以|能|会不会|会|支持)(看|查看|识别|分析|读)(得?懂|见|到)?(" + Picture + @"|图)(吗|么|不)?[?？。]*$|^(can|could|do) you (see|view|read|process|understand|support) (images?|pictures?|photos?|screenshots?)\??$", I)] private static partial Regex Ability();

    /// <summary>问的是软件自己能不能看图片。回答“不能”就是答案。</summary>
    internal static bool AsksAboutSight(string text) => Ability().IsMatch(text.Trim());

    /// <summary>必须看到画面才能做的要求。冒号后面是要处理的内容，不用来判断；引号里的窗口名称去掉，后面的话仍然要看。</summary>
    public static bool NeedsPicture(string text)
    {
        var s = Quoted().Replace(text.Trim(), "");
        if (Given().Match(s) is { Success: true } m) s = s[..m.Index];
        return s.Length > 0 && !Ability().IsMatch(s) && Seeing().IsMatch(s.Length > 300 ? s[..300] : s);
    }

    [GeneratedRegex(@"怎么|怎样|如何|为什么|为啥|用(英语|英文|中文|日语)|是什么|什么意思|\bhow to\b|\bwhy\b|\bwhat\b", I)] private static partial Regex HowTo();

    [GeneratedRegex(@"证明|推导|解题|解方程|这道题|这个题|做题|求解|方案|计划书|可行性|详细分析|深入分析|写一篇|写一份|论文|报告书|商业计划|架构设计|\b(prove|derive|solve (this|the) (problem|equation)|essay|business plan|proposal|in[- ]depth|step[- ]by[- ]step solution|write a (report|paper|plan))\b", I)] private static partial Regex Hard();

    /// <summary>解题、方案等交给强模型在后台处理；其他先用快速模型，它也可以自己转交。</summary>
    public static ModelTier TierFor(string text) => Hard().IsMatch(text) ? ModelTier.Strong : ModelTier.Fast;
}
