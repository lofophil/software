using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OmniPilot.Engine.Direct;

/// <summary>打开软件、文件和网址，返回启动的进程编号，不知道时为 0。测试时用替身。</summary>
public interface ILauncher
{
    int App(AppEntry app);
    int File(string path);
    int Url(string url);
    /// <summary>在新的窗口中打开文件夹、磁盘或“此电脑”，即使已经有窗口在显示它。</summary>
    int NewFolder(string path) => File(path);
}

public interface IVolume
{
    /// <summary>0–100。</summary>
    int Level { get; set; }
    bool Muted { get; set; }
}

/// <summary>关机和重启。自动测试一律用替身。</summary>
public interface IPowerControl
{
    void ShutDown();
    void Restart();
}

public sealed class ShellLauncher : ILauncher
{
    private static int Open(string target)
    {
        using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
        try { return p?.Id ?? 0; }
        catch (InvalidOperationException) { return 0; } // 由已经在运行的程序打开，没有新的进程
    }

    public int App(AppEntry app) => Open(app.Target);
    public int File(string path) => Open(path);
    public int Url(string url) => Open(url);

    /// <summary>直接打开文件夹时，Windows 会切换到正在显示它的窗口；由 explorer.exe 打开才会新开。窗口属于原来的资源管理器，所以没有进程编号。</summary>
    public int NewFolder(string path)
    {
        // 自己加引号：路径里可能有空格和逗号，资源管理器把逗号当作参数的分隔
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{path}\"") { UseShellExecute = false });
        return 0;
    }
}

internal sealed class PowerControl : IPowerControl
{
    // 不带 /f：有没保存的内容时，由那个软件提醒用户
    private static void Run(string mode)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), [mode, "/t", "0"]) { CreateNoWindow = true, UseShellExecute = false });
    }

    public void ShutDown() => Run("/s");
    public void Restart() => Run("/r");
}

/// <summary>默认播放设备的主音量。没有播放设备时抛出 COMException。</summary>
internal sealed class SystemVolume : IVolume
{
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints();
        void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(in Guid iid, int context, nint args, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar(float level, in Guid context);
        void GetMasterVolumeLevel();
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        void SetMute(int mute, in Guid context);
        void GetMute(out int mute);
    }

    private static T With<T>(Func<IEndpointVolume, T> f)
    {
        var e = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        e.GetDefaultAudioEndpoint(0, 1, out var d);
        d.Activate(typeof(IEndpointVolume).GUID, 23, 0, out var o);
        return f((IEndpointVolume)o);
    }

    public int Level
    {
        get => With(v => { v.GetMasterVolumeLevelScalar(out var l); return (int)Math.Round(l * 100); });
        set => With(v => { v.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 100) / 100f, Guid.Empty); return 0; });
    }

    public bool Muted
    {
        get => With(v => { v.GetMute(out var m); return m != 0; });
        set => With(v => { v.SetMute(value ? 1 : 0, Guid.Empty); return 0; });
    }
}
