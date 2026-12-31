using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using OmniPilot.Core.Store;

namespace OmniPilot.Assist.Voice;

/// <summary>Listed：和词表中的一句完全相同，比较可靠；为 false 时是听写得到的，可能有错字。没有听出来时 Text 为空白。</summary>
public sealed record LocalText(string Text, double Confidence = 1, bool Listed = true)
{
    /// <summary>听写得到的话以名字开头时，听出名字的把握。</summary>
    public double Name { get; init; }
    /// <summary>名字后面停顿了一下，像“小言，……”。没有停顿的可能只是同音的词，例如“消炎药”。</summary>
    public bool Paused { get; init; }
    public static readonly LocalText Nothing = new("", 0, false);
}

/// <summary>没有语音服务可用时，在这台电脑上把一句话变成文字。声音不离开电脑，不用额度，也不产生费用。测试用替身。</summary>
public interface ILocalRecognizer : IDisposable
{
    /// <summary>Windows 装有语音识别时为 true。</summary>
    bool Available { get; }
    /// <param name="take">一句话的声音，格式见 PageEvent 的 take。</param>
    /// <param name="words">除了固定的词表，现在还可能说的话，例如确认卡的回答和问题的选项。</param>
    Task<LocalText> HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct);
    /// <summary>先准备好，第一句话不用等。</summary>
    void Warm() { }
}

/// <summary>
/// Windows 自带的离线语音识别（SAPI），不是另外下载的模型。
/// 词表和听写同时使用：旁人的闲聊会被听写接走，不会硬凑成词表里的一句。
/// </summary>
/// <param name="phrases">能直接执行的说法，参数为是否英文。第一次调用较慢，只在识别线程中调用。</param>
/// <param name="language">界面语言，zh 或 en，先用这种语言识别。</param>
/// <param name="names">可以叫它的名字；Only 为 true 时只有叫名字才响应，名字后面的话也可以是听写。</param>
public sealed class WindowsRecognizer(Func<bool, IReadOnlyList<string>> phrases, Func<string> language, Func<(IReadOnlyList<string> Names, bool Only)>? names = null) : ILocalRecognizer
{
    private const int Rate = 16000;
    /// <summary>低于这个把握，词表里的话不算听到。没有听写作比较，或用的不是界面语言时，要求更高。</summary>
    private const double Sure = 0.6, VerySure = 0.9;
    /// <summary>音量的数字很多，互相接近，把握总是偏低；听错也只是音量不合适。</summary>
    private const double SureVolume = 0.25;
    private const string Volume = "volume", Call = "call";
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(10);

    private sealed class Ear(SpeechRecognitionEngine engine, bool english, bool dictation) : IDisposable
    {
        public readonly SpeechRecognitionEngine Engine = engine;
        public readonly bool English = english, Dictation = dictation;
        public Grammar? List, Extra, Volumes, Calls;
        public string ListKey = "", ExtraKey = "", NameKey = "-";
        /// <summary>能听的写法 → 用户写的名字。</summary>
        public Dictionary<string, string> Names = [];
        public HashSet<string> Known = [];
        public long ReadAt;
        public void Dispose() => Engine.Dispose();
    }

    private readonly BlockingCollection<(string Take, IReadOnlyList<string> Words, CancellationToken Ct, TaskCompletionSource<LocalText> Done)> _work = new();
    private readonly Dictionary<bool, Ear> _ears = []; // 只在识别线程中使用
    private int _started, _warmed;
    private volatile bool _available;

    /// <summary>用户可能在运行中安装，所以没有时每次重新查看。</summary>
    public bool Available => _available || (_available = Installed(false) is not null || Installed(true) is not null);

    /// <summary>装有这种语言的识别。没有英文的时，英文名字只能按中文读法听。</summary>
    public static bool Hears(bool english) => Installed(english) is not null;

    private static RecognizerInfo? Installed(bool english)
    {
        try
        {
            var all = SpeechRecognitionEngine.InstalledRecognizers().Where(r => r.Culture.TwoLetterISOLanguageName == (english ? "en" : "zh")).ToList();
            return all.FirstOrDefault(r => r.Culture.Name is "zh-CN" or "en-US") ?? all.FirstOrDefault();
        }
        catch (Exception e) when (IsSpeech(e)) { CoreLog.Error("不能读取已安装的语音识别", e); return null; }
    }

    private static bool IsSpeech(Exception e) => e is COMException or InvalidOperationException or PlatformNotSupportedException or ArgumentException or FormatException or UnauthorizedAccessException or IOException;

