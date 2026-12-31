namespace OmniPilot.Engine.Sources;

/// <summary>没有找到程序的原因。</summary>
public enum MissingReason
{
    /// <summary>自动查找没有找到。</summary>
    NotFound,
    /// <summary>用户选择的位置里没有。</summary>
    NotInChosenPlace,
    /// <summary>装了桌面版，但里面没有找到命令程序。</summary>
    DesktopOnly,
}

/// <summary>
/// 找到官方 codex 和 claude 程序的实际 exe，按先后列出全部，前面的不能用时换下一个。只看文件是否存在和文件头，不读取它们的设置和登录文件。
/// 桌面版带的程序最新，也最完整，所以排在最前。桌面版的界面程序和命令程序同名，要按文件头区分。
/// </summary>
public static class ProgramLocator
{
    /// <summary>
    /// Names 是命令程序的文件名，第一个是平常的名称。Roots 中每个版本一个文件夹；Folders 中直接就是程序；Trees 要连同下级一起找；Extension 是编辑器插件文件夹的名称。
    /// Scope 是 npm 包的发布者。Store 是商店应用名称的开头，StoreExe 是命令程序在它安装文件夹中的位置，没有时为空。
    /// </summary>
    private sealed record Product(IReadOnlyList<string> Names, string Scope, IReadOnlyList<string> Roots, IReadOnlyList<string> Folders, IReadOnlyList<string> Trees, string Extension, string Store, string StoreExe)
    {
        public string Name => Path.GetFileNameWithoutExtension(Names[0]);
        public string Package => Path.Combine("node_modules", Scope);
    }

    private static Product CodexIn(ProgramPlaces p)
    {
        var homes = new[] { p.CodexHome, Path.Combine(p.Profile, ".codex") }.Where(Path.IsPathFullyQualified);
        return new(["codex.exe", "codex-x86_64-pc-windows-msvc.exe", "codex-aarch64-pc-windows-msvc.exe"], "@openai",
            // 商店版写到 AppData 的文件，实际放在它自己的文件夹里
            [Path.Combine(p.Local, "OpenAI", "Codex", "bin"), .. Folders(Path.Combine(p.Local, "Packages"), "OpenAI.*").Select(d => Path.Combine(d, "LocalCache", "Local", "OpenAI", "Codex", "bin"))],
            [Path.Combine(p.Local, "Programs", "OpenAI", "Codex", "bin"), .. homes.SelectMany(h => new[] { Path.Combine(h, "packages", "standalone", "current", "bin"), Path.Combine(h, "packages", "standalone", "current") })],
            WinGet(p, "OpenAI.Codex_*"), "openai.chatgpt-*", "OpenAI.", Path.Combine("app", "resources", "codex.exe"));
    }

    private static Product ClaudeIn(ProgramPlaces p) => new(["claude.exe"], "@anthropic-ai",
        [Path.Combine(p.Roaming, "Claude", "claude-code"),
            // 另一种桌面版，在版本文件夹下面还有一层编号
            .. Folders(Path.Combine(p.Local, "Claude-Data"), "claude_*").Select(d => Path.Combine(d, "claude-code")),
            .. Folders(Path.Combine(p.Local, "Packages"), "Claude_*").Select(d => Path.Combine(d, "LocalCache", "Roaming", "Claude", "claude-code"))],
        [Path.Combine(p.Profile, ".local", "bin")],
        [.. WinGet(p, "Anthropic.ClaudeCode_*"), Path.Combine(p.Profile, ".claude", "local", "node_modules", "@anthropic-ai")],
        "anthropic.claude-code-*", "Claude", "");

    /// <summary>WinGet 的程序本身放在 Packages 中。没有打开开发者模式时，它不建立 Links 中的链接。</summary>
    private static string[] WinGet(ProgramPlaces p, string package) =>
        [.. new[] { Path.Combine(p.Local, "Microsoft", "WinGet", "Packages"), Path.Combine(p.ProgramFiles, "WinGet", "Packages") }.SelectMany(d => Folders(d, package))];

    /// <summary>其他 npm 类工具放全局包的 node_modules。</summary>
    private static IEnumerable<string> Modules(ProgramPlaces p) =>
        Folders(Path.Combine(p.Local, "pnpm", "global")).Select(d => Path.Combine(d, "node_modules"))
            .Append(Path.Combine(p.Profile, ".bun", "install", "global", "node_modules"))
            .Append(Path.Combine(p.Local, "Yarn", "Data", "global", "node_modules"))
            .Append(Path.Combine(p.Local, "Volta", "tools", "image", "packages"))
            .Concat(new[] { Path.Combine(p.Roaming, "nvm"), Path.Combine(p.Local, "nvm") }.SelectMany(d => Folders(d, "v*")).Select(d => Path.Combine(d, "node_modules")))
            .Concat(Folders(Path.Combine(p.Roaming, "fnm", "node-versions")).Select(d => Path.Combine(d, "installation", "node_modules")))
            .Append(Path.Combine(p.ProgramFiles, "nodejs", "node_modules")).Where(Path.IsPathFullyQualified);

