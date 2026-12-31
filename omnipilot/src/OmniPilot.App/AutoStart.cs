using Microsoft.Win32;
using OmniPilot.Core.Contracts;
using OmniPilot.Core.Store;

namespace OmniPilot.App;

/// <summary>当前用户的开机启动项。</summary>
public interface IAutoStart
{
    /// <summary>现在登记的命令；没有登记时为 null。</summary>
    string? Command { get; set; }
    /// <summary>用户在任务管理器中关闭了它。软件不改这个选择，只提示。</summary>
    bool Blocked { get; }
}

public sealed class RegistryAutoStart : IAutoStart
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", Name = "OmniPilot";

    public string? Command
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Run); return k?.GetValue(Name) as string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Run);
            if (value is null) k.DeleteValue(Name, false); else k.SetValue(Name, value);
        }
    }

    public bool Blocked { get { using var k = Registry.CurrentUser.OpenSubKey(Approved); return k?.GetValue(Name) is byte[] { Length: > 0 } b && (b[0] & 1) == 1; } }
}

/// <summary>只记在内存中，测试和单独的数据文件夹使用。</summary>
public sealed class MemoryAutoStart : IAutoStart
{
    public string? Command { get; set; }
    public bool Blocked { get; set; }
}

/// <summary>
/// 随 Windows 登录启动：安装版默认打开；便携版和没有安装的版本默认关闭，不在电脑上留下设置。
/// </summary>
public sealed class AutoStartSetting(ISettings settings, IAutoStart store, string exe, bool installed)
{
    /// <summary>安装程序放在程序文件夹中的标记。</summary>
    public const string InstalledFlag = "installed.flag";

    private string Wanted => $"\"{exe}\" --background";
    public bool Blocked => Enabled && store.Blocked;

    public bool Enabled
    {
        get => settings.Get(AppKeys.AutoStart, installed);
        set { settings.Set(AppKeys.AutoStart, value); Sync(); }
    }

    /// <summary>启动时让登记的内容和设置一致，例如程序换了位置。只删除指向自己的登记。</summary>
    public void Sync()
    {
        try
        {
            var now = store.Command;
            if (Enabled) { if (now != Wanted) store.Command = Wanted; }
            else if (now is not null && now.Contains(exe, StringComparison.OrdinalIgnoreCase)) store.Command = null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { CoreLog.Error("不能修改开机启动", e); }
    }
}
