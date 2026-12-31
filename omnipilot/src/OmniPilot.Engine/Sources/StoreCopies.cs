using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OmniPilot.Core.Store;

namespace OmniPilot.Engine.Sources;

public enum CopyProblem
{
    /// <summary>不能读取商店版的文件，或不能写入自己的数据文件夹。</summary>
    Files,
    DiskFull,
    /// <summary>没有有效的 OpenAI 数字签名。</summary>
    Signature,
    /// <summary>复制前后的内容不同。</summary>
    Different,
}

public sealed class CopyException(CopyProblem problem, string detail, Exception? inner = null) : Exception(detail, inner)
{
    public CopyProblem Problem { get; } = problem;
}

/// <summary>
/// 微软商店版 Codex 的命令程序在 WindowsApps 中，Windows 不允许其他软件直接启动它，复制出来可以运行。
/// 这里把它和同目录的 Codex 组件复制到本软件的数据文件夹。只读取商店版的文件，不修改它们。
/// </summary>
public sealed class StoreCopies(string root, Func<string, string?>? publisher = null)
{
    private const string Main = "codex.exe", List = "files.json";
    /// <summary>不能列出文件夹时，按这些名称逐个查找。</summary>
    private static readonly string[] Known = [Main, "codex-code-mode-host.exe", "codex-command-runner.exe", "codex-windows-sandbox-setup.exe"];
    private sealed record Item(string Name, string Sha256);

    private readonly Func<string, string?> _publisher = publisher ?? Signature.Publisher;
    private readonly object _lock = new();
    /// <summary>这次运行中已经核对过的副本，和核对时各文件的大小、时间。</summary>
    private readonly Dictionary<string, string> _checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>返回可以启动的副本，没有或不完整时重新复制。source 是商店版安装文件夹中的 codex.exe。</summary>
    public string Get(string source)
    {
        lock (_lock)
            try
            {
                var parts = Parts(source);
                var dir = Path.Combine(root, FolderFor(source, parts));
                var exe = Path.Combine(dir, Main);
                if (IsGood(dir)) return exe;
                if (Directory.Exists(dir)) Directory.Delete(dir, true); // 不完整，或内容被改过
                Copy(parts, dir);
                return exe;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new CopyException((e.HResult & 0xFFFF) is 112 or 39 ? CopyProblem.DiskFull : CopyProblem.Files, "不能准备商店版 Codex 的副本：" + e.Message, e);
            }
    }

    /// <summary>删除旧版本的副本和没有复制完的文件夹。sources 是现在安装的商店版；正在运行的副本保留，下次再删。</summary>
    /// <returns>没有需要再删的时为 true。</returns>
    public bool Tidy(IReadOnlyList<string> sources)
    {
        lock (_lock)
        {
            if (!Directory.Exists(root)) return true;
            bool all = true;
            try
            {
                var keep = sources.Select(s => FolderFor(s, Parts(s))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var dir in Directory.GetDirectories(root).Where(d => !keep.Contains(Path.GetFileName(d))))
                    try
                    {
                        // 先删主程序：它正在运行时会失败，其他组件就不会被删掉
                        File.Delete(Path.Combine(dir, Main));
                        Directory.Delete(dir, true);
                        CoreLog.Info("已删除旧的 Codex 副本 " + Path.GetFileName(dir));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = false; }
                if (!all) CoreLog.Info("旧的 Codex 副本正在使用，以后再删除");
                return all;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CoreLog.Warn("不能清理 Codex 副本：" + e.GetType().Name); return false; }
        }
    }

    // ---------- 复制和核对 ----------