    public Task<LocalText> HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct)
    {
        var done = new TaskCompletionSource<LocalText>(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(take, words, done, ct);
        return done.Task;
    }

    /// <summary>读软件名单、建立词表和第一次识别都比较慢，监听开始时就做。</summary>
    public void Warm()
    {
        if (Interlocked.Exchange(ref _warmed, 1) == 1 || !Available) return;
        Send(Convert.ToBase64String(new byte[Rate * 3 * 2 / 5]), [], new(), CancellationToken.None);
    }

    private void Send(string take, IReadOnlyList<string> words, TaskCompletionSource<LocalText> done, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) == 0) new Thread(Loop) { IsBackground = true, Name = "OmniPilot local speech" }.Start();
        try { _work.Add((take, words, ct, done), CancellationToken.None); }
        catch (InvalidOperationException) { done.TrySetResult(LocalText.Nothing); } // 正在退出
    }

    private void Loop()
    {
        foreach (var (take, words, ct, done) in _work.GetConsumingEnumerable())
        {
            try { done.TrySetResult(ct.IsCancellationRequested ? LocalText.Nothing : Hear(Downsample(Convert.FromBase64String(take)), words)); }
            catch (Exception e) { CoreLog.Error("本机语音识别出错", e); done.TrySetResult(LocalText.Nothing); }
        }
        foreach (var ear in _ears.Values) ear.Dispose();
    }

    private LocalText Hear(byte[] pcm, IReadOnlyList<string> words)
    {
        bool english = language() == "en";
        var first = One(english, pcm, words, true);
        if (first is { Listed: true }) return first;
        // 界面语言没有听出来：另一种语言只认词表里的话
        return One(!english, pcm, words, first is null) is { } other && (other.Listed || first is null) ? other : first ?? LocalText.Nothing;
    }

    /// <summary>没有安装这种语言时返回 null。</summary>
    private LocalText? One(bool english, byte[] pcm, IReadOnlyList<string> words, bool main)
    {
        if (Open(english) is not { } ear) return null;
        Load(ear, words);
        using var sound = new MemoryStream(pcm);
        ear.Engine.SetInputToAudioStream(sound, new(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        try
        {
            if (ear.Engine.Recognize() is not { } r) return LocalText.Nothing;
            var text = CallName.Restore(r.Text, ear.Names);
            if (r.Grammar.Name == Call || r.Grammar is DictationGrammar && CallName.Called(text, [.. ear.Names.Values], out _))
            {
                // 名字后面是听写：名字本身要听得清楚，旁人的话才不会被当成在叫它
                var (sure, paused) = NameSure(r, ear.Names.Keys.Min(n => n.Length), pcm);
                CoreLog.Info($"本机识别到名字，把握 {sure:0.00}，停顿 {paused}，后面 {Redactor.Length(text)}");
                return new(text, r.Confidence, false) { Name = main || sure >= VerySure ? sure : 0, Paused = paused };
            }
            // “帮我”容易听成“当我”，后面正好是词表里的一句时改回来
            if (r.Grammar is DictationGrammar) return r.Text.StartsWith("当我", StringComparison.Ordinal) && ear.Known.Contains(r.Text[2..]) ? new("帮我" + r.Text[2..], r.Confidence) : new(r.Text, r.Confidence, false);
            CoreLog.Info($"本机识别 {Redactor.Length(r.Text)}，把握 {r.Confidence:0.00}");
            return r.Confidence >= (!main || !ear.Dictation ? VerySure : r.Grammar.Name == Volume ? SureVolume : Sure) ? new(text, r.Confidence) : LocalText.Nothing;
        }
        finally { ear.Engine.SetInputToNull(); }
    }

    /// <summary>名字的把握，和它后面是不是停顿了一下。</summary>
    private static (double Sure, bool Paused) NameSure(RecognitionResult r, int least, byte[] pcm)
    {
        double sure = 1;
        int length = 0, last = 0;
        for (; last < r.Words.Count; last++)
        {
            sure = Math.Min(sure, r.Words[last].Confidence);
            length += r.Words[last].Text.Length;
            if (length >= least) break;
        }
        if (last >= r.Words.Count - 1) return (sure, true); // 只有名字
        try
        {
            var name = r.GetAudioForWordRange(r.Words[0], r.Words[last]);
            // 词的位置从这句话的开头算起
            return (sure, Quiet(pcm, (r.Audio.AudioPosition + name.AudioPosition + name.Duration).TotalSeconds) >= Gap);
        }
        catch (Exception e) when (IsSpeech(e) || e is NotSupportedException) { return (sure, false); }
    }

    /// <summary>名字后面至少安静这么久，才算停顿。</summary>
    private const double Gap = 0.12;

    /// <summary>at 前后最长安静了几秒。比这句话最响的地方轻很多就算安静，不受音量大小影响。</summary>
    internal static double Quiet(byte[] pcm, double at)
    {
        const int frame = Rate / 100;
        var x = MemoryMarshal.Cast<byte, short>(pcm);
        var loud = new double[x.Length / frame];
        for (int i = 0; i < loud.Length; i++)
        {
            double sum = 0;
            foreach (var v in x.Slice(i * frame, frame)) sum += (double)v * v;
            loud[i] = Math.Sqrt(sum / frame);
        }
        double limit = loud.DefaultIfEmpty().Max() * 0.04;
        int run = 0, best = 0;
        for (int i = Math.Max(0, (int)((at - 0.15) * 100)); i < Math.Min(loud.Length, (int)((at + 0.45) * 100)); i++) best = Math.Max(best, run = loud[i] < limit ? run + 1 : 0);
        return best / 100.0;
    }

    private Ear? Open(bool english)
    {
        if (_ears.TryGetValue(english, out var old)) return old;
        if (Installed(english) is not { } info) return null;
        var engine = new SpeechRecognitionEngine(info) { BabbleTimeout = TimeSpan.Zero, InitialSilenceTimeout = TimeSpan.Zero };
        // 不根据听到的声音改动用户的识别配置，结果也不会随听过什么而变
        try { engine.UpdateRecognizerSetting("AdaptationOn", 0); }
        catch (Exception e) when (IsSpeech(e) || e is KeyNotFoundException) { CoreLog.Info("不能关闭语音识别的自动适应：" + e.Message); }
        bool dictation = true;
        try { engine.LoadGrammar(new DictationGrammar()); }
        catch (Exception e) when (IsSpeech(e)) { dictation = false; CoreLog.Warn("Windows 语音识别不能听写，只认词表：" + e.Message); }
        return _ears[english] = new(engine, english, dictation);
    }

    private void Load(Ear ear, IReadOnlyList<string> words)
    {
        // 名字可以和指令连在一起说，所以改了名字，每一份词表都要重新建立
        var (called, only) = names?.Invoke() ?? ([], false);
        var key = string.Join('\n', called) + only;
        if (key != ear.NameKey)
        {
            (ear.NameKey, ear.ReadAt) = (key, 0);
            foreach (var old in new[] { ear.List, ear.Extra, ear.Volumes, ear.Calls }) if (old is not null) ear.Engine.UnloadGrammar(old);
            (ear.List, ear.Extra, ear.Calls, ear.ListKey, ear.ExtraKey) = (null, null, null, "", "");
            ear.Names = Sounds(ear, called);
            ear.Engine.LoadGrammar(ear.Volumes = VolumeGrammar(ear));
            if (only && ear.Names.Count > 0 && ear.Dictation)
            {
                var b = new GrammarBuilder { Culture = ear.Engine.RecognizerInfo.Culture };
                b.Append(new Choices([.. ear.Names.Keys]));
                b.AppendDictation();
                ear.Engine.LoadGrammar(ear.Calls = new(b) { Name = Call });
            }
        }
        // 新装的软件也要能说
        if (ear.List is null || Environment.TickCount64 - ear.ReadAt > Refresh.TotalMilliseconds)
        {
            ear.ReadAt = Environment.TickCount64;
            var fixedOnes = phrases(ear.English);
            ear.Known = [.. fixedOnes, .. Volumes(ear.English)];
            Swap(ear, ref ear.List, ref ear.ListKey, [.. fixedOnes]);
        }
        Swap(ear, ref ear.Extra, ref ear.ExtraKey, [.. words, .. ear.Names.Keys]);
    }

    /// <summary>
    /// 这种语言能听的名字。中文名字往往不在识别器的词典里，会被听写成同音字：用 Windows 朗读念一遍（不出声），
    /// 看识别器写成什么，这些写法也算叫了它。只要第一个字相同的，“孝严”这类容易和别的话相混。
    /// </summary>
    private static Dictionary<string, string> Sounds(Ear ear, IReadOnlyList<string> names)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names.Where(n => CallName.IsLatin(n) == ear.English)) all.TryAdd(n, n);
        if (ear.English) return all;
        foreach (var n in names) foreach (var way in CallName.InChinese(n)) all.TryAdd(way, n);
        if (!ear.Dictation || all.Count == 0) return all;
        try
        {
            using var tts = new SpeechSynthesizer();
            if (tts.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "zh") is not { } voice) return all;
            tts.SelectVoice(voice.VoiceInfo.Name);
            ear.Engine.MaxAlternates = 10;
            foreach (var n in names.Where(n => !CallName.IsLatin(n)))
                foreach (int rate in new[] { 0, -3 })
                {
                    tts.Rate = rate;
                    foreach (var s in Spellings(ear.Engine, tts, n)) all.TryAdd(s, n);
                }
        }
        catch (Exception e) when (IsSpeech(e)) { CoreLog.Warn("不能准备名字的同音写法，只按原来的写法听：" + e.Message); }
        CoreLog.Info($"名字 {names.Count} 个，写法 {all.Count} 种");
        return all;
    }

    private static List<string> Spellings(SpeechRecognitionEngine engine, SpeechSynthesizer tts, string name)
    {
        var format = new SpeechAudioFormatInfo(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
        var quiet = new byte[Rate * 3 / 10 * 2];
        using var said = new MemoryStream();
        tts.SetOutputToAudioStream(said, format);
        tts.Speak(name);
        tts.SetOutputToNull();
        using var sound = new MemoryStream([.. quiet, .. said.ToArray(), .. quiet]);
        engine.SetInputToAudioStream(sound, format);
        try { return [.. (engine.Recognize()?.Alternates ?? []).Where(a => a.Confidence >= 0.3).Select(a => a.Text.Replace(" ", "")).Where(t => t.Length == name.Length && t[0] == name[0])]; }
        finally { engine.SetInputToNull(); }
    }

    private static void Swap(Ear ear, ref Grammar? now, ref string key, IReadOnlyList<string> all)
    {
        var list = all.Where(w => w.Any(char.IsLetterOrDigit)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var next = string.Join('\n', list);
        if (now is not null && next == key || list.Length == 0 && now is null) return;
        if (now is not null) ear.Engine.UnloadGrammar(now);
        (now, key) = (null, next);
        if (list.Length == 0) return;
        var b = Start(ear);
        b.Append(new Choices(list));
        now = new(b);
        ear.Engine.LoadGrammar(now);
    }

    private static GrammarBuilder Start(Ear ear)
    {
        var b = new GrammarBuilder { Culture = ear.Engine.RecognizerInfo.Culture };
        if (ear.Names.Count > 0) b.Append(new GrammarBuilder(new Choices([.. ear.Names.Keys])), 0, 1);
        b.Append(new GrammarBuilder(new Choices(ear.English ? PoliteEn : PoliteZh)), 0, 1);
        return b;
    }

    /// <summary>和 Volumes 的内容相同，但分成几段。平铺成两百句时，有些数字完全听不出来。</summary>
    private static Grammar VolumeGrammar(Ear ear)
    {
        var (b, english) = (Start(ear), ear.English);
        b.Append(english ? "set the volume to" : "音量调到");
        if (!english) b.Append("百分之", 0, 1);
        b.Append(new Choices([.. Enumerable.Range(0, 101).Select(n => english ? n.ToString() : Chinese(n))]));
        if (english) b.Append("percent", 0, 1);
        return new(b) { Name = Volume };
    }

    private static readonly string[] PoliteZh = ["请", "帮我", "请帮我", "麻烦你", "给我"], PoliteEn = ["please", "can you"];
    private static readonly string[] Digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"];

    /// <summary>“音量调到三十五”“音量调到百分之三十五”。引擎的词表只有整十的百分数。</summary>
    internal static IEnumerable<string> Volumes(bool english) => Enumerable.Range(0, 101).SelectMany(n =>
    {
        if (english) return new[] { $"set the volume to {n}", $"set the volume to {n} percent" };
        return ["音量调到" + Chinese(n), "音量调到百分之" + Chinese(n)];
    });

    private static string Chinese(int n) => n == 100 ? "一百" : n < 10 ? Digits[n] : (n < 20 ? "" : Digits[n / 10]) + "十" + (n % 10 == 0 ? "" : Digits[n % 10]);

    /// <summary>48 kHz 变为 16 kHz。先滤掉 7 kHz 以上的声音，否则会混进说话声里。</summary>
    internal static byte[] Downsample(byte[] pcm)
    {
        var x = MemoryMarshal.Cast<byte, short>(pcm);
        var y = new byte[x.Length / 3 * 2];
        for (int i = 0; i < y.Length / 2; i++)
        {
            double v = 0;
            for (int k = 0; k < Filter.Length; k++) if (i * 3 + k - Filter.Length / 2 is >= 0 and var j && j < x.Length) v += x[j] * Filter[k];
            BitConverter.TryWriteBytes(y.AsSpan(i * 2), (short)Math.Clamp(v, short.MinValue, short.MaxValue));
        }
        return y;
    }

    private static readonly double[] Filter = MakeFilter();
    private static double[] MakeFilter()
    {
        const int n = 31;
        var h = Enumerable.Range(0, n).Select(i => (i - n / 2, 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (n - 1)))).Select(p => p.Item2 * (p.Item1 == 0 ? 2 * 7000 / 48000.0 : Math.Sin(2 * Math.PI * 7000 / 48000 * p.Item1) / (Math.PI * p.Item1))).ToArray();
        var sum = h.Sum();
        return [.. h.Select(v => v / sum)];
    }

    public void Dispose() => _work.CompleteAdding();
}
