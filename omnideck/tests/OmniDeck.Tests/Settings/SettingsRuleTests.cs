using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Settings;

/// <summary>Rules of the settings module that need no window.</summary>
[TestClass]
public sealed class SettingsRuleTests
{
    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string Source(params string[] parts)
    {
        var folder = new DirectoryInfo(Path.GetDirectoryName(SourceFile())!);
        while (!File.Exists(Path.Combine(folder.FullName, "OmniDeck.sln"))) folder = folder.Parent!;
        return Path.Combine([folder.FullName, .. parts]);
    }

    // ---- Saved settings ----

    [TestMethod]
    public void Settings_HaveTheAgreedDefaultsAndSurviveAReopen()
    {
        var file = Path.Combine(TestApp.NewFolder(), "omnideck.db");
        using (var db = Database.Open(file))
        {
            var settings = new AppSettings(db);
            Assert.AreEqual(("zh-CN", AppTheme.Light, false), (settings.Language, settings.Theme, settings.CloseToTray));
            (settings.Language, settings.Theme, settings.CloseToTray) = ("en-US", AppTheme.Dark, true);
        }
        using (var db = Database.Open(file))
        {
            var settings = new AppSettings(db);
            Assert.AreEqual(("en-US", AppTheme.Dark, true), (settings.Language, settings.Theme, settings.CloseToTray));
            (settings.Theme, settings.CloseToTray) = (AppTheme.Light, false);
            Assert.AreEqual((AppTheme.Light, false), (settings.Theme, settings.CloseToTray));
        }
    }

