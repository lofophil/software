using System.Text.Json;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine.Sources;

namespace OmniPilot.Assist.Voice;

/// <summary>
/// 测试用：代替语音页面和语音服务。不使用麦克风、扬声器和网络，由测试告诉它“听到了什么”，并把上传、对话和说出的文字写成记录。
/// 只在启动时写明了替身配置时使用，见 dev-notes/App.md。
/// </summary>
/// <param name="record">写一条记录：名称和内容。</param>
/// <param name="ears">用 WAV 文件代替麦克风时的真实页面，只用来判断有没有人说话。</param>
public sealed class VoiceStandIn(Action<string, object> record, IVoicePage? ears = null) : IVoicePage, ILocalRecognizer
{
    private readonly object _lock = new();
    private readonly Queue<string> _speeches = new();
    private bool _mic, _open, _play, _linked, _uploading, _listening, _local;
    private int _id, _delegations;
    private string _source = "", _last = "", _replay = "";
    private Link? _link;
    private CancellationTokenSource? _speech;

    /// <summary>false：没有麦克风。</summary>
    public bool HasMicrophone { get; set; } = true;
    /// <summary>不为空时，订阅语音用这个原因拒绝连接。</summary>
    public string Refuse { get; set; } = "";
    /// <summary>和 Refuse 一起使用：原因是断网，会自己恢复。</summary>
    public bool Offline { get; set; }
    /// <summary>说一个字用多少毫秒。</summary>
    public int MsPerChar { get; set; } = 60;
    /// <summary>true：这台电脑装有 Windows 语音识别，订阅语音不能用时改由本机识别，HearAsync 的文字当作识别结果。默认 false，和没有安装时相同。</summary>
    public bool LocalRecognizer { get; set; }

    bool ILocalRecognizer.Available => LocalRecognizer;
    Task<LocalText> ILocalRecognizer.HearAsync(string take, IReadOnlyList<string> words, CancellationToken ct) => Task.FromResult(new LocalText(take));

    public event Action<PageEvent>? Received;
    private void Raise(PageEvent e) => Received?.Invoke(e);

    // ---------- 页面 ----------

    public void Microphone(bool on)
    {
        if (ears is not null && !_listening) { _listening = true; ears.Received += OnEars; }
        if (ears is not null) { ears.Microphone(on); return; }
        Heard(on && !HasMicrophone ? new("mic") { Error = "NotFoundError" } : new("mic") { On = on });
    }

    private void OnEars(PageEvent e)
    {
        if (e.Type is "mic") Heard(e);
        else if (e.Type is "speech" or "level") { if (e.Type == "speech") record("sound", new { on = e.On }); Raise(e); }
    }

    private void Heard(PageEvent e)
    {
        lock (_lock) _mic = e.On;
        record("microphone", new { on = e.On, error = e.Error });
        Raise(e);
        Uploading();
    }

    public void Capture(bool on, bool drop = false) { lock (_lock) _open = on; ears?.Capture(on, drop); Uploading(); }
    public void Standby(bool on) => ears?.Standby(on);

    public void Local(bool on, bool whole = false)
    {
        lock (_lock) { if (_local == on) return; _local = on; }
        record("local_voice", new { on });
    }

    /// <summary>叫了名字、要由语音服务回答的话：连接后把刚才那句话交给它。</summary>
    public void Replay() { lock (_lock) _replay = _last; }

    /// <summary>现在说的话会不会离开本机。</summary>
    private void Uploading()
    {
        bool now;
        lock (_lock) { now = _mic && _open && _id > 0; if (now == _uploading) return; _uploading = now; }
        record("upload", new { on = now });
    }

    public void Connect(int id)
    {
        lock (_lock) (_id, _linked) = (id, false);
        record("session_start", new { id });
        Uploading();
        Raise(new("offer") { Id = id, Data = "stand-in" });
    }

    public void Answer(int id, string sdp)
    {
        lock (_lock) { if (id != _id) return; _linked = true; }
        record("session_live", new { id, source = _source });
        Raise(new("link") { Id = id, On = true });
        string again;
        Link? link;
        lock (_lock) (again, _replay, link) = (_replay, "", _link);
        if (again.Length == 0) return;
        record("heard", new { text = again, done = true, replayed = true });
        link?.Tell(new("user_done", again));
        link?.Tell(new("delegate", again, "standin-" + Interlocked.Increment(ref _delegations)));
    }

