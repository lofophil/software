using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using OmniPilot.Core.Store;

namespace OmniPilot.Assist.Voice;

/// <summary>
/// 语音页面发来的消息。Type：mic（On、Error）、speech（On）、level、playing（On）、barge、offer（Data=SDP）、link（On、Error）、event（Data=JSON）、
/// take（本机识别时说完的一句话，Data 为 Base64 的 16 位、48 kHz、单声道声音；在同一句的 speech 结束之前发来），
/// early（安静了约 0.2 秒，先交出这一句，还不能算说完）、pause（安静了约 0.32 秒）、resume（又开口了，early 作废）。
/// take 的 Same 为 true 时没有 Data：和刚才的 early 是同一句，后面只有安静。
/// Id 是连接编号，用来丢弃旧连接的消息。
/// </summary>
public sealed record PageEvent(string Type)
{
    public bool On { get; init; }
    public int Id { get; init; }
    public double Level { get; init; }
    public string Data { get; init; } = "";
    public bool Same { get; init; }
    public string Error { get; init; } = "";
}

/// <summary>麦克风、播放和 WebRTC。测试用替身。方法可以在任意线程调用，事件可能在任意线程触发。</summary>
public interface IVoicePage : IDisposable
{
    event Action<PageEvent>? Received;
    void Microphone(bool on);
    /// <summary>是否收下声音准备上传。关闭后，新的声音不再送出；drop 同时丢掉还没有送出的。</summary>
    void Capture(bool on, bool drop = false);
    /// <summary>待命时要更长的声音才算说话，避免敲键盘等短声音引起连接。</summary>
    void Standby(bool on);
    /// <summary>
    /// 由本机识别：Capture 打开时，一句话说完后用 take 交给主程序，声音不离开电脑。whole 用于按住说话，中间停顿不分开，关闭 Capture 时才算说完。
    /// </summary>
    void Local(bool on, bool whole = false) { }
    /// <summary>early 的内容已经执行：这一句里只留下之后的声音，不能再执行一次。</summary>
    void Cut() { }
    /// <summary>连接没有成功：留下等待上传的声音，接着打开 Local 时由本机识别，刚说的话不会丢。</summary>
    void Keep() { }
    /// <summary>把本机刚识别过的一句放进等待上传的队列：叫了名字以后，这句话要由语音服务回答。</summary>
    void Replay() { }
    void Connect(int id);
    void Answer(int id, string sdp);
    /// <summary>关闭连接，播放立即停止。</summary>
    void Hang();
    void Play(bool on);
    void SendEvent(string json);
}

/// <summary>内置页面放在不显示的 WebView2 中。只有这个页面能用麦克风，不能打开其他地址。</summary>
public sealed class WebVoicePage : IVoicePage
{
    private const string Origin = "https://voice.omnipilot.invalid/";
    /// <summary>不显示窗口的 WebView2 使用的父窗口。</summary>
    private const nint MessageOnly = -3;

    private readonly Dispatcher _ui;
    private readonly string _dir;
    private readonly string? _arguments;
    private readonly Queue<string> _waiting = new();
    private CoreWebView2Controller? _controller;
    private bool _started, _ready, _disposed;

    public event Action<PageEvent>? Received;

    /// <param name="extraArguments">只由测试使用，例如用文件代替麦克风。</param>
    public WebVoicePage(Dispatcher ui, string dataDir, string? extraArguments = null) => (_ui, _dir, _arguments) = (ui, dataDir, extraArguments);

