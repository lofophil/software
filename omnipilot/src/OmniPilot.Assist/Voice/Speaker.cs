using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using OmniPilot.Core.Store;

namespace OmniPilot.Assist.Voice;

/// <summary>NoVoice：Windows 没有这种语言的朗读语音；NoDevice：没有可用的声音输出。</summary>
public enum SpeakEnd { Finished, Stopped, NoVoice, NoDevice }

/// <summary>没有语音对话时，把回答读出来。测试用替身，不发出真实声音。</summary>
public interface ISpeaker : IDisposable
{
    /// <summary>读完或停止后返回。一次只读一段。</summary>
    Task<SpeakEnd> SpeakAsync(string text, CancellationToken ct);
}

/// <summary>
/// Windows 自带的朗读（SAPI），离线，不用额度，也不产生费用。中文内容用中文语音，其他用英文语音。
/// 每次重新创建，这样用户换了耳机或远程连接后，声音从现在的默认设备出来。
/// </summary>
public sealed class WindowsSpeaker : ISpeaker
{
    private const int Async = 1, Purge = 2, NotXml = 16;
    private const string OneCore = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices";
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(3);

    private readonly BlockingCollection<(string Text, CancellationToken Ct, TaskCompletionSource<SpeakEnd> Done)> _work = new();
    private readonly object? _output;
    private int _started;

    public WindowsSpeaker() { }

    /// <summary>测试使用：声音写到内存流（SAPI.SpMemoryStream），不从扬声器出来。</summary>
    internal WindowsSpeaker(object output) => _output = output;

    public Task<SpeakEnd> SpeakAsync(string text, CancellationToken ct)
    {
        var done = new TaskCompletionSource<SpeakEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.Exchange(ref _started, 1) == 0) new Thread(Loop) { IsBackground = true, Name = "OmniPilot speech" }.Start();
        try { _work.Add((text, ct, done), CancellationToken.None); }
        catch (InvalidOperationException) { done.TrySetResult(SpeakEnd.Stopped); } // 正在退出
        return done.Task;
    }

    private void Loop()
    {
        foreach (var (text, ct, done) in _work.GetConsumingEnumerable())
        {
            try { done.TrySetResult(ct.IsCancellationRequested ? SpeakEnd.Stopped : Speak(text, ct)); }
            catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or FileNotFoundException)
            {
                CoreLog.Error("朗读出错", e);
                done.TrySetResult(SpeakEnd.NoDevice);
            }
        }
    }

    private SpeakEnd Speak(string text, CancellationToken ct)
    {
        if (Create("SAPI.SpVoice") is not { } created) return SpeakEnd.NoVoice;
        dynamic voice = created;
        try
        {
            if (Voice(voice, text) is not { } token) return SpeakEnd.NoVoice;
            voice.Voice = token;
            if (_output is not null) voice.AudioOutputStream = _output;
            else if ((int)voice.GetAudioOutputs("", "").Count == 0) return SpeakEnd.NoDevice;
            voice.Speak(text, Async | NotXml);
            for (long from = Environment.TickCount64; !(bool)voice.WaitUntilDone(30);)
            {
                if (!ct.IsCancellationRequested && Environment.TickCount64 - from < Longest.TotalMilliseconds) continue;
                voice.Speak("", Async | Purge);
                return SpeakEnd.Stopped;
            }
            return SpeakEnd.Finished;
        }
        finally { _ = Marshal.FinalReleaseComObject(created); }
    }

    private static object? Create(string id) => Type.GetTypeFromProgID(id) is { } t ? Activator.CreateInstance(t) : null;

    /// <summary>中文内容只用中文语音；英文内容先用英文语音，没有时中文语音也能读。</summary>
    private static object? Voice(dynamic voice, string text)
    {
        foreach (var language in IsChinese(text) ? new[] { "804", "404", "C04" } : ["409", "809", "C09", "804"])
        {
            dynamic list = voice.GetVoices("Language=" + language, "");
            if ((int)list.Count > 0) return list.Item(0);
            // 较新的 Windows 把一部分语音登记在另一个位置
            if (Create("SAPI.SpObjectTokenCategory") is not { } category) continue;
            try
            {
                ((dynamic)category).SetId(OneCore, false);
                dynamic more = ((dynamic)category).EnumerateTokens("Language=" + language, "");
                if ((int)more.Count > 0) return more.Item(0);
            }
            catch (COMException e) { CoreLog.Info("没有另外登记的朗读语音：" + e.Message); }
        }
        return null;
    }

    internal static bool IsChinese(string text) => text.Any(c => c is >= '一' and <= '鿿');

    public void Dispose() => _work.CompleteAdding();
}