    public void Hang()
    {
        int id;
        lock (_lock) { (id, _id, _linked, _link) = (_id, 0, false, null); _speeches.Clear(); }
        _speech?.Cancel();
        if (id > 0) record("session_end", new { id });
        Uploading();
    }

    public void Play(bool on)
    {
        lock (_lock) { _play = on; if (!on) _speeches.Clear(); }
        if (!on) _speech?.Cancel();
    }

    /// <summary>API 语音从页面发出的消息。</summary>
    public void SendEvent(string json)
    {
        var e = JsonDocument.Parse(json).RootElement;
        if (e.TryGetProperty("type", out var t) && t.GetString() == "session.commentary.append") Speak(e.GetProperty("content").GetString()!);
    }

    // ---------- 说 ----------

    private void Speak(string text)
    {
        lock (_lock)
        {
            if (!_play) { record("session_speech_silent", new { text }); return; }
            _speeches.Enqueue(text);
            if (_speech is not null) return;
            _speech = new();
        }
        _ = Task.Run(PlayAsync);
    }

    private async Task PlayAsync()
    {
        Raise(new("playing") { On = true });
        while (true)
        {
            string text;
            CancellationToken ct;
            lock (_lock)
            {
                if (_speech!.IsCancellationRequested || !_speeches.TryDequeue(out text!)) { _speech = null; break; }
                ct = _speech.Token;
            }
            var from = Environment.TickCount64;
            record("session_speech_start", new { text });
            bool stopped = false;
            try { await Task.Delay(text.Length * MsPerChar, ct).ConfigureAwait(false); } catch (OperationCanceledException) { stopped = true; }
            record("session_speech_end", new { text, stopped, after_ms = Environment.TickCount64 - from });
        }
        Raise(new("playing") { On = false });
    }

    // ---------- 听：由测试触发 ----------

    /// <summary>只有声音，没有话。</summary>
    public void Sound(bool on) => Raise(new("speech") { On = on });

    /// <summary>插话：页面听到用户开口，立即停止播放。</summary>
    public void Barge() { _speech?.Cancel(); Raise(new("barge")); }

    /// <summary>
    /// 说一句话。没有对话时，先由声音引起连接，和真实情况相同。done 为 false 表示话还没说完；
    /// delegate 为 true 表示语音服务认为这句话是对软件说的，请它处理。返回软件有没有听到。
    /// late 不为空时，先送出没有定稿的文字，定稿和转交在说完以后过一段时间才到，和真实的语音服务相同。
    /// </summary>
    public async Task<bool> HearAsync(string text, bool done, bool delegated, LateText? late = null)
    {
        if (!_mic) { record("not_heard", new { text, why = "microphone_off" }); return false; }
        Sound(true);
        for (int i = 0; i < 60 && !_linked && !_local; i++) await Task.Delay(50).ConfigureAwait(false);
        int id;
        Link? link;
        bool open;
        lock (_lock) (id, link, open) = (_linked ? _id : 0, _link, _open);
        if (_local && open)
        {
            record("heard", new { text, done, local = true });
            lock (_lock) _last = text;
            if (done) Raise(new("take") { Data = text });
            Sound(false);
            return true;
        }
        if (id == 0 || !open)
        {
            Sound(false);
            record("not_heard", new { text, why = id == 0 ? "no_session" : "not_uploaded" });
            return false;
        }
        record("heard", new { text, done });
        void Api(object e) => Raise(new("event") { Id = id, Data = JsonSerializer.Serialize(e) });
        if (link is null) Api(new { type = "session.input_transcript.delta", delta = text });
        else if (late is not null && done)
        {
            link.Tell(new("user_delta", text));
            Sound(false);
            var d = "standin-" + Interlocked.Increment(ref _delegations);
            _ = LaterAsync(late.FinalMs, () => { record("heard_final", new { text }); link.Tell(new("user_done", text)); });
            if (delegated) _ = LaterAsync(late.DelegateMs, () => { record("heard_delegate", new { text = late.DelegateText ?? text }); link.Tell(new("delegate", late.DelegateText ?? text, d)); });
            return true;
        }
        else if (done) link.Tell(new("user_done", text));
        else link.Tell(new("user_delta", text));
        if (delegated && done)
        {
            var d = "standin-" + Interlocked.Increment(ref _delegations);
            if (link is null) Api(new { type = "session.delegation.created", delegation = new { id = d } }); else link.Tell(new("delegate", text, d));
        }
        Sound(false);
        return true;
    }

