using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using OmniDeck.App.Columns;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Settings;

/// <summary>AC8 on the real window with real WebView2 pages, on local test pages only.</summary>
[TestClass]
public sealed class SettingsTests
{
    private const string SiteA = "a.omnideck.test";
    private const string SiteB = "b.omnideck.test";

    /// <summary>Its number is in the project file; SettingsRuleTests compares it with the installer.</summary>
    private static readonly string Version = typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3);

    /// <summary>Workspace "One" with two columns, "Two" with one. The names are English to find texts that were not translated.</summary>
    private static string Seed()
    {
        var folder = TestApp.NewFolder();
        using var services = new AppServices(new DataPaths(folder));
        var (one, two) = (services.Columns.AddWorkspace("One"), services.Columns.AddWorkspace("Two"));
        var (a, b) = (services.Accounts.Create(SiteA, "Main"), services.Accounts.Create(SiteB, "Main"));
        services.Columns.Add(one, a.Id, TestApp.A);
        services.Columns.Add(one, b.Id, TestApp.B);
        services.Columns.Add(two, b.Id, TestApp.B);
        return folder;
    }

    private static Task With(Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var app = await TestApp.StartAsync(Seed());
        try
        {
            await test(app);
        }
        finally
        {
            await End(app);
        }
    });

    private static async Task End(TestApp app)
    {
        Preferences.Of(app.Services).SetCloseToTray(false); // so that closing really closes
        foreach (var other in WorkspaceManager.Of(app.Services).Windows.Where(w => w != app.Window)) other.Close();
        await app.CloseAsync();
        Texts.Apply("zh-CN");
        ThemeSwitch.ShowWindows(dark: false);
    }

    private static SettingsWindow Open(TestApp app)
    {
        var window = new SettingsWindow(app.Services) { Owner = app.Window, ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static IEnumerable<string> VisibleTexts(Window window)
    {
        window.UpdateLayout();
        return Ui.Find<TextBlock>(window).Where(t => t.IsVisible).Select(t => new TextRange(t.ContentStart, t.ContentEnd).Text)
            .Concat(Ui.Find<FrameworkElement>(window).Where(e => e.IsVisible).Select(e => e.ToolTip as string ?? ""))
            .Concat(Ui.Find<FrameworkElement>(window).Where(e => e.IsVisible).Select(System.Windows.Automation.AutomationProperties.GetName))
            .Where(t => t.Length > 0);
    }

    // ---- Window ----

    [TestMethod]
    public Task Window_ShowsWhatIsSavedAndMatchesTheMockup() => With(app =>
    {
        var settings = Open(app);
        Assert.AreEqual((true, false, true, false, false), (settings.ChineseButton.IsChecked, settings.EnglishButton.IsChecked,
            settings.LightButton.IsChecked, settings.DarkButton.IsChecked, settings.TraySwitch.IsChecked));
        var texts = VisibleTexts(settings).ToList();
        CollectionAssert.IsSubsetOf(new[]
        {
            "设置 — OmniDeck", "常规", "快捷键", "账号", "隐私和数据", "Ctrl + 1–9", "Ctrl + Shift + M", "Ctrl + D", $"{SiteA} · Main",
            "OmniDeck 不收集平台密码，密码自动保存已关闭。除下面写明的情况外，不上传任何数据。",
            "AI 接口默认没有设置。设置后，只在你操作时把内容发给你选的公司：用句子提问并搜索时发送问题，用来转成关键词；总结（包括随后生成图表）时发送问题和所勾选栏目（包括后台工作空间）中的文字；翻译时发送所选的句子；检查时发送一句测试问题。密钥加密保存在本机。",
            "恶意网站检查（SmartScreen）已开启，部分网址会发给微软检查。",
            "网页组件 WebView2 会向微软发送必要的诊断数据，崩溃报告不发送。", @"本地应用数据文件夹 \ OmniDeck", "版本 " + Version, "第三方许可",
        }, texts);
        Assert.IsFalse(texts.Any(t => t.Contains(app.Services.Paths.Root, StringComparison.OrdinalIgnoreCase)), "the path would show the name of the Windows user");
        Shots.Save(settings, "settings");
        Shots.Save(app.Window, "settings-rail");
        settings.Close();
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Window_OpensFromTheRail() => With(async app =>
    {
        var seen = false;
        _ = Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await Ui.Until(() => Application.Current.Windows.OfType<SettingsWindow>().Any(w => w.IsLoaded), "settings");
            var settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
            seen = settings.Owner == app.Window;
            settings.Close();
        });
        Ui.Click(app.Window.SettingsButton);
        Assert.IsTrue(seen);
    });

    /// <summary>The assistant can be on another screen than the main window, which may be minimised.</summary>
    [TestMethod]
    public Task Window_OpensWhereTheAssistantIs() => With(async app =>
    {
        var assistant = app.Window.Assistant;
        assistant.Show();
        Assert.AreSame(app.Window, (await Setup()).Owner);

        assistant.Move(toOwnWindow: true);
        var own = assistant.OwnWindow!;
        app.Window.WindowState = WindowState.Minimized;
        (own.Left, own.Top, own.Width, own.Height) = (40, 30, 1300, 820);
        own.UpdateLayout();
        var (owner, middle) = await Setup();
        Assert.AreSame(own, owner);
        Assert.AreEqual(own.Left + own.ActualWidth / 2, middle.X, 2);
        Assert.AreEqual(own.Top + own.ActualHeight / 2, middle.Y, 2);
        Assert.AreEqual(WindowState.Minimized, app.Window.WindowState);

        async Task<(Window? Owner, Point Middle)> Setup()
        {
            (Window?, Point)? seen = null;
            _ = Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                await Ui.Until(() => Application.Current.Windows.OfType<SettingsWindow>().Any(w => w.IsLoaded), "settings");
                var settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
                if (settings.Ai.IsVisible) seen = (settings.Owner, new Point(settings.Left + settings.ActualWidth / 2, settings.Top + settings.ActualHeight / 2));
                settings.Close();
            });
            Ui.Click(assistant.Panel.SetupButton);
            await Ui.Until(() => !Application.Current.Windows.OfType<SettingsWindow>().Any(), "closed settings");
            return seen ?? throw new AssertFailedException("the page of the AI services was not shown");
        }
    });

    [TestMethod]
    public Task Window_OpensTheDataFolderAndTheLicenses() => With(app =>
    {
        var opened = new List<string>();
        var settings = Open(app);
        settings.OpenPath = opened.Add;
        Ui.Click(settings.FolderButton);
        settings.LicensesLink.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent, settings.LicensesLink));
        CollectionAssert.AreEqual(new[] { app.Services.Paths.Root, Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt") }, opened);
        Assert.IsTrue(Directory.Exists(opened[0]) && File.Exists(opened[1]));
        settings.Close();
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Window_SaysWhereAPortableCopyKeepsItsData() => Ui.Run(() =>
    {
        using var services = new AppServices(new DataPaths(TestApp.NewFolder(), isPortable: true));
        Texts.Apply("zh-CN");
        var settings = new SettingsWindow(services);
        Assert.AreEqual("便携版：程序旁边的 Data 文件夹", settings.PlaceText.Text);
        settings.Close();
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task Window_SaysWhenTheDataFolderWasChosen() => Ui.Run(() =>
    {
        using var services = new AppServices(new DataPaths(TestApp.NewFolder(), isChosen: true));
        Texts.Apply("zh-CN");
        var settings = new SettingsWindow(services);
        Assert.AreEqual("由环境变量 OMNIDECK_DATA_DIR 指定", settings.PlaceText.Text);
        settings.Close();
        return Task.CompletedTask;
    });

    // ---- Language and theme ----

    [TestMethod]
    public Task Language_ChangesEveryOpenWindowAtOnceAndIsKept() => Ui.Run(async () =>
    {
        var folder = Seed();
        var app = await TestApp.StartAsync(folder);
        var settings = Open(app);
        app.Window.Favorites.Toggle();
        Assert.IsTrue(VisibleTexts(app.Window).Any(t => t == "新增栏目"));
        Ui.Click(settings.EnglishButton);

        foreach (var window in new Window[] { app.Window, settings })
        {
            var chinese = VisibleTexts(window).Where(t => t.Any(c => c is >= '\u4e00' and <= '\u9fff')).Distinct().ToArray();
            CollectionAssert.AreEqual(window == settings ? new[] { "中文" } : [], chinese, "not translated: " + string.Join(" / ", chinese));
        }
        CollectionAssert.IsSubsetOf(new[] { "Used by 1 column(s)", "Used by 2 column(s)", "Settings — OmniDeck", "Version " + Version }, VisibleTexts(settings).ToList());
        Assert.AreEqual(1, await app.Loads(app.Deck.Views[0]), "pages stay as they are");
        Shots.Save(app.Window, "main-english");
        settings.Close();
        await app.CloseAsync();

        app = await TestApp.StartAsync(folder);
        Assert.AreEqual("en-US", Texts.Language);
        Assert.AreEqual("en-US", app.Services.Web.Language);
        settings = Open(app);
        Assert.IsTrue(settings.EnglishButton.IsChecked);
        Ui.Click(settings.ChineseButton);
        Assert.IsTrue(VisibleTexts(settings).Contains("常规"));
        settings.Close();
        await End(app);
    });

    [TestMethod]
    public Task Theme_ChangesWindowsAndPagesAtOnceAndIsKept() => Ui.Run(async () =>
    {
        const string prefersDark = "matchMedia('(prefers-color-scheme: dark)').matches";
        var folder = Seed();
        var app = await TestApp.StartAsync(folder);
        Assert.AreEqual("false", await app.Js(app.Deck.Views[0], prefersDark));
        await TestApp.Gesture(app.Deck.Views[0].Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "popup");
        var settings = Open(app);
        Ui.Click(settings.DarkButton);

        Assert.AreEqual(ThemeMode.Dark, Application.Current.ThemeMode);
        foreach (var view in app.Deck.Views)
            await Ui.Until(async () => await app.Js(view, prefersDark) == "true", "dark page");
        await Ui.Until(async () => await app.Services.Popups[0].Web!.CoreWebView2.ExecuteScriptAsync(prefersDark) == "true", "dark sign-in window");
        Assert.AreEqual(1, await app.Loads(app.Deck.Views[0]), "pages are not loaded again");
        Shots.Save(settings, "settings-dark");
        Shots.Save(app.Window, "main-dark");
        Ui.Click(settings.EnglishButton);
        Shots.Save(settings, "settings-dark-english");
        settings.Close();
        await app.CloseAsync();

        app = await TestApp.StartAsync(folder);
        Assert.AreEqual(ThemeMode.Dark, Application.Current.ThemeMode);
        Assert.AreEqual("true", await app.Js(app.Deck.Views[0], prefersDark), "a new page starts dark");
        settings = Open(app);
        Assert.IsTrue(settings.DarkButton.IsChecked);
        Ui.Click(settings.LightButton);
        await Ui.Until(async () => await app.Js(app.Deck.Views[0], prefersDark) == "false", "light again");
        settings.Close();
        await End(app);
    });

    /// <summary>These windows have the title bar of Windows, unlike the others.</summary>
    [TestMethod]
    public Task OwnWindows_FollowTheLanguageAndTheTheme() => With(async app =>
    {
        foreach (var dock in app.Window.Docks)
        {
            dock.Show();
            dock.Move(toOwnWindow: true);
        }
        var own = app.Window.Docks.ConvertAll(d => d.OwnWindow!);
        Assert.IsNotEmpty(own);
        await TestApp.Gesture(app.Deck.Views[0].Web!.CoreWebView2, "openLogin()");
        await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "sign-in window");
        var settings = Open(app);
        try
        {
            foreach (var dark in new[] { true, false })
            {
                Ui.Click(dark ? settings.EnglishButton : settings.ChineseButton);
                Ui.Click(dark ? settings.DarkButton : settings.LightButton);
                foreach (var window in own)
                {
                    var texts = VisibleTexts(window).Append(window.Title).ToList();
                    Assert.IsGreaterThan(5, texts.Count);
                    Assert.AreEqual(!dark, texts.Any(t => t.Any(c => c is >= '\u4e00' and <= '\u9fff')), string.Join(" / ", texts));
                    await Shows(window, dark);
                    Shots.Write(Shots.Capture(window).Picture, $"own-{own.IndexOf(window)}-{(dark ? "dark-english" : "light")}");
                }
                await Shows(app.Services.Popups[0], dark);
            }

            // One that is opened later begins with the theme in use.
            Ui.Click(settings.DarkButton);
            app.Window.Trends.Move(toOwnWindow: false);
            app.Window.Trends.Move(toOwnWindow: true);
            await Shows(app.Window.Trends.OwnWindow!, dark: true);
        }
        finally
        {
            settings.Close();
        }

        static Task Shows(Window window, bool dark) => Ui.Until(() =>
        {
            var (picture, corner) = Shots.Capture((FrameworkElement)window.Content);
            // The title bar, right of the title and left of the buttons. A sign-in window has a page of its own below it.
            return Fits(corner.Y / 2) && (window is not PanelWindow || Fits(picture.PixelHeight - 30));

            bool Fits(double y)
            {
                var pixel = new byte[4];
                picture.CopyPixels(new Int32Rect((int)(picture.PixelWidth * 0.6), (int)y, 1, 1), pixel, 4, 0);
                var colors = pixel.Take(3); // the fourth byte is not used
                return dark ? colors.Max() < 90 : colors.Min() > 200;
            }
        }, $"colours of {window.Title}, dark: {dark}", 5);
    });

    // ---- Shortcuts ----

    [TestMethod]
    public Task Shortcuts_DoWhatTheSettingsWindowSays() => With(async app =>
    {
        var (manager, favorites) = (WorkspaceManager.Of(app.Services), FavoriteService.Of(app.Services));
        var first = app.Deck;
        Shortcuts.Run(app.Services, app.Window, new Shortcut(ShortcutKind.Workspace, 2));
        Assert.AreEqual(manager.Store.All()[1].Id, app.Deck.WorkspaceId);
        await app.Ready(app.Deck.Views[0]);
        Shortcuts.Run(app.Services, app.Window, new Shortcut(ShortcutKind.Workspace, 9));
        Assert.AreEqual(manager.Store.All()[1].Id, app.Deck.WorkspaceId, "there is no ninth workspace");
        Shortcuts.Run(app.Services, app.Window, new Shortcut(ShortcutKind.Workspace, 1));
        Assert.AreSame(first, app.Deck);

        var current = app.Deck.Current!;
        Shortcuts.Run(app.Services, app.Window, new Shortcut(ShortcutKind.MaximizeColumn));
        Assert.AreSame(current, app.Deck.Maximized);
        Shortcuts.Run(app.Services, app.Window, new Shortcut(ShortcutKind.MaximizeColumn));
        Assert.IsNull(app.Deck.Maximized);

        Shortcuts.Run(app.Services, app.Window, new Shortcut(ShortcutKind.SavePage));
        Assert.AreEqual(current.CurrentUrl, favorites.Store.All().Single().Url);
    });

    /// <summary>
    /// Windows hands over Ctrl+Shift+M before an input method sees it, but only while the window is active.
    /// The real keys are pressed in <see cref="SettingsInputTests"/>.
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public Task MaximizeKeys_AreTakenFromWindowsOnlyWhileTheWindowIsActive() => With(async app =>
    {
        const int activate = 0x0006, hotKey = 0x0312;
        var handle = new System.Windows.Interop.WindowInteropHelper(app.Window).Handle;
        var (current, other) = (app.Deck.Current!, app.Deck.Views[1]);
        SendMessage(handle, activate, 1, 0);
        Assert.IsFalse(TryTakeKeys(), "in use by the active window");
        SendMessage(handle, hotKey, 1, 0);
        Assert.AreSame(current, app.Deck.Maximized);
        SendMessage(handle, hotKey, 1, 0);
        Assert.IsNull(app.Deck.Maximized);
        app.Deck.SetCurrent(other);
        SendMessage(handle, hotKey, 1, 0);
        Assert.AreSame(other, app.Deck.Maximized);

        SendMessage(handle, activate, 0, 0);
        Assert.IsTrue(TryTakeKeys(), "free for other programs");

        // Another program gives the keys back a moment too late.
        Assert.IsTrue(RegisterHotKey(0, 77, 0x0002 | 0x0004, 0x4D));
        SendMessage(handle, activate, 1, 0);
        UnregisterHotKey(0, 77);
        await Ui.Until(() => !TryTakeKeys(), "second try", 3);
        SendMessage(handle, activate, 0, 0);
        Assert.IsFalse(System.IO.File.Exists(app.Services.Log.CurrentFile), "nothing went wrong");
    });

    /// <summary>Another program holds the keys when the window opens and gives them back while the window stays in front.</summary>
    [TestMethod]
    [DoNotParallelize]
    public Task MaximizeKeys_AreTakenAsSoonAsAnotherProgramGivesThemBack() => With(async app =>
    {
        const int activate = 0x0006;
        var handle = new System.Windows.Interop.WindowInteropHelper(app.Window).Handle;
        SendMessage(handle, activate, 0, 0);
        await HoldKeys();
        try
        {
            SendMessage(handle, activate, 1, 0);
            await Task.Delay(3000); // longer than the first two tries
        }
        finally
        {
            UnregisterHotKey(0, 77);
        }
        await Ui.Until(() => !TryTakeKeys(), "keys taken while the window stays active", 5);
        var log = System.IO.File.ReadAllLines(app.Services.Log.CurrentFile);
        Assert.HasCount(1, log.Where(l => l.Contains("maximize-keys-unavailable")).ToArray(), "reported once, however many tries failed");

        // Behind another window it stops trying.
        SendMessage(handle, activate, 0, 0);
        await HoldKeys();
        SendMessage(handle, activate, 1, 0);
        SendMessage(handle, activate, 0, 0);
        UnregisterHotKey(0, 77);
        for (var i = 0; i < 25; i++)
        {
            await Task.Delay(100);
            Assert.IsTrue(TryTakeKeys(), "free while the window is not active");
        }

        // Acts as the other program. A window of a test running at the same time may have the keys for a moment.
        static Task HoldKeys() => Ui.Until(() => RegisterHotKey(0, 77, 0x0002 | 0x0004, 0x4D), "keys for the other program", 10);
    });

    private static bool TryTakeKeys()
    {
        if (!RegisterHotKey(0, 77, 0x0002 | 0x0004 /* Ctrl + Shift */, 0x4D /* M */)) return false;
        UnregisterHotKey(0, 77);
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SendMessage(IntPtr hwnd, int message, nint w, nint l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    // ---- Tray ----

    [TestMethod]
    public Task Tray_IsOffAtFirst() => With(async app =>
    {
        var tray = Tray.Of(app.Services);
        Assert.IsNull(tray.Icon);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;
        app.Window.Close();
        Assert.IsTrue(closed);
        await Task.Yield();
    });

    [TestMethod]
    public Task Tray_ClosingKeepsThePagesUntilTheWindowIsOpenedAgain() => With(async app =>
    {
        var delay = DeckView.PauseDelay;
        DeckView.PauseDelay = TimeSpan.FromMilliseconds(300);
        try
        {
            var (view, tray) = (app.Deck.Views[0], Tray.Of(app.Services));
            var settings = Open(app);
            Ui.Click(settings.TraySwitch);
            Assert.IsTrue(tray.Icon!.Visible);
            settings.Close();
            await app.Js(view, "text.value='draft'");
            await TestApp.Gesture(view.Web!.CoreWebView2, "openLogin()");
            await Ui.Until(() => app.Services.Popups is [{ Web: not null }], "popup");

            app.Window.Close();
            await Ui.Until(() => !app.Window.IsVisible, "hidden");
            Assert.IsTrue(tray.IsInTray);
            Assert.IsEmpty(app.Services.Popups, "no sign-in window is left on its own");
            await Ui.Until(() => app.Deck.Views.All(v => v.IsPaused), "paused in the tray");

            var menu = tray.Icon.ContextMenuStrip!.Items;
            CollectionAssert.AreEqual(new[] { "打开 OmniDeck", "退出" }, menu.Cast<System.Windows.Forms.ToolStripItem>().Select(i => i.Text).ToArray());
            menu[0].PerformClick();
            await Ui.Until(() => app.Window.IsVisible && !view.IsPaused, "back again");
            Assert.IsFalse(tray.IsInTray);
            Assert.AreEqual("\"draft\"", await app.Js(view, "text.value"));
            Assert.AreEqual(1, await app.Loads(view));

            settings = Open(app);
            Ui.Click(settings.TraySwitch);
            Assert.IsNull(tray.Icon, "switched off again");
            settings.Close();
        }
        finally
        {
            DeckView.PauseDelay = delay;
        }
    });

    [TestMethod]
    public Task Tray_BringsAMinimisedWindowBackToItsPlace() => With(async app =>
    {
        Preferences.Of(app.Services).SetCloseToTray(true);
        var before = new Rect(app.Window.Left, app.Window.Top, app.Window.Width, app.Window.Height);
        app.Window.WindowState = WindowState.Minimized;
        app.Window.Close();
        await Ui.Until(() => !app.Window.IsVisible, "hidden");
        await Tray.Of(app.Services).OpenAsync();
        await Ui.Until(() => app.Window.IsVisible && app.Window.WindowState == WindowState.Normal, "restored");
        Assert.AreEqual(before, new Rect(app.Window.Left, app.Window.Top, app.Window.Width, app.Window.Height));
    });

    [TestMethod]
    public Task Tray_BringsBackAllWindowsThatWereClosedTogether() => With(async app =>
    {
        Preferences.Of(app.Services).SetCloseToTray(true);
        var (manager, tray) = (WorkspaceManager.Of(app.Services), Tray.Of(app.Services));
        var second = manager.Store.All()[1].Id;
        var other = await manager.OpenInNewWindowAsync(second, app.Window);
        await Ui.Until(() => manager.Store.Windows().Count == 2, "both windows saved");

        other.Close();
        Assert.IsFalse(tray.IsInTray, "one window is still open");
        app.Window.Close();
        await Ui.Until(() => !app.Window.IsVisible, "hidden");
        Assert.HasCount(1, manager.Windows);
        await tray.OpenAsync();
        Assert.IsTrue(app.Window.IsVisible);
        Assert.HasCount(2, manager.Windows);
        Assert.AreEqual(second, manager.Windows[1].Deck.WorkspaceId);
        Assert.HasCount(2, manager.Store.Windows());
    });

    [TestMethod]
    public Task Tray_ExitReallyEndsAndRemembersTheWindow() => Ui.Run(async () =>
    {
        var folder = Seed();
        var app = await TestApp.StartAsync(folder);
        Preferences.Of(app.Services).SetCloseToTray(true);
        var tray = Tray.Of(app.Services);
        var closed = false;
        app.Window.Closed += (_, _) => closed = true;
        app.Window.Close();
        await Ui.Until(() => !app.Window.IsVisible, "hidden");
        Assert.IsFalse(closed);
        tray.Icon!.ContextMenuStrip!.Items[1].PerformClick();
        await Ui.Until(() => closed, "closed");
        Assert.IsNull(tray.Icon, "no dead icon stays behind");
        Assert.HasCount(1, WorkspaceManager.Of(app.Services).Store.Windows());
        await app.CloseAsync();

        app = await TestApp.StartAsync(folder);
        Assert.IsTrue(Tray.Of(app.Services).Icon!.Visible, "the setting is kept");
        await End(app);
    });

    /// <summary>The real program: closing leaves it running, and starting it again shows the same window.</summary>
    [TestMethod]
    public async Task Tray_StartingTheProgramAgainShowsTheHiddenWindow()
    {
        var folder = TestApp.NewFolder();
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(AppContext.BaseDirectory, file);
            if (relative.Contains('\\') && !relative.StartsWith(@"runtimes\win-x64\")) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, relative))!);
            File.Copy(file, Path.Combine(folder, relative));
        }
        File.WriteAllText(Path.Combine(folder, DataPaths.PortableMarker), "");
        using (var db = Database.Open(Path.Combine(folder, "Data", "omnideck.db")))
        {
            new ColumnStore(db).AddWorkspace("空");
            new AppSettings(db).CloseToTray = true;
        }

        var exe = Path.Combine(folder, "OmniDeck.exe");
        using var program = Process.Start(exe);
        try
        {
            await WindowIs(program, visible: true);
            Assert.IsTrue(program.CloseMainWindow());
            await WindowIs(program, visible: false);
            await Task.Delay(500);
            Assert.IsFalse(program.HasExited, "it stays in the tray");

            using var again = Process.Start(exe);
            await again.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await WindowIs(program, visible: true);
        }
        finally
        {
            program.Kill();
            await program.WaitForExitAsync();
        }
        var log = Path.Combine(folder, "Data", "logs", "omnideck.log");
        Assert.IsFalse(File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "");
    }

    /// <summary>A hidden window does not count as the main window of a process.</summary>
    private static async Task WindowIs(Process program, bool visible)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            program.Refresh();
            if (program.HasExited) Assert.Fail("the program stopped");
            if (program.MainWindowHandle != 0 == visible) return;
            await Task.Delay(50);
        }
        Assert.Fail($"window visible={visible} was not reached");
    }
}
