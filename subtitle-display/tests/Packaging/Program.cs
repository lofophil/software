using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

// Read-only. Never execute a setup program, extract a zip or rely on the apphost hash alone.
const string zip = "SubtitleDisplay-Portable-1.3.0-x64.zip";
const string setup64 = "SubtitleDisplay-Setup-1.3.0.exe";
const string setup86 = "SubtitleDisplay-Setup-1.3.0-x86.exe";
const string bootstrap = "buildtools/downloads/MicrosoftEdgeWebview2Setup.exe";
const string stage = "build/setup";

static string Digest(Stream stream)
{
    using (stream) return Convert.ToHexString(SHA256.HashData(stream));
}

static string Hash(string path) => Digest(File.OpenRead(path));

static Dictionary<string, string> Inventory(string dir) =>
    Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f).Replace('\\', '/'), Hash, StringComparer.OrdinalIgnoreCase);

static void Same(string name, Dictionary<string, string> expected, Dictionary<string, string> actual)
{
    foreach (var (path, hash) in expected)
        if (!actual.TryGetValue(path, out var found) || hash != found)
            throw new InvalidDataException($"{name}: missing or different {path}");
    if (expected.Count == 0 || expected.Count != actual.Count)
        throw new InvalidDataException($"{name}: expected {expected.Count} files, got {actual.Count}");
    Console.WriteLine($"PASS {name} files={expected.Count} changed=0 missing=0 extra=0");
}

static void VerifyManifest(string arch, string dir, Dictionary<string, string> files)
{
    var manifest = Path.Combine(stage, $"manifest-{arch}.txt");
    // Inno 7 emits fully qualified extended-length source paths and a SHA-256 for each input.
    string Normalize(string path) => Path.GetFullPath(path).Replace(@"\\?\", "");
    var expected = files.ToDictionary(p => Normalize(Path.Combine(dir, p.Key)), p => p.Value,
        StringComparer.OrdinalIgnoreCase);
    expected.Add(Normalize(bootstrap), Hash(bootstrap));
    var lines = File.ReadLines(manifest);
    string[] header = lines.First().Split('\t');
    int source = Array.IndexOf(header, "SourceFilename"), digest = Array.IndexOf(header, "SHA256Sum");
    if (source < 0 || digest < 0) throw new InvalidDataException(manifest);
    var actual = lines.Skip(1).Select(line => line.Split('\t')).ToDictionary(
        row => Normalize(row[source]), row => row[digest].ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);
    Same($"ISCC {arch} including WebView2 bootstrapper", expected, actual);
}

static void VerifyCandidate(string arch, Machine machine, string dir, string rebuilt, string setup)
{
    var files = Inventory(dir);
    foreach (string file in new[] { "SubtitleDisplay.exe", "SubtitleDisplay.dll" })
    {
        string path = Path.GetFullPath(Path.Combine(dir, file));
        using var reader = new PEReader(File.OpenRead(path));
        string? version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        var cpu = reader.PEHeaders.CoffHeader.Machine;
        if (version != "1.3.0.0" || cpu != machine) throw new InvalidDataException($"{path}: {version} {cpu}");
        Console.WriteLine($"PASS {arch} {file} version={version} machine=0x{(int)cpu:X4} SHA256={files[file]}");
    }
    if (!string.IsNullOrEmpty(rebuilt)) Same($"republish {arch}", files, Inventory(rebuilt));
    VerifyManifest(arch, dir, files);
    string output = Path.GetFullPath(Path.Combine("tools", setup));
    var info = FileVersionInfo.GetVersionInfo(output);
    if (info.FileVersion?.Trim() != "1.3.0" || string.IsNullOrWhiteSpace(info.FileDescription) ||
        info.FileDescription.Contains("(32-bit)") != (arch == "x86") ||
        Hash(output) != Hash(Path.Combine(stage, setup)))
        throw new InvalidDataException($"Installer metadata or staged copy differs: {setup}");
    Console.WriteLine($"PASS staged {setup} version={info.FileVersion.Trim()} bytes={new FileInfo(output).Length}");
    if (arch != "x64") return;
    using var archive = ZipFile.OpenRead(Path.Combine("tools", zip));
    var contents = archive.Entries.Where(e => e.Name != "").ToDictionary(
        e => e.FullName.Replace('\\', '/'), e => Digest(e.Open()), StringComparer.OrdinalIgnoreCase);
    Same("portable zip vs x64", files, contents);
}

try
{
    VerifyCandidate("x64", Machine.Amd64, args[0], args[2], setup64);
    VerifyCandidate("x86", Machine.I386, args[1], args[3], setup86);
    var expected = new[] { zip, setup64, setup86 }.ToDictionary(name => name, name => Hash(Path.Combine("tools", name)));
    var listed = File.ReadLines("tools/SHA256SUMS").Select(line => line.Split("  ", StringSplitOptions.None))
        .ToDictionary(parts => parts.Length == 2 ? parts[1] : throw new InvalidDataException("SHA256SUMS format"),
            parts => parts[0].ToUpperInvariant());
    Same("SHA256SUMS", expected, listed);
    foreach (var (name, hash) in expected) Console.WriteLine($"{hash}  {name}");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
    return 1;
}