    /// <summary>codex.exe 和同一文件夹中名称以 codex 开头的程序。其他文件是界面用的，不需要。</summary>
    private static List<FileInfo> Parts(string source)
    {
        var dir = Path.GetDirectoryName(source)!;
        IEnumerable<string> files;
        try { files = Directory.GetFiles(dir, "codex*").Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll"); }
        catch (UnauthorizedAccessException) { files = Known.Select(n => Path.Combine(dir, n)).Where(File.Exists); }
        var all = files.Select(f => new FileInfo(f)).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return all.Any(f => IsMain(f.Name)) ? all : throw new FileNotFoundException("商店版中没有 codex.exe");
    }

    private static bool IsMain(string name) => name.Equals(Main, StringComparison.OrdinalIgnoreCase);

    /// <summary>版本号加上来源位置、大小和时间算出的编号：来源有任何变化都会得到新的文件夹。</summary>
    private static string FolderFor(string source, List<FileInfo> parts)
    {
        var text = new StringBuilder(source.ToLowerInvariant());
        foreach (var f in parts) text.Append('\n').Append(f.Name.ToLowerInvariant()).Append('|').Append(f.Length).Append('|').Append(f.LastWriteTimeUtc.Ticks);
        var version = source.Split('\\').Select(s => s.Split('_')).FirstOrDefault(s => s.Length > 2 && Version.TryParse(s[1], out _))?[1] ?? "0";
        return version + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..12].ToLowerInvariant();
    }

    private static string Hash(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    private void Copy(List<FileInfo> parts, string dir)
    {
        var temp = Path.Combine(root, ".new-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            var items = new List<Item>();
            foreach (var f in parts)
            {
                // 核对和复制期间一直打开着，别的程序不能改它
                using var from = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
                if (!Signature.IsOpenAi(_publisher(f.FullName)))
                {
                    if (IsMain(f.Name)) throw new CopyException(CopyProblem.Signature, "商店版的 codex.exe 没有有效的 OpenAI 签名");
                    CoreLog.Warn($"商店版中的 {f.Name} 没有有效的 OpenAI 签名，没有复制");
                    continue;
                }
                var before = Convert.ToHexString(SHA256.HashData(from));
                from.Position = 0;
                var to = Path.Combine(temp, f.Name);
                // 只复制内容，不带 WindowsApps 的权限和加密属性
                using (var w = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20)) { from.CopyTo(w, 1 << 20); w.Flush(true); }
                if (Hash(to) != before) throw new CopyException(CopyProblem.Different, f.Name + " 复制后和原来的不同");
                if (!Signature.IsOpenAi(_publisher(to))) throw new CopyException(CopyProblem.Signature, f.Name + " 的副本没有有效的 OpenAI 签名");
                items.Add(new(f.Name, before));
            }
            File.WriteAllText(Path.Combine(temp, List), JsonSerializer.Serialize(items));
            for (int i = 0; ; i++)
                try { Directory.Move(temp, dir); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(100); } // 杀毒软件可能正在检查新文件
            _checked[dir] = Stamp(dir, items);
            CoreLog.Info($"已复制商店版 Codex，{items.Count} 个文件，{Path.GetFileName(dir)}");
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CoreLog.Warn("没有复制完的文件以后再删除：" + e.GetType().Name); }
        }
    }

    private static string Stamp(string dir, List<Item> items) => string.Join('\n', items.Select(i => new FileInfo(Path.Combine(dir, i.Name))).Select(f => $"{f.Name}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));

    /// <summary>每次运行第一次使用时重新核对内容和签名，之后只看大小和时间。</summary>
    private bool IsGood(string dir)
    {
        try
        {
            var list = Path.Combine(dir, List);
            if (!File.Exists(list)) return false;
            var items = JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(list)) ?? [];
            // 多出来的文件也不行：放在程序旁边的 dll 可能被它载入
            var there = Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase);
            if (!items.Any(i => IsMain(i.Name)) || !there.SequenceEqual(items.Select(i => i.Name).Append(List).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)) return false;
            var stamp = Stamp(dir, items);
            if (_checked.TryGetValue(dir, out var known) && known == stamp) return true;
            if (items.Any(i => Path.Combine(dir, i.Name) is var f && (Hash(f) != i.Sha256 || !Signature.IsOpenAi(_publisher(f)))))
            {
                CoreLog.Warn("Codex 副本的内容或签名不对，重新复制");
                return false;
            }
            _checked[dir] = stamp;
            return true;
        }
        catch (JsonException) { return false; }
    }
}
