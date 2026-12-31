using System.Runtime.InteropServices;
using OmniPilot.Core.Store;

namespace OmniPilot.Engine.Sources;

/// <summary>一个微软商店应用包：完整名称（名称_版本_处理器__发布者）和安装文件夹。</summary>
public sealed record StorePackage(string FullName, string Folder)
{
    public Version Version => FullName.Split('_') is { Length: > 1 } parts && Version.TryParse(parts[1], out var v) ? v : new(0, 0);
}

/// <summary>
/// 用 Windows 的应用包接口取得商店应用的安装位置。普通用户不能列出 WindowsApps 文件夹，但可以用这个接口查询自己安装的应用。
/// </summary>
public static unsafe class StoreApps
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetPackagesByPackageFamily(string family, ref uint count, char** names, ref uint length, char* buffer);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetPackagePathByFullName(string fullName, ref uint length, char* path);

    private const int Ok = 0, TooSmall = 122;

    /// <summary>当前用户安装的、属于这个系列的应用包。系统报告错误时返回 null，和“没有安装”区分开。</summary>
    public static IReadOnlyList<StorePackage>? Find(string family)
    {
        uint count = 0, length = 0;
        int e = GetPackagesByPackageFamily(family, ref count, null, ref length, null);
        if (e == Ok && count == 0) return [];
        if (e != TooSmall) return Failed(e);
        var names = new List<string>();
        var starts = new nint[count];
        var buffer = new char[length];
        fixed (nint* s = starts) fixed (char* b = buffer)
        {
            e = GetPackagesByPackageFamily(family, ref count, (char**)s, ref length, b);
            if (e != Ok) return Failed(e); // 刚好在安装或更新
            for (int i = 0; i < count; i++) names.Add(new string((char*)s[i]));
        }
        var found = new List<StorePackage>();
        foreach (var name in names) if (Folder(name) is { } folder) found.Add(new(name, folder));
        return found;
    }

    private static IReadOnlyList<StorePackage>? Failed(int error)
    {
        CoreLog.Warn($"不能查询商店应用，错误 {error}");
        return null;
    }

    private static string? Folder(string fullName)
    {
        uint length = 0;
        if (GetPackagePathByFullName(fullName, ref length, null) != TooSmall) return null;
        var path = new char[length];
        fixed (char* p = path) return GetPackagePathByFullName(fullName, ref length, p) == Ok ? new string(p) : null;
    }
}
