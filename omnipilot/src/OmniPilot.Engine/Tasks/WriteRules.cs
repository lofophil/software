using System.Text.RegularExpressions;

namespace OmniPilot.Engine.Tasks;

/// <summary>State：在说输入或记录的情况，例如“输入错了”“记录丢了”。Vague：只说了类别，不知道要写什么，例如“输入文字”“type something”。</summary>
public enum Remark { None, State, Vague }

/// <summary>
/// “输入”“记录”“type”后面不是要写的原话，而是随口说的话。没有写冒号时，这些话不能直接写进任何窗口（DirectRules），
/// 听到时也不能当作有把握的命令（IntentRules）。拿不准的宁可算在这里：只是改由模型判断，不会写错文档。
/// </summary>
public static partial class WriteRules
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Kinds = "(中文|英文|汉字|文字|文本|内容|名字|姓名|数字|字母|符号|标点符号|标点|拼音|数据|信息|资料|东西|字|句子|段落)";
    private const string Adjective = "(慢|快|麻烦|困难|难|清楚|全|多|少|乱|长|短|详细|准|对|错|累|卡|费|烦|好|方便|顺|吃力|简单|复杂|重复|奇怪)";

    /// <summary>接在动词后面说情况的词，两类动词都一样。</summary>
    [GeneratedRegex("^(错(了|误|啦|的|字|别字|$)|对(了|不了|啦|的$)|不(了|上|进|出|完|下|到|动|对|全|清|成|见|准|完整)|没(了|反应|成功|保存|存|完|有了|有反应)|无法|完(了|成$|成了|毕|啦|$)|好(了|啦|像|$)|成功|失败"
        + "|(很|非常|太|真的?|好|挺|特别|比较|有点儿?|有些|更|最|越来越)" + Adjective + "|有(问题|误|点|些|错)|出(错|问题|来|不)|到?一半|了|啦|过(?!年|节|来|去|程|期|敏|生)|着|得(?!到|奖|分)"
        + "|也|都|还(?!款|书|钱|给|贷|有)|又|已经|总是|老是|一直|经常|突然|忽然|被|会(?!议|见|员|计|面|诊|考|场)|能(?!源|量|力)|是|的时候|时(?!间|尚|代|刻|候|光|装)|之后|以后|之前|以前"
        + "|(正常|正确|结束|中断|超时|延迟|异常|无效|有效|重复|为空|完整)(了|啦|的)?$|可以(了|的|吗)?$)|就(行|好|可以|是|这样|完|够)(了|啦|的)?$")] private static partial Regex Any();

    [GeneratedRegex("^(错|不(能|会|行|灵|便|太|是|支持|显示|管用|好|方便)|太(?![阳原空平湖极子])|要(快|慢|准|小心|注意|仔细|认真)|" + Kinds + "(了|的|有|太|很|不|没|是|会|要|就|也|都|比|真|好|错|时|后|前|以|可|能|慢|快|麻烦|困难|挺|更|出|老|总|一直|经常|突然|还|得))")] private static partial Regex Typing();
    [GeneratedRegex("^(一下)?(点儿?|一?些|几个|几行|一?段|一?句|这些|那些|任何)?(" + Kinds + "|什么的?|要点|重点|邮箱|地址|电话|号码|标题|日期|时间|金额|网址|账号|用户名)$")] private static partial Regex KindOnly();

    [GeneratedRegex("^(丢|在|器|里|中$|本(?=$|子|在|里|丢|呢|上|没|找)|簿|册|表(?=$|格|在|里|丢|没|上|找)|板|卡|单(?=$|在|丢|子)|者|方式|方法|功能|时长|(时间|内容|系统|数据)(?=$|的|是|有|太|很|不|没|丢|在|都)|文件|软件|程序|工具|找不到|消失|多(?=$|了|吗)|少了|清空)")] private static partial Regex Keeping();

    [GeneratedRegex(@"^((wrong|again|faster|slower|too|very|really|errors?|mismatch|isn't|doesn't|didn't|wasn't|won't|can't|is|was|are|and|or|so|like|with|without|for|of|out|over|up|down)\b|\d+ \D)", I)] private static partial Regex StateEn();
    [GeneratedRegex(@"^((here|there|something|anything|nothing|everything|whatever|it(?!')|them|this|that|away|quickly|slowly|carefully|properly|correctly|more|less|better|well|stuff|things?)\b|((some|the|a few|a|an|any) )?(text|words?|letters?|numbers?|characters?|names?|content|sentences?|paragraphs?)$)", I)] private static partial Regex VagueEn();

    /// <param name="words">动词后面的文字。</param>
    /// <param name="typing">“输入”“键入”“type”“写”为 true；“记录”“记下”等为 false。</param>
    public static Remark Of(string words, bool typing)
    {
        var s = words.Trim().TrimEnd('。', '.', '!', '！', '~', ',', '，', ' ').Replace('’', '\'');
        if (s.Length == 0) return Remark.Vague;
        if (char.IsAscii(s[0]) && (char.IsLetter(s[0]) || typing && char.IsDigit(s[0]) && s.All(char.IsAscii))) return StateEn().IsMatch(s) ? Remark.State : VagueEn().IsMatch(s) ? Remark.Vague : Remark.None;
        if (Any().IsMatch(s) || (typing ? Typing() : Keeping()).IsMatch(s)) return Remark.State;
        return KindOnly().IsMatch(s) ? Remark.Vague : Remark.None;
    }

    [GeneratedRegex(@"^(?>(?<ty>输入|键入)|记录下来|记录一下|记录下|记录|记下来|记一下|记下|写下来|(?<ty>type)\b|(write down|note down|jot down)\b)(?![\s]*[:：])[\s,，]*(?<t>.*)$", I | RegexOptions.Singleline)] private static partial Regex Whole();

    /// <summary>
    /// 整句话是不是随口说的“输入错了”“记录丢了”。后面还要做别的事的不算，例如“输入完了按回车”；
    /// “记录要点”“记录下来”是要求整理内容，也不算。
    /// </summary>
    public static Remark InSentence(string sentence)
    {
        if (Whole().Match(sentence.Trim()) is not { Success: true } m || m.Groups["t"].Value.Trim() is not { Length: > 0 } words || IntentRules.HasMoreToDo(words)) return Remark.None;
        bool typing = m.Groups["ty"].Success;
        return Of(words, typing) is var r && r == Remark.Vague && !typing ? Remark.None : r;
    }
}