    /// <summary>configured 是用户选择的位置，可以是命令程序、桌面版的界面程序、npm 的脚本，或者它们所在的文件夹；空白时自动查找。</summary>
    public static IReadOnlyList<string> Codex(string? configured, ProgramPlaces? places = null) => Find(configured, CodexIn(places ??= ProgramPlaces.Current), places);
    public static IReadOnlyList<string> Claude(string? configured, ProgramPlaces? places = null) => Find(configured, ClaudeIn(places ??= ProgramPlaces.Current), places);

    /// <summary>商店版安装文件夹中的 codex.exe，不能直接启动，要先复制。不能查询时返回 null。</summary>
    public static IReadOnlyList<string>? StoreCodex(ProgramPlaces? places = null) => InStore(CodexIn(places ??= ProgramPlaces.Current), places);

    /// <summary>找不到 Codex 时，说明是哪一种情况。</summary>
    public static MissingReason WhyNoCodex(string? configured, ProgramPlaces? places = null)
    {
        var p = places ?? ProgramPlaces.Current;
        if (!string.IsNullOrWhiteSpace(configured) && !IsProtected(configured + "\\")) return MissingReason.NotInChosenPlace;
        return p.Store?.Invoke("OpenAI.Codex") is { Count: > 0 } || Folders(Path.Combine(p.Local, "Packages"), "OpenAI.Codex*").Length > 0 ? MissingReason.DesktopOnly : MissingReason.NotFound;
    }