    [TestMethod]
    public void Settings_UnknownValuesCountAsDefaults()
    {
        using var db = Database.Open(Path.Combine(TestApp.NewFolder(), "omnideck.db"));
        foreach (var key in new[] { "language", "theme", "close_to_tray" }) db.SetSetting(key, "fr-FR");
        var settings = new AppSettings(db);
        Assert.AreEqual(("zh-CN", AppTheme.Light, false), (settings.Language, settings.Theme, settings.CloseToTray));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => settings.Language = "fr-FR");
    }

    // ---- Shortcuts ----

    [TestMethod]
    [DataRow(Key.D1, ModifierKeys.Control, ShortcutKind.Workspace, 1)]
    [DataRow(Key.D9, ModifierKeys.Control, ShortcutKind.Workspace, 9)]
    [DataRow(Key.NumPad3, ModifierKeys.Control, ShortcutKind.Workspace, 3)]
    [DataRow(Key.D, ModifierKeys.Control, ShortcutKind.SavePage, 0)]
    [DataRow(Key.M, ModifierKeys.Control | ModifierKeys.Shift, ShortcutKind.MaximizeColumn, 0)]
    public void Shortcut_IsFound(Key key, ModifierKeys modifiers, ShortcutKind kind, int number) =>
        Assert.AreEqual(new Shortcut(kind, number), Shortcuts.Find(key, modifiers));

    [TestMethod]
    [DataRow(Key.D0, ModifierKeys.Control)]
    [DataRow(Key.NumPad0, ModifierKeys.Control)]
    [DataRow(Key.D1, ModifierKeys.None)]
    [DataRow(Key.D1, ModifierKeys.Control | ModifierKeys.Alt)]
    [DataRow(Key.D, ModifierKeys.None)]
    [DataRow(Key.D, ModifierKeys.Control | ModifierKeys.Shift)]
    [DataRow(Key.M, ModifierKeys.Control)]
    [DataRow(Key.C, ModifierKeys.Control)]
    public void Shortcut_LeavesOtherKeysAlone(Key key, ModifierKeys modifiers) => Assert.IsNull(Shortcuts.Find(key, modifiers));

    // ---- Texts ----

    /// <summary>Goes through the merged files of all modules, not only the outer one.</summary>
    [TestMethod]
    public Task Texts_EveryModuleIsCompleteInBothLanguages() => Ui.Run(() =>
    {
        static Dictionary<string, string> All(ResourceDictionary part) =>
            part.MergedDictionaries.SelectMany(All).Concat(part.Keys.Cast<string>().Select(k => KeyValuePair.Create(k, (string)part[k])))
                .ToDictionary(); // a key used twice would throw here
        var (chinese, english) = (All(Texts.Load("zh-CN")), All(Texts.Load("en-US")));
        CollectionAssert.AreEquivalent(chinese.Keys, english.Keys);
        CollectionAssert.IsSubsetOf(new[] { "Settings.Title", "Tray.Exit", "Library.Title", "Workspace.New", "Add.Title" }, chinese.Keys);
        foreach (var (key, text) in english)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(chinese[key]), key);
            Assert.DoesNotMatchRegex(@"\p{IsCJKUnifiedIdeographs}", text, key);
            CollectionAssert.AreEquivalent(Regex.Matches(chinese[key], @"\{\d\}").Select(m => m.Value).ToArray(),
                Regex.Matches(text, @"\{\d\}").Select(m => m.Value).ToArray(), key);
        }
        return Task.CompletedTask;
    });

    // ---- Theme ----

    /// <summary>4.5 : 1 is the usual minimum for readable text (WCAG AA).</summary>
    [TestMethod]
    public Task Theme_TextStandsOutInLightAndDark() => Ui.Run(() =>
    {
        try
        {
            foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
            {
                ThemeSwitch.ShowWindows(mode == ThemeMode.Dark);
                var window = Brush("SolidBackgroundFillColorBaseBrush");
                Assert.AreEqual(mode == ThemeMode.Dark, Luminance(window) < 0.2, "the theme is in effect");
                var card = Over(Brush("ControlFillColorDefaultBrush"), window);
                foreach (var text in new[]
                         {
                             "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "AccentTextFillColorPrimaryBrush", "SystemFillColorCriticalBrush",
                         })
                    foreach (var background in new[] { window, card, Over(Brush("SubtleFillColorSecondaryBrush"), card) })
                        Check(mode, text, Over(Brush(text), background), background);
                var accent = Over(Brush("AccentFillColorDefaultBrush"), window);
                Check(mode, "TextOnAccent", Over(Brush("TextOnAccentFillColorPrimaryBrush"), accent), accent);
            }
        }
        finally
        {
            ThemeSwitch.ShowWindows(dark: false);
        }
        return Task.CompletedTask;

        static void Check(ThemeMode mode, string name, Color text, Color background)
        {
            var (a, b) = (Luminance(text), Luminance(background));
            var contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Assert.IsGreaterThanOrEqualTo(4.5, contrast, $"{mode} {name}: {text} on {background}");
        }

        static Color Brush(string key)
        {
            var brush = (SolidColorBrush)Application.Current.FindResource(key);
            return Color.FromArgb((byte)Math.Round(brush.Color.A * brush.Opacity), brush.Color.R, brush.Color.G, brush.Color.B);
        }

        static Color Over(Color top, Color bottom)
        {
            byte Mix(byte t, byte b) => (byte)Math.Round((t * top.A + b * (255 - top.A)) / 255.0);
            return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
        }

        static double Luminance(Color c)
        {
            static double Part(byte value)
            {
                var v = value / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
    });

    // ---- Privacy ----

    /// <summary>
    /// Looks at the compiled program. Until 1.0 it used no class that could talk to a server. Version 2.0 adds the AI services
    /// the user asked for: one class may do it, and nothing else in the program can.
    /// </summary>
    [TestMethod]
    [DataRow("OmniDeck.dll", false)]
    [DataRow("OmniDeck.Core.dll", true)]
    public void Program_TalksToServersInOnePlaceOnly(string assembly, bool hasAiClient)
    {
        using var file = new PEReader(File.OpenRead(Path.Combine(AppContext.BaseDirectory, assembly)));
        var data = file.GetMetadataReader();
        var used = data.TypeReferences.Select(data.GetTypeReference)
            .Select(t => $"{data.GetString(t.Namespace)}.{data.GetString(t.Name)}").ToList();
        Assert.IsGreaterThan(50, used.Count);
        // NetworkInformation only asks Windows whether there is a connection.
        var network = used.Where(t => t.StartsWith("System.Net.") && !t.StartsWith("System.Net.NetworkInformation.")).ToArray();
        if (!hasAiClient) CollectionAssert.AreEqual(Array.Empty<string>(), network);
        else Assert.IsTrue(network.All(t => t.StartsWith("System.Net.Http.") || t == "System.Net.HttpStatusCode"), string.Join(", ", network)); // no sockets, no mail, no listener
    }

    [TestMethod]
    public void Program_OnlyTheAiClientMayUseTheNetwork()
    {
        var files = Directory.EnumerateFiles(Source("src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")).ToList();
        Assert.IsGreaterThan(50, files.Count);
        var network = new Regex(@"\b(HttpClient|HttpRequestMessage|WebRequest|WebClient|WebSocket|TcpClient|UdpClient|Socket)\b");
        CollectionAssert.AreEqual(new[] { "AiClient.cs" }, files.Where(f => network.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToArray());
    }

    // ---- Installer ----

    private static string Script => File.ReadAllText(Source("installer", "OmniDeck.iss"));

    private static string Setting(string name) => Regex.Match(Script, $@"^{name}=(.*?)\r?$", RegexOptions.Multiline).Groups[1].Value;

    [TestMethod]
    public void Installer_FitsTheProgram()
    {
        Assert.AreEqual(InstalledCopy.MutexName, Setting("AppMutex"));
        Assert.AreEqual("lowest", Setting("PrivilegesRequired"));
        var version = typeof(Preferences).Assembly.GetName().Version!.ToString(3);
        StringAssert.Contains(Script, $"#define AppVersion \"{version}\"");
        var data = Path.GetFileName(DataPaths.Resolve(TestApp.NewFolder(), @"C:\local").Root);
        StringAssert.Contains(Script, $@"ExpandConstant('{{localappdata}}\{data}')");
        StringAssert.Contains(Script, $@"Excludes: ""\{DataPaths.PortableMarker},\Data\*,");
        Assert.DoesNotContain("[Registry]", Script);
        Assert.DoesNotContain("{autostartup}", Script);
    }

    /// <summary>With another identity, a new version would be installed beside 1.0 or 2.0 instead of replacing it.</summary>
    [TestMethod]
    public void Installer_ReplacesEarlierVersions()
    {
        Assert.AreEqual("{{053F1488-A7AD-478C-A449-8A30217D85FC}", Setting("AppId"));
        Assert.AreEqual(@"{autopf}\OmniDeck", Setting("DefaultDirName"));
        // An update must not touch the data; only the uninstaller does, after asking.
        Assert.DoesNotContain("[InstallDelete]", Script);
    }

    /// <summary>Without the mark at the start, older versions of the compiler read the Chinese texts in the wrong encoding.</summary>
    [TestMethod]
    [DataRow("OmniDeck.iss")]
    [DataRow("Chinese.isl")]
    public void Installer_ChineseFilesAreMarkedAsUtf8(string name) =>
        CollectionAssert.AreEqual(Encoding.UTF8.GetPreamble(), File.ReadAllBytes(Source("installer", name))[..3]);

    [TestMethod]
    public void Installer_AsksForTheInstalledProgramOnly()
    {
        var folder = TestApp.NewFolder();
        Assert.IsNull(InstalledCopy.MarkRunning(new DataPaths(folder, isPortable: true)));
        using (InstalledCopy.MarkRunning(new DataPaths(folder)))
        {
            Assert.IsTrue(Mutex.TryOpenExisting(InstalledCopy.MutexName, out var seen));
            seen.Dispose();
        }
    }

    [TestMethod]
    public void Licenses_ComeWithTheProgramAndNameTheUsedVersions()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, SettingsWindow.LicensesFile));
        var projects = File.ReadAllText(Source("src", "OmniDeck.App", "OmniDeck.App.csproj")) + File.ReadAllText(Source("src", "OmniDeck.Core", "OmniDeck.Core.csproj"));
        var packages = Regex.Matches(projects, @"<PackageReference Include=""(.+?)"" Version=""(.+?)""");
        Assert.HasCount(2, packages);
        var table = File.ReadAllText(Source("THIRD_PARTY_NOTICES.md"));
        foreach (Match package in packages)
        {
            StringAssert.Contains(text, $"{package.Groups[1].Value} {package.Groups[2].Value}");
            StringAssert.Matches(table, new Regex($@"(?m)^\| {Regex.Escape(package.Groups[1].Value)}\b.* \| {Regex.Escape(package.Groups[2].Value)} \|"));
        }
        foreach (var part in new[] { "SQLitePCLRaw", "END OF TERMS AND CONDITIONS", "The MIT License (MIT)", "Redistributions in binary form" })
            StringAssert.Contains(text, part);
    }
}