    /// <summary>已安装的 WebView2 版本；没有安装时为 null。</summary>
    public static string? Runtime()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { return null; }
    }

    public void Microphone(bool on) => Post(new { type = "mic", on });
    public void Capture(bool on, bool drop) => Post(new { type = "capture", on, drop });
    public void Standby(bool on) => Post(new { type = "need", value = on ? 10 : 5 });
    public void Local(bool on, bool whole) => Post(new { type = "local", value = !on ? 0 : whole ? 2 : 1 });
    public void Cut() => Post(new { type = "cut" });
    public void Keep() => Post(new { type = "keep" });
    public void Replay() => Post(new { type = "replay" });
    public void Connect(int id) => Post(new { type = "connect", id });
    public void Answer(int id, string sdp) => Post(new { type = "answer", id, data = sdp });
    public void Hang() => Post(new { type = "hang" });
    public void Play(bool on) => Post(new { type = "play", on });
    public void SendEvent(string json) => Post(new { type = "event", data = json });

    private void Post(object message)
    {
        var json = JsonSerializer.Serialize(message);
        _ui.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (_ready) { _controller!.CoreWebView2.PostWebMessageAsJson(json); return; }
            _waiting.Enqueue(json);
            if (!_started) { _started = true; _ = StartAsync(); }
        });
    }

    private async Task StartAsync()
    {
        try
        {
            // 没有显示的页面也要能播放；其余参数保持默认
            var options = new CoreWebView2EnvironmentOptions($"--autoplay-policy=no-user-gesture-required {_arguments}".Trim());
            var env = await CoreWebView2Environment.CreateAsync(null, _dir, options);
            var c = await env.CreateCoreWebView2ControllerAsync(MessageOnly);
            if (_disposed) { c.Close(); return; }
            _controller = c;
            var web = c.CoreWebView2;
            web.Settings.AreDevToolsEnabled = web.Settings.AreDefaultContextMenusEnabled = web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsPasswordAutosaveEnabled = web.Settings.IsGeneralAutofillEnabled = web.Settings.IsStatusBarEnabled = false;
            web.NavigationStarting += (_, e) => e.Cancel = !IsOwn(e.Uri);
            web.FrameNavigationStarting += (_, e) => e.Cancel = true;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.PermissionRequested += (_, e) =>
            {
                e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone && IsOwn(e.Uri) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                e.SavesInProfile = false;
            };
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_, e) => e.Response = Serve(env, e.Request.Uri);
            web.WebMessageReceived += (_, e) => { if (IsOwn(e.Source)) OnMessage(e.WebMessageAsJson); };
            web.ProcessFailed += (_, e) =>
            {
                CoreLog.Warn("语音页面出错：" + e.ProcessFailedKind);
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
                Reset();
                Received?.Invoke(new("mic") { Error = "PageCrashed" });
            };
            web.Navigate(Origin + "voice.html");
        }
        catch (Exception e)
        {
            // 没有安装 WebView2、数据文件夹不能写等：只停用语音
            CoreLog.Error("语音页面不能启动", e);
            Reset();
            Received?.Invoke(new("mic") { Error = e is WebView2RuntimeNotFoundException ? "NoWebView2" : "PageFailed" });
        }
    }

    private void Reset()
    {
        (_ready, _started) = (false, false);
        _waiting.Clear();
        var c = _controller;
        _controller = null;
        try { c?.Close(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { CoreLog.Info("关闭语音页面：" + e.Message); }
    }

    private static bool IsOwn(string uri) => uri.StartsWith(Origin, StringComparison.Ordinal);

    private static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment env, string uri)
    {
        var name = IsOwn(uri) ? uri[Origin.Length..] : "";
        var file = name is "voice.html" or "voice.js" or "worklet.js" ? Assembly.GetExecutingAssembly().GetManifestResourceStream("page/" + name) : null;
        return file is null ? env.CreateWebResourceResponse(null, 403, "Forbidden", "")
            : env.CreateWebResourceResponse(file, 200, "OK", $"Content-Type: {(name.EndsWith("html") ? "text/html" : "text/javascript")}; charset=utf-8\nCache-Control: no-store");
    }

    private void OnMessage(string json)
    {
        var m = JsonDocument.Parse(json).RootElement;
        string S(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var type = S("type");
        if (type == "ready")
        {
            _ready = true;
            while (_waiting.TryDequeue(out var w)) _controller!.CoreWebView2.PostWebMessageAsJson(w);
            return;
        }
        Received?.Invoke(new(type)
        {
            On = m.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True, Id = m.TryGetProperty("id", out var id) && id.TryGetInt32(out var i) ? i : 0,
            Level = m.TryGetProperty("level", out var l) ? l.GetDouble() : 0, Data = S("data"), Error = S("error"), Same = m.TryGetProperty("same", out var same) && same.ValueKind == JsonValueKind.True,
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        void Close() { _disposed = true; Reset(); }
        if (_ui.CheckAccess()) Close(); else _ui.Invoke(Close);
    }
}
