using System.Text.RegularExpressions;

namespace OmniPilot.Engine.Tasks;

/// <summary>看模型的回答是不是在说“已经做了”。只在软件没有记录到成功的操作时使用，不用来证明做过。</summary>
public static partial class ReplyRules
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Did = "打开|关闭|关掉|关上|关好|启动|运行|切换|切到|最大化|最小化|还原|点击|点了|点好|点完|点上|单击|双击|勾选|勾上|勾好|选中|选上|选好|选择|输入|输好|键入|填写|填好|填上|填入|写入|写到|写进|写在|写上|写下|写好|写完|写了|粘贴|复制|剪切|保存|存好|删除|删掉|发送|发给|发到|发出|回复|转发|移动|移到|拖到|放到|放在|放好|滚动|下载|上传|安装|装好|卸载|播放|暂停|调到|调高|调低|调大|调小|调好|弄大|弄小|弄好|重命名|截图|截好|排列|排好|撤销|刷新|登录|提交|导出|打印|退出|关机|重启|锁定|静音|新建|创建|建好|添加|加上|加入|加好|插入|设置|设为|设成|改成|改为|改好|修改|整理|处理|执行|操作|搜索|完成|搞定|办好|做好|做完";
    private const string EnDid = "opened|closed|launched|started|switched|maximi[sz]ed|minimi[sz]ed|restored|clicked|pressed|ticked|checked|selected|typed|entered|filled|written|wrote|copied|pasted|saved|deleted|removed|sent|replied|forwarded|moved|dragged|scrolled|downloaded|uploaded|installed|uninstalled|played|paused|renamed|undone|refreshed|submitted|exported|printed|muted|restarted|created|added|inserted|changed|updated|arranged|completed|finished|done";

    [GeneratedRegex(@"[。！!？?；;\r\n]+|\.(?=\s|$)", I)] private static partial Regex Ends();
    [GeneratedRegex(@"^(好的?|好了|嗯|行|可以|没问题|当然|收到|明白了?|知道了|okay|ok|sure|great|all right|alright|yes|got it)?[，,、\s]*", I)] private static partial Regex Lead();
    /// <summary>“已经帮你打开了”“我把它写到记事本里了”“写好了”“操作完成”。“安装完成后”“已经打开的文件”不算。</summary>
    [GeneratedRegex("^(我|软件|现在)?(已经?|刚刚|刚才|成功)[^，,]{0,40}?(" + Did + ")(?!的|后|之后|以后|时|过的)"
        + "|(已经?|成功)[^，,的]{0,30}(" + Did + ")[^，,的]{0,20}(了|好|完成|成功|完毕)$"
        + "|^我?(帮|为|替|给)(你|您)[^，,]{0,40}(" + Did + ")[^，,]{0,20}了|^我(把|将|在)[^，,]{0,60}(" + Did + ")[^，,]{0,20}了"
        + "|^[^，,]{0,24}(" + Did + ")[^，,]{0,8}(了|成功|完毕)$|^(操作|任务|全部|都)?(已经?)?(完成|搞定|办好|做好|弄好|成功)(了|啦)?$"
        + @"|^(all )?(done|finished|completed)\b|\b(i|i'?ve|i have|we'?ve)\s+(just |already |now |successfully )*(" + EnDid + @")\b|\b(has|have|is|are) (now |just |already |successfully )*(been |now |already )(" + EnDid + @")\b|^(successfully )?(" + EnDid + @")\b", I)] private static partial Regex Claim();
    [GeneratedRegex(@"没|不能|不了|无法|未能|\b(not|never|unable)\b|n't\b", I)] private static partial Regex Not();
    /// <summary>只是答应或说正在做。</summary>
    [GeneratedRegex(@"^(我(这就|马上|现在|先|来|会|将)|马上|这就|正在|现在就|稍等|请稍等|接下来)|^(i'?ll|i will|i'?m|i am|let me|one moment|just a moment|working on it|opening|typing|clicking|closing)\b", I)] private static partial Regex Promise();

    /// <summary>客套话和“还需要别的吗”，不是回答的内容。</summary>
    [GeneratedRegex("^(还(有|需要|要|想)|需要(我|别的|其他|的话|再)|你?(可以|能)(看|检查|查看|确认|再看)|如(果|有|需)|有(什么|其他|别的|问题|需要)|请(你|您)?(看|查看|确认|检查|过目|核对|告诉我|随时|继续)|随时|希望|谢谢|感谢|不客气|放心)"
        + @"|^(anything else|let me know|if (you|there)|feel free|please (check|review|let)|you can (now |also )?(see|check|view|review)|hope|thanks?|is there|would you|do you)\b", I)] private static partial Regex Courtesy();
    /// <summary>信的开头：后面写的“我已经完成……”是信的内容。</summary>
    [GeneratedRegex(@"^(dear\b|尊敬的|亲爱的)", I)] private static partial Regex Letter();

    private const string Unable = "(看不到|看不见|看不了|看不清|(不能|无法|没法|没有?办法|不支持|不具备|没有能力)(直接)?(看到?|查看|识别|读取|分析|处理|访问|获取|接收|理解))";
    private const string Sight = "(图|照片|相片|截屏|画面|屏幕|视觉)";
    /// <summary>说的是模型自己。“网页看不到图片的原因是……”不算。</summary>
    [GeneratedRegex("(^|[，,])(我|作为[^，,]{0,20}模型[，,]?我?|(当前|这个|所选|本)的?模型|目前|现在)[^，,的]{0,10}?" + Unable + "[^，,]{0,12}?" + Sight
        + "|^((很|非常)?(抱歉|对不起|不好意思|遗憾)[，,]?)?" + Unable + "[^，,的]{0,8}" + Sight + "[^，,时怎]{0,6}([，,](所以|因此|请|只能|没法|无法|不能).*)?$|我(没有|不具备)[^，,]{0,6}(看图|识图|视觉)"
        + @"|\b(i|we|(this|the) model)\b[^.,]{0,24}\b(can'?t|cannot|can not|unable to|not able to|don'?t have the ability to)\b[^.,]{0,16}\b(see|view|look at|read|process|analy[sz]e|access|interpret)\b[^.,]{0,25}\b(images?|pictures?|photos?|screenshots?|screen)\b", I)] private static partial Regex Sightless();

    /// <summary>模型说自己看不到图片。只在模型确实不能看图片时使用。</summary>
    public static bool CannotSee(string answer) => Parts(answer.Replace('’', '\'')).Any(p => Sightless().IsMatch(p));

    /// <summary>说自己不能操作：“我不能直接操作电脑”“抱歉，我没有办法调节音量”“I can't control your computer”。说别的东西不能用的不算。</summary>
    [GeneratedRegex("^((很|非常)?(抱歉|对不起|不好意思|遗憾)[，,\\s]*)?(但是?|不过|所以)?[，,]?((目前|现在|当前|这里|暂时)?(我|作为[^，,]{0,20}模型[，,]?我?)[^，,]{0,10}?" + No + "[^，,]{0,10}(操作|控制|执行|调整|调节|调[大小高低]|更改|修改|打开|关闭|关掉|移动|删除|发送|点击|输入|代替(你|您)|帮(你|您)|访问(你|您)|完成|做这|直接)"
        + "|(目前|现在|当前|这里|暂时)?" + No + "(直接)?(操作|控制|执行|代替(你|您)|代(你|您)|帮(你|您)|访问(你|您)|完成(这|该)|做这)|我?(做不到|办不到)(这个|这件事)?$)"
        + @"|\b(i|we)('m| am| are)? ?(sorry,? but i )?(can'?t|cannot|can not|unable to|not able to|don'?t have (the ability|access|permission) to)\b[^.]{0,20}\b(control|operate|open|close|change|adjust|turn|do that|do this|perform|access your|interact|click|type|move|delete|send|directly)\b", I)] private static partial Regex Powerless();
    private const string No = "(不能|不会|无法|没法|没有?办法|没有(权限|能力)|不支持|不具备|不可以|未能)";

    /// <summary>回答里说了自己不能操作。</summary>
    public static bool SaysUnable(string answer) => Parts(answer.Replace('’', '\'')).Any(p => Powerless().IsMatch(p));
    /// <summary>除了“不能操作”、答应和客套话，没有别的内容。</summary>
    public static bool OnlyUnable(string answer) => SaysUnable(answer) && Parts(answer.Replace('’', '\'')).All(p => Powerless().IsMatch(p) || Promise().IsMatch(p) || Courtesy().IsMatch(p) || p.Length <= 4);

    private static IEnumerable<string> Parts(string text) => Ends().Split(text).Select(p => Lead().Replace(p.Trim(' ', '\u3000', '…', '.', '*', '#', '-'), "", 1).Trim()).Where(p => p.Any(char.IsLetterOrDigit));

    private static bool IsClaim(string part) => Claim().Match(part) is { Success: true } m && !Not().IsMatch(m.Value);

    /// <summary>说自己已经操作过。“没有保存成功”不算。</summary>
    public static bool Claims(string answer) => Parts(answer).Any(IsClaim);

    /// <summary>除了“已经做了”、答应去做和客套话，还有别的内容。</summary>
    public static bool Answers(string answer) => Parts(answer).Any(p => p.Length > 1 && !Promise().IsMatch(p) && !Courtesy().IsMatch(p) && (Letter().IsMatch(p) || !IsClaim(p)));

    /// <summary>没有内容：空白、“好的”，或只答应去做。</summary>
    public static bool IsEmpty(string answer) => Parts(answer).All(p => Promise().IsMatch(p));
}
