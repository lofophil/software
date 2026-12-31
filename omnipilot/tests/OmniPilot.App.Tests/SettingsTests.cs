using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OmniPilot.App.Pages;
using OmniPilot.Assist;
using OmniPilot.Assist.Voice;
using OmniPilot.Core.Contracts;
using OmniPilot.Engine;
using OmniPilot.Engine.Sources;
using OmniPilot.Mocks;
using OmniPilot.Plugins;
using OmniPilot.UI;

namespace OmniPilot.App.Tests;

/// <summary>设置窗口。窗口只排版，不显示。</summary>
[Trait("Kind", "Ui")]
public class SettingsTests
{
    private static readonly string[] Pages = ["general", "quota", "model", "voice", "permission", "game", "privacy", "about"];

    private static async Task<SettingsWindow> Open(Rig r, string page, double height = 800)
    {
        var w = new SettingsWindow(r.Host);
        w.Go(page);
        await UiHost.Layout(w, 1200, height);
        return w;
    }

    private static bool Chinese(string s) => s.Any(c => c is >= '一' and <= '鿿');
    private static MockScript Limits => new() { FiveUsed = 38, WeekUsed = 19, FiveResets = DateTimeOffset.Now.AddHours(3).ToUnixTimeSeconds(), WeekResets = DateTimeOffset.Now.AddDays(3).ToUnixTimeSeconds() };