    /// <summary>显示给用户看的位置：用户文件夹换成变量名称，截图时不会露出用户名。</summary>
    public static string Short(string exe, ProgramPlaces? places = null)
    {
        var p = places ?? ProgramPlaces.Current;
        foreach (var (dir, name) in new[] { (p.Local, "%LOCALAPPDATA%"), (p.Roaming, "%APPDATA%"), (p.Profile, "%USERPROFILE%") })
            if (dir.Length > 0 && exe.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return name + exe[dir.Length..];
        return exe;
    }

    /// <summary>商店应用的安装文件夹：Windows 不允许别的软件启动里面的程序，要先复制，见 StoreCopies。</summary>
    public static bool IsProtected(string path) => path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && !path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    // ---------- 自动查找 ----------

    /// <summary>没有商店版时为空；系统不能查询时为 null。</summary>
    private static List<string>? InStore(Product what, ProgramPlaces p)
    {
        if (what.StoreExe.Length == 0 || p.Store is null) return [];
        if (p.Store(what.Store) is not { } all) return null;
        // 正式版在前，再按版本
        return [.. all.OrderByDescending(a => a.FullName.StartsWith(what.Store + what.Name + "_", StringComparison.OrdinalIgnoreCase)).ThenByDescending(a => a.Version)
            .Select(a => Path.Combine(a.Folder, what.StoreExe)).Where(f => File.Exists(f) && !IsWindowed(f))];
    }

    private static List<string> Find(string? configured, Product what, ProgramPlaces p)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Chosen(configured, what, p);
        List<string> store = InStore(what, p) ?? [], found = [.. Desktop(what), .. store], packed = [], shims = [];
        // 这里放的是商店应用的入口，不一定是命令程序，放在最后
        var aliases = Path.Combine(p.Local, "Microsoft", "WindowsApps");
        var path = p.Path.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(d => Environment.ExpandEnvironmentVariables(d.Trim('"')))
            .Where(d => !d.TrimEnd('\\').Equals(aliases, StringComparison.OrdinalIgnoreCase));
        var links = new[] { Path.Combine(p.Local, "Microsoft", "WinGet", "Links"), Path.Combine(p.ProgramFiles, "WinGet", "Links") };
        foreach (var dir in path.Concat(what.Folders).Concat(links).Append(Path.Combine(p.Roaming, "npm")).Where(Path.IsPathFullyQualified))
        {
            var exe = Path.Combine(dir, what.Names[0]);
            if (File.Exists(exe)) (IsShims(dir) ? shims : found).Add(Target(exe));
            // npm 安装的是脚本，真正的程序在包里面。不经过 cmd 启动，否则结束时会留下子进程
            else if (File.Exists(Path.Combine(dir, what.Name + ".cmd"))) packed.AddRange(Inside(Path.Combine(dir, what.Package), what.Names));
        }
        packed.AddRange(what.Trees.Concat(Modules(p).Select(d => Path.Combine(d, what.Scope))).SelectMany(d => Tree(d, what.Names)));
        // 每种编辑器在用户文件夹中有一个以点开头的文件夹，例如 .vscode、.cursor
        var editors = Newest(Folders(p.Profile).Where(IsLeftover).SelectMany(e => Folders(Path.Combine(e, "extensions"), what.Extension)).SelectMany(d => Inside(d, what.Names)));
        var installed = (p.Installed?.Invoke(what.Name) ?? []).Where(d => Path.IsPathFullyQualified(d) && !IsProtected(d + "\\")).SelectMany(d => Inside(d, what.Names));
        // 已经从系统查到商店版的位置时，不用再看正在运行的那一份和它的入口
        var running = (p.Running?.Invoke(what.Name) ?? []).Where(f => store.Count == 0 || !IsProtected(f)).OrderBy(IsProtected);
        var last = new[] { Path.Combine(aliases, what.Names[0]) }.Where(f => store.Count == 0 && File.Exists(f));
        return [.. found.Concat(packed).Concat(editors).Concat(installed).Concat(running).Concat(shims).Concat(last).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !IsWindowed(f))];
    }

    /// <summary>这些工具在 PATH 中放的是转发用的小程序，真正的程序在别处；找不到别的才用。</summary>
    private static bool IsShims(string dir) => new[] { @"\.bun\bin", @"\volta\bin", @"\scoop\shims", @"\chocolatey\bin" }.Any(s => dir.TrimEnd('\\').EndsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>链接换成真正的文件：程序要在自己旁边找组件。</summary>
    private static string Target(string exe) => LinkTarget(new FileInfo(exe)) is { } t && File.Exists(t) ? t : exe;

    private static string? LinkTarget(FileSystemInfo f)
    {
        try { return f.LinkTarget is null ? null : f.ResolveLinkTarget(true)?.FullName; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>pnpm 的包是链接，它依赖的程序包在链接目标的旁边。</summary>
    private static List<string> Tree(string dir, IReadOnlyList<string> names)
    {
        var beside = Folders(dir).Select(d => LinkTarget(new DirectoryInfo(d))).OfType<string>().Select(t => Path.GetDirectoryName(t)!);
        return Newest(beside.Prepend(dir).SelectMany(d => Inside(d, names)));
    }

    // ---------- 用户选择的位置 ----------

    /// <summary>那里没有时返回空的，不悄悄换成别处的；只有选的就是桌面版时，才用桌面版放在用户文件夹里的那一份，或商店版安装文件夹中的那一份。</summary>
    private static List<string> Chosen(string configured, Product what, ProgramPlaces p)
    {
        var path = configured.Trim().Trim('"').Trim();
        if (path.Length > 3) path = path.TrimEnd('\\', '/');
        if (IsProtected(path + "\\") || IsAlias(path, what, p)) return ChosenInStore(path, what, p);
        if (File.Exists(path))
        {
            var dir = Path.GetDirectoryName(path)!;
            if (Path.GetExtension(path).ToLowerInvariant() is ".cmd" or ".bat" or ".ps1" or "") return Inside(Path.Combine(dir, what.Package), what.Names);
            if (IsWindowed(path)) return Inside(dir, what.Names) is { Count: > 0 } beside ? beside : Desktop(what);
            // 选了和它放在一起的组件，例如 codex-command-runner.exe
            var name = Path.GetFileName(path);
            if (name.StartsWith(what.Name + "-", StringComparison.OrdinalIgnoreCase) && !IsName(name, what)) return Inside(dir, what.Names);
            return [Target(path)];
        }
        if (Directory.Exists(path)) return Inside(path, what.Names);
        // 桌面版更新后，编号文件夹会换名字：在同一个上级文件夹里找新的
        var up = Path.GetDirectoryName(path);
        for (int i = 0; i < 2 && up is not null && !Directory.Exists(up); i++) up = Path.GetDirectoryName(up);
        return up is not null && Path.GetFileName(up).ToLowerInvariant() is "bin" or "claude-code" && Directory.Exists(up) ? Inside(up!, what.Names) : [];
    }

    /// <summary>
    /// 选的是 WindowsApps 中的位置。普通用户看不了里面有什么，商店版更新后文件夹名也会变，所以不管选的是哪个文件，都从系统查询现在安装的那一份。
    /// </summary>
    private static List<string> ChosenInStore(string path, Product what, ProgramPlaces p)
    {
        var parts = path.Split('\\', '/');
        int i = Array.FindIndex(parts, s => s.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
        // 选的是别的软件
        if (IsProtected(path + "\\") && i + 1 < parts.Length && !parts[i + 1].StartsWith(what.Store, StringComparison.OrdinalIgnoreCase)) return [];
        var store = InStore(what, p) ?? [];
        // 系统没有查到时，再看选的位置
        if (store.Count == 0) store = !File.Exists(path) ? Inside(path, what.Names) : IsName(Path.GetFileName(path), what) && !IsWindowed(path) ? [path] : Inside(Path.GetDirectoryName(path)!, what.Names);
        return [.. Desktop(what).Concat(store).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static bool IsName(string file, Product what) => what.Names.Contains(file, StringComparer.OrdinalIgnoreCase);

    /// <summary>选的是 %LOCALAPPDATA%\Microsoft\WindowsApps 中商店应用的入口，它没有内容。</summary>
    private static bool IsAlias(string path, Product what, ProgramPlaces p) =>
        what.StoreExe.Length > 0 && Path.GetDirectoryName(path) is { } dir && dir.Equals(Path.Combine(p.Local, "Microsoft", "WindowsApps"), StringComparison.OrdinalIgnoreCase)
        && File.Exists(path) && new FileInfo(path).Length == 0 && InStore(what, p) is { Count: > 0 };

    // ---------- 文件夹 ----------

    internal static string[] Folders(string dir, string pattern = "*")
    {
        try { return Path.IsPathFullyQualified(dir) && Directory.Exists(dir) ? Directory.GetDirectories(dir, pattern) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } // 没有权限看的位置当作没有
    }

    /// <summary>以点开头的是更新时留下的临时文件夹，里面的文件不完整。</summary>
    private static bool IsLeftover(string dir) => Path.GetFileName(dir).StartsWith('.');

    /// <summary>
    /// 桌面版的程序：每个版本一个文件夹，程序在里面或再下一层，旧的版本直接放在最外层。几个位置的放在一起：文件夹名是版本号时按版本号，否则按程序文件的时间，新的在前。
    /// </summary>
    private static List<string> Desktop(Product what) =>
        [.. what.Roots.SelectMany(r => Folders(r)).Where(d => !IsLeftover(d))
            .SelectMany(version => Folders(version).Where(d => !IsLeftover(d)).Prepend(version).Select(d => (Version: version, Exe: Path.Combine(d, what.Names[0]))))
            .Concat(what.Roots.Select(r => (Version: r, Exe: Path.Combine(r, what.Names[0]))))
            .Where(f => File.Exists(f.Exe) && !IsWindowed(f.Exe))
            .OrderByDescending(f => Version.TryParse(Path.GetFileName(f.Version), out var v) ? v : new Version(0, 0)).ThenByDescending(f => Written(f.Exe))
            .Select(f => f.Exe)];

    private static DateTime Written(string file) { try { return File.GetLastWriteTimeUtc(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; } }

    /// <summary>新的在前；有几种处理器的版本时，64 位 Intel 的在前。</summary>
    private static List<string> Newest(IEnumerable<string> all) => [.. all.OrderBy(f => f.Contains("aarch64") || f.Contains("arm64")).ThenByDescending(Written)];

    private const int MaxDepth = 9, MaxFolders = 4000;

    /// <summary>在一个文件夹和它的下级里找。不进入以点开头的下级文件夹。选了整个磁盘时也不会一直找下去。</summary>
    private static List<string> Inside(string root, IReadOnlyList<string> names)
    {
        var found = new List<string>();
        var next = new Queue<(string Dir, int Depth)>([(root, 0)]);
        for (int seen = 0; seen < MaxFolders && next.TryDequeue(out var d); seen++)
        {
            // 平常的名称和带平台的名称都有时，用平常的
            if (names.Select(n => Path.Combine(d.Dir, n)).FirstOrDefault(f => File.Exists(f) && !IsWindowed(f)) is { } exe) found.Add(exe);
            if (d.Depth < MaxDepth) foreach (var sub in Folders(d.Dir)) if (!IsLeftover(sub)) next.Enqueue((sub, d.Depth + 1));
        }
        return Newest(found);
    }

    /// <summary>读文件头，看它是不是有窗口的程序。读不到时当作不是。</summary>
    private static bool IsWindowed(string exe)
    {
        try
        {
            using var f = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new BinaryReader(f);
            if (f.Length < 0x100 || r.ReadUInt16() != 0x5A4D) return false;
            f.Position = 0x3C;
            int head = r.ReadInt32();
            if (head <= 0 || head + 94 > f.Length) return false;
            f.Position = head;
            if (r.ReadUInt32() != 0x4550) return false;
            f.Position = head + 24 + 68;
            return r.ReadUInt16() == 2; // 2 为图形界面，3 为命令行
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
