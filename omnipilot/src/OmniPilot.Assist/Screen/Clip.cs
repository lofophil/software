using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using OmniPilot.Core.Store;

namespace OmniPilot.Assist.Screen;

/// <summary>剪贴板。其他软件可能正占用它，所以每一步都重试。必须在界面线程使用。</summary>
internal static class ClipText
{
    [DllImport("user32")] public static extern uint GetClipboardSequenceNumber();

    private static T? Try<T>(Func<T> f, string what)
    {
        for (int i = 0; ; i++)
            try { return f(); }
            catch (Exception e) when (e is COMException or ExternalException or OutOfMemoryException)
            {
                if (i < 8) { Thread.Sleep(25); continue; }
                CoreLog.Warn($"剪贴板{what}失败：{e.Message}");
                return default;
            }
    }

    /// <summary>成功返回 true。</summary>
    public static bool SetText(string s) => Try(() => { Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, s), true); return true; }, "写入");
    public static string GetText() => Try(() => Clipboard.ContainsText() ? Clipboard.GetText() : "", "读取") ?? "";

    /// <summary>保存现在的全部内容，返回还原的方法。对方软件关闭后仍能还原，所以要复制数据而不是引用。</summary>
    public static Action Keep()
    {
        var copy = new DataObject();
        int kept = 0;
        if (Try(Clipboard.GetDataObject, "读取") is { } now)
            foreach (var f in now.GetFormats(false))
                try
                {
                    // 图元文件等句柄不能复制；系统会从其他格式重新生成
                    if (f is "EnhancedMetafile" or "MetaFilePict") continue;
                    if (now.GetData(f, false) is { } data) { copy.SetData(f, data is MemoryStream m ? new MemoryStream(m.ToArray()) : data, false); kept++; }
                }
                catch (Exception e) when (e is COMException or ExternalException or OutOfMemoryException or NotSupportedException or IOException) { CoreLog.Info($"剪贴板格式 {f} 不能保留"); }
        return () => Try(() => { if (kept == 0) Clipboard.Clear(); else Clipboard.SetDataObject(copy, true); return true; }, "还原");
    }

    public static Task<T> On<T>(Dispatcher ui, Func<T> f) => ui.InvokeAsync(f).Task;
}