    private static async Task LaterAsync(int ms, Action tell) { await Task.Delay(ms).ConfigureAwait(false); tell(); }

    /// <summary>语音服务自己说一句话（不是任务的结果）。</summary>
    public void Reply(string text)
    {
        Link? link;
        int id;
        lock (_lock) (link, id) = (_link, _id);
        if (id == 0) return;
        if (link is null) Raise(new("event") { Id = id, Data = JsonSerializer.Serialize(new { type = "session.output_transcript.delta", delta = text }) });
        else { link.Tell(new("reply_delta", text)); link.Tell(new("reply_done", text)); }
        Speak(text);
    }

    /// <summary>API 语音报告这次对话已经用了多少秒。</summary>
    public void Seconds(double value)
    {
        int id;
        lock (_lock) id = _id;
        if (_link is { } l) l.Tell(new("seconds", Seconds: value));
        else Raise(new("event") { Id = id, Data = JsonSerializer.Serialize(new { type = "session.usage.updated", usage = new { seconds = value } }) });
    }

    // ---------- 语音服务 ----------

    /// <summary>api 为 true 且填写了本机的模拟 API 时，使用真实的 API 语音代码，只换地址；其他情况由这里代替。</summary>
    internal IVoiceLink Create(string source, ITextCatalog text, Func<IVoiceLink>? local)
    {
        _source = source;
        if (local is not null) { lock (_lock) _link = null; return local(); }
        var link = new Link(this, source, text);
        lock (_lock) _link = link;
        return link;
    }

    private sealed class Link(VoiceStandIn owner, string source, ITextCatalog text) : IVoiceLink
    {
        public string Source => source == "api" ? SourceIds.OpenAi : SourceIds.Codex;
        public event Action<LinkEvent>? Received;
        public void Tell(LinkEvent e) => Received?.Invoke(e);
        public Task<string> StartAsync(string offer, CancellationToken ct) => source != "api" && owner.Refuse is { Length: > 0 } why
            ? Task.FromException<string>(new VoiceUnavailableException(text.Format("assist.voice.fail.refused", why), owner.Offline)) : Task.FromResult("stand-in");
        public void OnPageEvent(string json) { }
        public Task SayAsync(string s, string? delegation, CancellationToken ct) { owner.Speak(s); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose() { Hang(); ears?.Dispose(); }
}

/// <summary>说完以后，定稿和转交过多少毫秒才到。DelegateText：语音服务改写过的内容。只用于订阅语音的替身。</summary>
public sealed record LateText(int FinalMs, int DelegateMs, string? DelegateText = null);

/// <summary>测试用：代替 Windows 朗读，不发出声音，把文字、开始和停止写成记录。</summary>
public sealed class SpeakerStandIn(Action<string, object> record) : ISpeaker
{
    public int MsPerChar { get; set; } = 60;
    /// <summary>finished、no_voice 或 no_device。</summary>
    public string Result { get; set; } = "finished";

    public async Task<SpeakEnd> SpeakAsync(string text, CancellationToken ct)
    {
        if (Result != "finished") { record("speech_unavailable", new { text, why = Result }); return Result == "no_voice" ? SpeakEnd.NoVoice : SpeakEnd.NoDevice; }
        var from = Environment.TickCount64;
        record("speech_start", new { text });
        bool stopped = false;
        try { await Task.Delay(text.Length * MsPerChar, ct).ConfigureAwait(false); } catch (OperationCanceledException) { stopped = true; }
        record("speech_end", new { text, stopped, after_ms = Environment.TickCount64 - from });
        return stopped ? SpeakEnd.Stopped : SpeakEnd.Finished;
    }

    public void Dispose() { }
}