    /// <summary>每页都能显示，没有漏掉的文字；英文界面中没有中文。</summary>
    [Theory]
    [InlineData("zh", "light")]
    [InlineData("en", "dark")]
    public Task EveryPageRenders(string language, string theme) => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(AppKeys.Games, new[] { "SampleRacer" });
        await Task.WhenAll(r.Host.Engine.Router.CheckAsync(SourceIds.Codex, default), r.Host.Engine.Router.CheckAsync(SourceIds.ClaudeCode, default));
        foreach (var page in Pages)
        {
            var w = await Open(r, page, 1500);
            var words = UiHost.Words(w);
            Assert.DoesNotContain(words, s => s.StartsWith("app.", StringComparison.Ordinal) || s.StartsWith("ui.", StringComparison.Ordinal) || s.Contains("{0}"));
            if (language == "en") Assert.DoesNotContain(words, s => Chinese(s) && s != "中文");
            Assert.True(UiHost.Shot(w, $"settings-{page}-{language}-{theme}") > 20);
            UiHost.CheckReadable(w);
            w.Close();
        }
    }, theme, language, Limits, ["openai"]);

    [Theory]
    [InlineData("zh", "light")]
    [InlineData("en", "dark")]
    public Task DialogsRender(string language, string theme) => UiHost.Run(async r =>
    {
        var s = r.Core.Settings;
        var rules = r.Core.AppRules;
        foreach (var (name, w) in new (string, Window)[]
        {
            ("key", new KeyWindow(r.Vault, "openai")), ("prices", new PriceWindow(s)), ("rule", new RuleWindow(rules, rules.All.First(x => x.Allow))), ("group", new RuleGroupWindow(rules, "bank")), ("tray", new TrayMenu(r.Host)),
        })
        {
            await UiHost.Layout(w, w.Width > 0 ? w.Width : 260);
            var words = UiHost.Words(w);
            Assert.DoesNotContain(words, x => x.StartsWith("app.", StringComparison.Ordinal) || x.Contains("{0}"));
            if (language == "en") Assert.DoesNotContain(words.Where(x => rules.All.All(q => q.Pattern != x)), Chinese);
            Assert.True(UiHost.Shot(w, $"dialog-{name}-{language}-{theme}") > 10);
            w.Close();
        }
    }, theme, language);

    /// <summary>插件窗口：空白时显示填写页，读取后显示来源、版本、许可和功能。</summary>
    [Theory]
    [InlineData("zh", "light")]
    [InlineData("en", "dark")]
    public Task PluginWindowRenders(string language, string theme) => UiHost.Run(async r =>
    {
        var w = new PluginWindow(r.Host.Plugins, r.Core);
        await UiHost.Layout(w, 1200, 800);
        Assert.True(UiHost.Shot(w, $"plugin-form-{language}-{theme}") > 20);
        var schema = System.Text.Json.JsonDocument.Parse("""{"type":"object"}""").RootElement;
        var source = new PluginSource("Sample notes", PluginTransport.Stdio, "npx -y example-notes-mcp@2.1.0");
        r.Host.Plugins.Install(new PluginPreview(source, "npm: example-notes-mcp", "2.1.0", "MIT", [new("search_notes", "Find notes that contain some words", schema, true), new("delete_note", "Delete one note", schema, false)]));
        w.Refresh();
        w.Reveal(r.Host.Plugins.All[0].Record.Id);
        await UiHost.Layout(w, 1200, 800);
        var words = UiHost.Words(w);
        Assert.Contains("delete_note", words);
        Assert.DoesNotContain(words, x => x.StartsWith("plug.", StringComparison.Ordinal) || x.Contains("{0}"));
        if (language == "en") Assert.DoesNotContain(words, Chinese);
        Assert.True(UiHost.Shot(w, $"plugin-info-{language}-{theme}") > 20);
        UiHost.CheckReadable(w);
        w.Close();
    }, theme, language);

    /// <summary>AT10-02：插件窗口和每一页设置已经打开时切换深浅色，全部换成新颜色。</summary>
    [Theory]
    [InlineData("light", "dark")]
    [InlineData("dark", "light")]
    public Task OpenWindowsFollowTheTheme(string from, string to) => UiHost.Run(async r =>
    {
        var schema = System.Text.Json.JsonDocument.Parse("""{"type":"object"}""").RootElement;
        r.Host.Plugins.Install(new PluginPreview(new PluginSource("示例笔记", PluginTransport.Stdio, "npx -y example-notes-mcp@2.1.0"), "npm: example-notes-mcp", "2.1.0", "MIT", [new("search_notes", "查找笔记", schema, true), new("delete_note", "删除一条笔记", schema, false)]));
        var plugin = new PluginWindow(r.Host.Plugins, r.Core);
        plugin.Reveal(r.Host.Plugins.All[0].Record.Id);
        await UiHost.Layout(plugin, 1200, 800);
        var open = new List<Window> { plugin };
        foreach (var page in Pages) open.Add(await Open(r, page, 1500));
        foreach (var theme in new[] { from, to, from })
        {
            r.Core.Settings.Set(SettingKeys.Theme, theme);
            foreach (var w in open)
            {
                await UiHost.Layout(w, 1200, 1500);
                Assert.Empty(ThemeCheck.Stale(w, theme == "dark" ? ThemeName.Dark : ThemeName.Light, out var n));
                Assert.True(n > 20, $"{w.Title} 只检查了 {n} 处");
            }
        }
        foreach (var w in open) w.Close();
    }, from);

    private static void ToggleByTool(CheckBox c) => ((System.Windows.Automation.Provider.IToggleProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
    /// <summary>和鼠标点击、按空格键走同一条路。</summary>
    private static void ToggleByClick(CheckBox c) => typeof(System.Windows.Controls.Primitives.ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(c, null);

    /// <summary>用辅助功能切换插件开关，和用鼠标点结果一样。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PluginSwitchWorksForAssistiveTools(bool tool) => UiHost.Run(async r =>
    {
        var schema = System.Text.Json.JsonDocument.Parse("{\"type\":\"object\"}").RootElement;
        var plugins = r.Host.Plugins;
        // 程序不存在，打开后显示“不能连接”，但不会真的启动别的程序
        plugins.Install(new PluginPreview(new("示例笔记", PluginTransport.Stdio, @"C:\sample\missing.exe"), @"C:\sample\missing.exe", "1.0.0", "MIT", [new("read_note", "读取笔记", schema, true)]));
        var w = new PluginWindow(plugins, r.Core);
        async Task Toggle(bool on)
        {
            await UiHost.Layout(w, 1200, 800);
            var c = UiHost.All<CheckBox>(w.List).Single();
            Assert.Equal(!on, c.IsChecked);
            if (tool) ToggleByTool(c); else ToggleByClick(c);
            await Until.True(() => plugins.All[0].Record.Enabled == on && plugins.All[0].State == (on ? PluginState.Failed : PluginState.Off), on ? "打开" : "关闭");
            await UiHost.Layout(w, 1200, 800);
            Assert.Equal(on, UiHost.All<CheckBox>(w.List).Single().IsChecked);
        }
        await Toggle(true);
        await Toggle(false);
        await Toggle(true);
        UiHost.CheckReadable(w);
        var names = UiHost.ItemNames(w);
        Assert.Contains(names, n => n.StartsWith("示例笔记，1.0.0"));
        Assert.Contains(names, n => n.StartsWith("read_note，"));
        w.Close();
    });

    /// <summary>AT12-01：能看到正在使用哪一份 Codex；它不能让模型使用工具时，不能写“检查通过”。</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("indirect", true)]
    [InlineData("missing", false)]
    public Task TheProgramInUseIsShown(string problem, bool usable) => UiHost.Run(async r =>
    {
        async Task<List<string>> Read(string page) { var w = await Open(r, page, 1500); var all = UiHost.Words(w); w.Close(); return [.. all]; }
        // 打开这一页就会检查，不用先去“额度和费用”
        Assert.DoesNotContain(await Read("model"), x => x.StartsWith("还没有检查"));
        await Checked(r);
        await r.Host.CheckSourcesAsync(SourceIds.Codex, true);
        var words = await Read("quota");
        Assert.Equal(problem.Length == 0 ? 2 : 1, words.Count(x => x.Contains("检查通过"))); // Claude Code 也检查过，一直通过
        Assert.Equal(problem == "indirect", words.Any(x => x.Contains("没有把工具直接提供给模型")));
        Assert.Equal(problem == "missing", words.Any(x => x.Contains("模型不能使用 OmniPilot 的工具")));
        var program = OmniPilot.Engine.Sources.ProgramLocator.Short(MockProgram.Exe);
        Assert.Contains((usable ? "正在使用：" : "找到了但不能使用：") + program + (usable ? "" : "。原因见“额度和费用”。"), await Read("model"));
    }, codex: problem switch
    {
        "indirect" => new() { Isolated = "old" },
        "missing" => new() { NoTools = [Path.GetFileName(Path.GetDirectoryName(MockProgram.Exe))!] },
        _ => null,
    });

    private static Task Checked(Rig r) => Until.True(() => SourceIds.Subscriptions.All(s => r.Host.Engine.Router.Health(s) is not null && !r.Host.IsChecking(s)), "打开页面时的检查");

    /// <summary>自动找到 Claude Code 桌面版，并在“程序位置”中显示实际使用的那一份，不露出用户名。</summary>
    [Fact]
    public Task TheClaudeDesktopProgramIsShown() => UiHost.Run(async r =>
    {
        var w = await Open(r, "model", 1500);
        await Checked(r);
        w.Go("model"); // 真实使用时由主程序刷新
        await UiHost.Layout(w, 1200, 1500);
        var words = UiHost.Words(w);
        var desktop = Path.Combine(r.Dir, "L", "Claude-Data", "claude_sample", "claude-code", "2.1.10", "a1b2", "claude.exe");
        Assert.True(words.Contains("正在使用：" + OmniPilot.Engine.Sources.ProgramLocator.Short(desktop)), string.Join(" | ", words.SkipWhile(x => x != "程序位置")) + " / " + r.Host.Engine.Router.Health(SourceIds.ClaudeCode));
        Assert.Contains(words, x => x.StartsWith("没有找到 Codex。请安装官方 Codex")); // 这里没有放 Codex，写明怎么办
        Assert.Equal(0, r.Claude.Turns);
        w.Close();
    }, places: dir =>
    {
        var local = Path.Combine(dir, "L");
        MockProgram.Install(Path.Combine(local, "Claude-Data", "claude_sample", "claude-code", "2.1.10", "a1b2"), "claude.exe");
        MockProgram.Install(Path.Combine(dir, "P", ".local", "bin"), "claude.exe"); // 命令行版排在后面
        return new(local, Path.Combine(dir, "R"), Path.Combine(dir, "P"), "");
    });

    // ---------- 另一台电脑 ----------

    /// <summary>1.1.0 第 2 条：填写文件夹（包括带引号的、用变量写的）后马上找到里面的程序，可以使用，并写出是哪一份。</summary>
    [Theory]
    [InlineData("codex", "{0}")]
    [InlineData("codex", "\"{0}\\\"")]
    [InlineData("codex", "%OMNIPILOT_TEST_PLACE%")]
    [InlineData("claude", "{0}")]
    public Task AFolderCanBeEntered(string which, string typed) => UiHost.Run(async r =>
    {
        var (id, key) = which == "codex" ? (SourceIds.Codex, EngineKeys.CodexPath) : (SourceIds.ClaudeCode, EngineKeys.ClaudePath);
        var folder = Path.Combine(r.Dir, "另选 的位置");
        var exe = MockProgram.Install(Path.Combine(folder, "bin", "0abc"), which + ".exe");
        Environment.SetEnvironmentVariable("OMNIPILOT_TEST_PLACE", folder);
        var w = await Open(r, "model", 1500);
        await Checked(r);
        Assert.Equal(FailKind.NotFound, r.Host.Engine.Router.Health(id)!.Problem);
        UiHost.Type(UiHost.Field(w, r.Core.Text["ui.source." + which]), string.Format(typed, folder));
        await Until.True(() => r.Host.Engine.Router.Health(id) is { Ready: true }, "找到并检查");
        Assert.Equal(folder, r.Core.Settings.Get(key, "").TrimEnd('\\'));
        w.Refresh();
        await UiHost.Layout(w, 1200, 1500);
        Assert.Contains("正在使用：" + ProgramLocator.Short(exe), UiHost.Words(w));
        w.Close();
    }, places: UiHost.Nothing);

    /// <summary>选的位置里没有：说明原因，不保存，原来能用的不受影响；清空后恢复自动查找。</summary>
    [Fact]
    public Task AWrongPlaceIsExplainedAndNotSaved() => UiHost.Run(async r =>
    {
        var good = Path.Combine(r.Dir, "good");
        MockProgram.Install(good, "codex.exe");
        r.Core.Settings.Set(EngineKeys.CodexPath, good);
        var w = await Open(r, "model", 1500);
        await Checked(r);
        var box = UiHost.Field(w, r.Core.Text["ui.source.codex"]);
        var empty = Directory.CreateDirectory(Path.Combine(r.Dir, "empty")).FullName;
        foreach (var bad in new[] { empty, Path.Combine(r.Dir, "没有这个文件夹"), "codex", "a<b|c" })
        {
            UiHost.Type(box, bad);
            await Until.True(() => { w.Refresh(); return UiHost.Words(w).Any(x => x.StartsWith("没有保存") && x.Contains(ProgramLocator.Short(bad))); }, "说明原因：" + bad);
            Assert.Equal(good, r.Core.Settings.Get(EngineKeys.CodexPath, ""));
            Assert.Equal(good, box.Text);
        }
        r.Core.Settings.Set(SettingKeys.Language, "en"); // 已经显示的说明跟着换语言
        await UiHost.Layout(w, 1200, 1500);
        Assert.Contains(UiHost.Words(w), x => x.StartsWith("Not saved"));
        Assert.True(r.Host.Engine.Router.Health(SourceIds.Codex)!.Ready);
        UiHost.Type(box, "");
        await Until.True(() => r.Core.Settings.Get(EngineKeys.CodexPath, "") == "", "恢复自动查找");
        await UiHost.Layout(w, 1200, 1500);
        Assert.DoesNotContain(UiHost.Words(w), x => x.StartsWith("Not saved"));
        w.Close();
    }, places: UiHost.Nothing);

    /// <summary>1.1.0 第 3 条：只装了一种时可以单独使用，另一种没有安装不算问题；看得到登录的是哪个账号。</summary>
    [Theory]
    [InlineData("codex", "claude")]
    [InlineData("claude", "codex")]
    public Task OneSubscriptionIsEnough(string has, string other) => UiHost.Run(async r =>
    {
        MockProgram.Install(Path.Combine(r.Dir, "mine"), has + ".exe");
        r.Core.Settings.Set(has == "codex" ? EngineKeys.CodexPath : EngineKeys.ClaudePath, Path.Combine(r.Dir, "mine"));
        var w = await Open(r, "quota", 1800);
        UiHost.All<RadioButton>(w).First(b => b.Content as string == r.Core.Text["ui.source." + has]).IsChecked = true;
        await Checked(r);
        await Until.True(() => r.Host.Engine.Router.Usable, "可以使用");
        w.Refresh();
        await UiHost.Layout(w, 1200, 1800);
        var words = UiHost.Words(w);
        Assert.Contains(words, x => x.Contains("只需要其中一种"));
        Assert.Single(words, x => x.Contains("检查通过") && x.Contains("账号：ex***@example.com"));
        // 没有安装的那一种写明原因，但不用表示出错的红色
        var name = other == "codex" ? "Codex" : "Claude Code";
        var missing = UiHost.All<TextBlock>(w).Single(t => t.Text.StartsWith($"没有找到 {name}。"));
        Assert.NotEqual(((System.Windows.Media.SolidColorBrush)w.FindResource(ThemeKeys.Danger)).Color, ((System.Windows.Media.SolidColorBrush)missing.Foreground).Color);

        w.Go("model");
        await UiHost.Layout(w, 1200, 1500);
        words = UiHost.Words(w);
        Assert.DoesNotContain(words, x => x.StartsWith("还没有读到全部模型"));
        Assert.Contains(words, x => x == $"没有找到 {name}。只使用其他来源时不需要它。");
        UiHost.Shot(w, "settings-only-" + has);
        w.Close();
    }, places: UiHost.Nothing);

    /// <summary>所选的来源不能用时，额度页不能写“现在使用”。</summary>
    [Fact]
    public Task AnUnusableSourceIsNotCalledInUse() => UiHost.Run(async r =>
    {
        var w = await Open(r, "quota", 1500);
        await Checked(r);
        w.Refresh();
        await UiHost.Layout(w, 1200, 1500);
        Assert.DoesNotContain(UiHost.Words(w), x => x.StartsWith("现在使用"));
        Assert.Contains(UiHost.Words(w), x => x.StartsWith("Codex 现在不能用"));
        w.Close();
    }, places: UiHost.Nothing);

    /// <summary>1.1.0 第 4 条：语音页写明现在由这台电脑识别、原因和能做什么，可以再试一次。</summary>
    [Theory]
    [InlineData("zh", "light")]
    [InlineData("en", "dark")]
    public Task TheVoicePageExplainsLocalRecognition(string language, string theme) => UiHost.Run(async r =>
    {
        r.Host.Start();
        await Until.True(() => r.Host.Assist.Voice is { Basic: true, State: VoiceState.Standby }, "由这台电脑听");
        var w = await Open(r, "voice", 1500);
        var words = UiHost.Words(w);
        Assert.Contains(words, x => x.StartsWith(language == "zh" ? "正在监听，由这台电脑识别" : "Listening on this PC"));
        Assert.Contains(words, x => x.Contains(language == "zh" ? "没有找到 Codex" : "Codex was not found"));
        Assert.Contains(UiHost.All<Button>(w), b => b.Content as string == (language == "zh" ? "再试一次" : "Try again"));
        var ready = language == "zh" ? "基本操作可用（本机识别）" : "Basic actions available (recognized on this PC)";
        Assert.Contains(ready, words);
        if (language == "en") Assert.DoesNotContain(words, Chinese);
        UiHost.Shot(w, $"settings-voice-local-{language}-{theme}");
        // 关闭监听后仍然写明可以用什么和原因，不能只写“麦克风关闭”
        r.Core.Settings.Set(AssistKeys.Listen, false);
        await Until.True(() => r.Host.Assist.Voice.State == VoiceState.Off, "关闭监听");
        w.Refresh();
        await UiHost.Layout(w, 1200, 1500);
        words = UiHost.Words(w);
        Assert.Contains(ready, words);
        Assert.Contains(words, x => x.Contains(language == "zh" ? "没有找到 Codex" : "Codex was not found"));
        w.Close();
    }, theme, language, places: UiHost.Nothing, recognizer: new FakeRecognizer());

    private static T Named<T>(SettingsWindow w, string name) where T : FrameworkElement => UiHost.All<T>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);

    private static void Type(SettingsWindow w, TextBox b, string text)
    {
        b.Text = text;
        b.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, b, w) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
    }

    /// <summary>名称唤醒：默认两个名字，可以修改和删除；开关默认关闭，打开后写明正在等名字。</summary>
    [Fact]
    public Task NamesCanBeChangedAndTheSwitchWorks() => UiHost.Run(async r =>
    {
        var s = r.Core.Settings;
        r.Host.Start();
        await Until.True(() => r.Host.Assist.Voice.State == VoiceState.Standby, "监听");
        var w = await Open(r, "voice", 1800);
        var names = Named<TextBox>(w, "可以叫它的名字");
        var only = Named<CheckBox>(w, "只有叫名字才响应");
        Assert.Equal(("小言、Kevin", false), (names.Text, only.IsChecked));
        Type(w, names, "阿福, Mary Ann，小言");
        Assert.Equal(["阿福", "Mary Ann", "小言"], AssistServices.Names(s));
        Assert.Equal("阿福、Mary Ann、小言", names.Text);
        Type(w, names, "言"); // 太短：不接受，保留原来的
        Assert.Equal("阿福、Mary Ann、小言", names.Text);
        if (!WindowsRecognizer.Hears(true)) Assert.Contains(UiHost.Words(w), x => x.Contains("听不出来：Mary Ann"));
        only.IsChecked = true;
        Assert.True(s.Get(AssistKeys.NameOnly, false));
        await Until.True(() => r.Host.Assist.Voice.Waiting, "等名字");
        w.Refresh();
        await UiHost.Layout(w, 1200, 1800);
        Assert.Contains(UiHost.Words(w), x => x.StartsWith("等你叫名字"));
        UiHost.Shot(w, "settings-voice-names");
        Type(w, names, ""); // 全部删除：开关不起作用，照常响应
        Assert.Empty(AssistServices.Names(s));
        await Until.True(() => !r.Host.Assist.Voice.Waiting, "没有名字");
        w.Close();
    }, recognizer: new FakeRecognizer());

    /// <summary>没有本机识别时打开“只有叫名字才响应”：不监听，写明原因和怎样办。</summary>
    [Fact]
    public Task TheVoicePageSaysWhyNamesCannotBeHeard() => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(AssistKeys.NameOnly, true);
        r.Host.Start();
        await Until.True(() => r.Host.Assist.Voice.NameBlocked, "不能听名字");
        var w = await Open(r, "voice", 1800);
        Assert.Contains(UiHost.Words(w), x => x.Contains("听不到名字，所以没有监听，也没有上传声音"));
        w.Close();
    }, recognizer: new FakeRecognizer { Available = false });

    /// <summary>屏幕权限的开关：关闭后马上不能看屏幕；打开后普通操作不再逐步确认，写明仍要确认什么。</summary>
    [Fact]
    public Task ScreenAccessHasASwitch() => UiHost.Run(async r =>
    {
        r.Core.Settings.Set(SettingKeys.Screen, "");
        r.Core.Permission = PermissionMode.AskEach;
        var w = await Open(r, "permission", 1500);
        var c = Named<CheckBox>(w, "允许使用屏幕");
        Assert.False(c.IsChecked);
        Assert.Contains(UiHost.Words(w), x => x.Contains("第一次用到屏幕时会问你一次"));
        ToggleByClick(c);
        Assert.Equal((ScreenAccess.Allowed, PermissionMode.Auto), (r.Core.ScreenAccess, r.Core.Permission));
        Assert.Contains(UiHost.Words(w), x => x.Contains("删除、发送、关机等仍要确认，付款和密码仍由你自己做"));
        UiHost.Shot(w, "settings-permission-screen");
        ToggleByTool(c);
        Assert.Equal((ScreenAccess.Off, PermissionMode.AskEach), (r.Core.ScreenAccess, r.Core.Permission));
        Assert.Contains(UiHost.Words(w), x => x.StartsWith("现在：已关闭"));
        w.Close();
    });

    /// <summary>额度页的“重新检查”：读到还有额度后，新任务马上可以用 Codex。</summary>
    [Fact]
    public Task RecheckButtonUsesTheLatestLimits() => UiHost.Run(async r =>
    {
        var router = r.Host.Engine.Router;
        router.Exhausted(SourceIds.Codex, DateTimeOffset.Now.AddHours(3));
        var w = await Open(r, "quota");
        await Until.True(() => SourceIds.Subscriptions.All(s => router.Health(s) is not null && !r.Host.IsChecking(s)), "打开页面时的检查");
        await UiHost.Layout(w, 1200, 1500);
        Assert.NotEqual(SourceIds.Codex, router.State.Active);
        UiHost.Click(UiHost.All<Button>(w).First(b => b.Content is "重新检查"));
        await Until.True(() => router.State.Active == SourceIds.Codex, "重新检查");
        w.Close();
    });

    /// <summary>退出时数据库会关闭：窗口关闭前排队的更新不能再读数据。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AClosedWindowIsNotUpdated(bool close) => UiHost.Run(async r =>
    {
        var w = await Open(r, "quota");
        await Until.True(() => SourceIds.Subscriptions.All(s => r.Host.Engine.Router.Health(s) is not null && !r.Host.IsChecking(s)), "打开页面时的检查");
        await UiHost.Pump();
        var before = UiHost.Words(w);
        r.Core.Settings.Set(EngineKeys.Source, "api"); // 没有密钥，页面上的说明会变
        if (close) w.Close();
        await UiHost.Pump();
        Assert.Equal(close, before.SequenceEqual(UiHost.Words(w)));
        w.Close();
    });

    /// <summary>设置中的开关也一样。</summary>
    [Fact]
    public Task SettingSwitchesWorkForAssistiveTools() => UiHost.Run(async r =>
    {
        var s = r.Core.Settings;
        var w = await Open(r, "voice");
        var c = UiHost.All<CheckBox>(w).First();
        ToggleByTool(c);
        Assert.False(s.Get(AssistKeys.Listen, true));
        ToggleByTool(c);
        Assert.True(s.Get(AssistKeys.Listen, true));
        ToggleByClick(c);
        Assert.False(s.Get(AssistKeys.Listen, true));
        w.Close();
    });

    /// <summary>A18：在设置中改语言，窗口马上更新。</summary>
    [Fact]
    public Task LanguageChangesAtOnce() => UiHost.Run(async r =>
    {
        var w = await Open(r, "general");
        Assert.Contains("快捷键", UiHost.Words(w));
        var english = UiHost.All<RadioButton>(w).First(b => b.Content as string == "English");
        english.IsChecked = true;
        await UiHost.Layout(w, 1200, 800);
        Assert.Equal("en", r.Core.Settings.Get(SettingKeys.Language, "zh"));
        Assert.Contains("Shortcuts", UiHost.Words(w));
        Assert.DoesNotContain(UiHost.Words(w), s => Chinese(s) && s != "中文");
        foreach (var page in Pages)
        {
            w.Go(page);
            await UiHost.Layout(w, 1200, 1500);
            Assert.DoesNotContain(UiHost.All<TextBox>(w).Select(x => x.Tag as string ?? ""), Chinese);
        }
        w.Close();
    });

    [Fact]
    public Task ChangesAreSavedAndUsedAtOnce() => UiHost.Run(async r =>
    {
        var s = r.Core.Settings;
        var w = await Open(r, "quota");
        TextBox Field(string name) => UiHost.All<TextBox>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
        void Type(TextBox b, string text) { b.Text = text; b.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, b, w) { RoutedEvent = Keyboard.LostKeyboardFocusEvent }); }
        Type(Field("每天 $"), "2.5");
        Assert.Equal(2.5, r.Host.Engine.Budget.Read(0).DayLimit);
        foreach (var bad in new[] { "-1", "abc", "NaN", "∞", "" }) Type(Field("每天 $"), bad);
        Assert.Equal(2.5, r.Host.Engine.Budget.Read(0).DayLimit);
        Assert.Equal("2.50", Field("每天 $").Text);
        Type(Field("给其他软件保留"), "101");
        Assert.Equal(0, s.Get(EngineKeys.Reserve, 0.0));
        Type(Field("给其他软件保留"), "15");
        Assert.Equal(15, s.Get(EngineKeys.Reserve, 0.0));
        UiHost.All<RadioButton>(w).First(b => b.Content as string == "DeepSeek").IsChecked = true;
        Assert.Equal("deepseek", s.Get(EngineKeys.ApiProvider, ""));

        w.Go("permission");
        await UiHost.Layout(w, 1200, 1200);
        UiHost.All<RadioButton>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "只看不动").IsChecked = true;
        Assert.Equal(PermissionMode.ViewOnly, r.Core.Permission);
        // 从主界面改变后，这里也跟着变
        r.Core.Permission = PermissionMode.Auto;
        w.Refresh();
        Assert.True(UiHost.All<RadioButton>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "自动执行").IsChecked);

        w.Go("voice");
        await UiHost.Layout(w, 1200, 800);
        Assert.True(s.Get(AssistKeys.Listen, true));
        UiHost.Click(UiHost.All<CheckBox>(w).First().Also(c => c.IsChecked = false));
        Assert.False(s.Get(AssistKeys.Listen, true));
        w.Close();
    });

    /// <summary>A17：密钥只进入凭据管理器，不显示，也不写入数据文件和日志。</summary>
    [Fact]
    public Task KeysAreNeverShownOrWritten() => UiHost.Run(async r =>
    {
        const string key = "sk" + "-test-visible-nowhere-12345"; // 假密钥
        var k = new KeyWindow(r.Vault, "claude");
        k.Box.Password = "短 key";
        // MemoryVault 不检查格式，用真实规则检查
        Assert.False(Engine.Secrets.KeyVault.Valid(k.Box.Password));
        k.Box.Password = key;
        Assert.True(k.Save());
        Assert.Equal("", k.Box.Password);
        Assert.Equal(key, r.Vault.Read("claude"));
        var w = await Open(r, "quota", 1500);
        var words = UiHost.Words(w).Concat(UiHost.All<TextBox>(w).Select(b => b.Text)).ToList();
        Assert.Contains("已保存，不显示内容", words);
        Assert.DoesNotContain(words, x => x.Contains("sk-test"));
        w.Close();
        await Task.Delay(300);
        foreach (var f in Directory.EnumerateFiles(r.Dir, "*", SearchOption.AllDirectories))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var m = new MemoryStream();
            s.CopyTo(m);
            Assert.False(System.Text.Encoding.UTF8.GetString(m.ToArray()).Contains(key) || System.Text.Encoding.Unicode.GetString(m.ToArray()).Contains(key), f);
        }
    });

    [Fact]
    public Task ModelsWithoutPriceAreExplained() => UiHost.Run(async r =>
    {
        var s = r.Core.Settings;
        s.Set(EngineKeys.ApiModel("openai", ModelTier.Fast), "my-model");
        var w = await Open(r, "model", 1200);
        Assert.Contains(UiHost.Words(w), x => x.Contains("没有价格") && x.Contains("my-model"));
        var p = new PriceWindow(s);
        Assert.False(p.Save("my-model", "1", "0")); // 输出价为 0 时上限不起作用
        Assert.False(p.Save("my-model", "-1", "2"));
        Assert.Null(PriceTable.Find(s, "openai", "my-model"));
        Assert.True(p.Save("my-model", "1", "2"));
        Assert.Equal(1, PriceTable.Find(s, "openai", "my-model")!.Cached);
        w.Refresh();
        await UiHost.Layout(w, 1200, 1200);
        Assert.DoesNotContain(UiHost.Words(w), x => x.Contains("my-model") && x.Contains("没有价格"));
        w.Close();
        p.Close();
    });

    [Fact]
    public Task RulesCanBeChangedExceptFixedOnes() => UiHost.Run(async r =>
    {
        var rules = r.Core.AppRules;
        Assert.True(new RuleWindow(rules, null, pattern: "SampleApp").Save());
        Assert.True(rules.IsProcessForbidden("SampleApp.exe"));
        var made = rules.All.Single(x => x.Pattern == "SampleApp");
        Assert.True(new RuleWindow(rules, made) { Allow = true }.Save());
        Assert.False(rules.IsProcessForbidden("SampleApp.exe"));
        foreach (var bad in new[] { "", "*", " ** ", "." }) Assert.False(new RuleWindow(rules, null, pattern: bad).Save());
        Assert.False(new RuleWindow(rules, null, pattern: "a*") { Allow = true }.Save());

        var w = await Open(r, "permission", 1400);
        Assert.Contains("固定，不能修改", UiHost.Words(w));
        Assert.Contains("OmniPilot 设置和确认窗口", UiHost.Words(w));
        // 其余每一行都有“修改”
        Assert.Equal(3 + rules.All.Count(x => x.Group == "user"), UiHost.All<Button>(w).Count(b => b.Content as string == "修改"));
        w.Close();
    });

    [DllImport("user32")] private static extern int RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern int UnregisterHotKey(nint h, int id);

    [DllImport("user32")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    private const byte CtrlKey = 0x11, AltKey = 0x12;

    /// <summary>另一个进程先占用 Ctrl+Alt+K：主键不会送到设置窗口，也要说明原因，原来的快捷键不变。</summary>
    [Fact, Trait("Kind", "Desktop")]
    public Task KeysTakenByAnotherProcessAreExplained() => UiHost.Run(async r =>
    {
        var log = Path.Combine(r.Dir, "hotkey.log");
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniPilot.TestWindow.exe"),
            ["--title", "OmniPilot 快捷键测试", "--log", log, "--hotkey", "ctrl+alt+k", "--x", "20", "--y", "20", "--w", "600", "--h", "400"]) { UseShellExecute = false })!;
        string[] Lines() { try { return File.Exists(log) ? File.ReadAllLines(log) : []; } catch (IOException) { return []; } }
        var w = await Open(r, "general");
        void Key(byte vk, bool down) => keybd_event(vk, 0, down ? 0u : 2u, 0);
        try
        {
            await Until.True(() => Lines().Contains("hotkey:held"), "另一个进程占用快捷键");
            w.Show();
            // 前面的测试刚操作过别的程序时，Windows 不允许只用 w.Activate() 到前面
            var handle = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            r.Core.BringToFront(OmniPilot.Core.Screen.WindowService.Get(handle)!, default);
            await Until.True(() => GetForegroundWindow() == handle, "设置窗口在最前面");
            var row = UiHost.All<GeneralPage.HotkeyRow>(w).First();
            var before = row.Keys;
            var change = UiHost.All<Button>(row).First(b => b.Content as string == "更改");

            UiHost.Click(change);
            await UiHost.Pump();
            Key(CtrlKey, true); Key(AltKey, true); Key(0x4B, true); Key(0x4B, false); Key(AltKey, false); Key(CtrlKey, false);
            await Until.True(() => row.Error.Length > 0, "说明原因");
            Assert.Equal("这个组合可能已被其他软件占用，请换一个。", row.Error);
            Assert.Contains("hotkey", Lines()); // 真的被另一个进程收走
            Assert.Equal(before, row.Keys);

            // 一直按着不放，约 3 秒后也要说明
            UiHost.Click(change);
            await UiHost.Pump();
            Assert.Equal("", row.Error);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Key(CtrlKey, true);
            await Until.True(() => row.Error.Length > 0, "等待后说明原因");
            Assert.InRange(sw.ElapsedMilliseconds, 2500, 4500);
            Key(CtrlKey, false);

            // 没有被占用的组合照常可以换
            UiHost.Click(change);
            await UiHost.Pump();
            Key(CtrlKey, true); Key(AltKey, true); Key(0x79, true); Key(0x79, false); Key(AltKey, false); Key(CtrlKey, false);
            await Until.True(() => row.Keys == "Ctrl+Alt+F10", "换成新的组合");
            Assert.Equal("", row.Error);
        }
        finally
        {
            Key(AltKey, false); Key(CtrlKey, false);
            w.Close();
            if (!p.HasExited) p.Kill();
        }
    });

    [Fact]
    public Task HotkeyConflictsAreExplained() => UiHost.Run(async r =>
    {
        var s = r.Core.Settings;
        var w = await Open(r, "general");
        var rows = UiHost.All<GeneralPage.HotkeyRow>(w).ToList();
        Assert.Equal(3, rows.Count);
        Assert.NotEqual(0, RegisterHotKey(0, 77, 7, 0x79)); // Ctrl+Alt+Shift+F10 已被占用
        try
        {
            Assert.False(rows[0].Try("Ctrl+Alt+Shift+F10"));
            Assert.Contains("占用", rows[0].Error);
            Assert.False(rows[1].Try("Ctrl+Alt+Shift+F10"));
        }
        finally { _ = UnregisterHotKey(0, 77); }
        Assert.Equal("Ctrl+Alt+Shift+F2", s.Get(UiServices.HotkeySetting, ""));
        s.Set(SettingKeys.Language, "en"); // 已经显示的说明跟着换语言
        await UiHost.Pump();
        Assert.StartsWith("Ctrl+Alt+Shift+F10 is used by another program.", rows[0].Error);
        s.Set(SettingKeys.Language, "zh");
        await UiHost.Pump();
        Assert.False(rows[0].Try("Shift+A"));
        Assert.False(rows[0].Try("Ctrl+Esc"));
        Assert.False(rows[1].Try("Ctrl+Alt+Shift+F8")); // 和翻译相同
        Assert.True(rows[0].Try("Ctrl+Alt+Shift+F10"));
        Assert.Equal("", rows[0].Error);
        Assert.Equal("Ctrl+Alt+Shift+F10", s.Get(UiServices.HotkeySetting, ""));
        Assert.Equal(0, RegisterHotKey(0, 78, 7, 0x79)); // 新的已经登记
        Assert.NotEqual(0, RegisterHotKey(0, 78, 7, 0x71)); // 旧的已经放开
        _ = UnregisterHotKey(0, 78);
        w.Close();
    });

    [Fact]
    public Task HistoryIsTrimmedByAge() => UiHost.Run(async r =>
    {
        long id = r.Core.History.BeginTask("旧的要求", "text", "codex");
        r.Core.History.EndTask(id, TaskState.Completed, "好了");
        using (var c = r.Core.Db.Open())
        {
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE tasks SET started=started-8640000000"; // 100 天前，单位是毫秒
            q.ExecuteNonQuery();
        }
        r.Host.TrimHistory();
        Assert.NotNull(r.Core.History.Get(id)); // 默认一直保留
        r.Core.Settings.Set(AppKeys.HistoryDays, 30);
        r.Host.TrimHistory();
        Assert.Null(r.Core.History.Get(id));
        await Task.CompletedTask;
    });

    [Fact]
    public void LicensesAreShipped()
    {
        Assert.Contains("MIT License", AboutPage.Read("LICENSE.txt"));
        var third = AboutPage.Read("THIRD-PARTY-NOTICES.txt");
        foreach (var name in new[] { "FlaUI", "ModelContextProtocol", "Markdig", "Microsoft.Data.Sqlite", "WebView2", ".NET" }) Assert.Contains(name, third);
    }
}

internal static class Fluent { public static T Also<T>(this T t, Action<T> f) { f(t); return t; } }
