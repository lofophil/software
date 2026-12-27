using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;

namespace OmniDeck.Tests.Shell;

/// <summary>Uses the app the way a screen reader does: through UI Automation from outside, without mouse or keyboard.</summary>
[TestClass]
public sealed class AccessibilityTests
{
    private static Task With(Func<TestApp, Task> test) => Ui.Run(async () =>
    {
        var app = await TestApp.StartAsync(Surfaces.Seed());
        try
        {
            await test(app);
        }
        finally
        {
            Preferences.Of(app.Services).SetCloseToTray(false); // so that closing really closes
            await app.CloseAsync();
            Texts.Apply("zh-CN");
            ThemeSwitch.ShowWindows(dark: false);
        }
    });

    private static IntPtr HandleOf(FrameworkElement element) => ((HwndSource)PresentationSource.FromVisual(element)).Handle;

    /// <summary>Finds a control by its name and acts on it. The client must not run on the thread of the windows it asks.</summary>
    private static async Task Use<T>(Window window, string id, AutomationPattern pattern, Action<T> act)
    {
        window.UpdateLayout();
        var handle = HandleOf(window);
        await Task.Run(() =>
        {
            var found = AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            Assert.IsNotNull(found, id);
            act((T)found.GetCurrentPattern(pattern));
        });
    }

    private static Task Select(Window window, string id) =>
        Use<SelectionItemPattern>(window, id, SelectionItemPattern.Pattern, p => p.Select());

    private static string? Saved(TestApp app, string key) =>
        app.Services.Db.Query("SELECT value FROM settings WHERE key=$key", r => r.GetString(0), ("$key", key)).SingleOrDefault();

    private static SettingsWindow OpenSettings(TestApp app)
    {
        var settings = new SettingsWindow(app.Services) { Owner = app.Window, ShowActivated = false };
        settings.Show();
        return settings;
    }

    // ---- Choosing without a click ----

    [TestMethod]
    public Task Layout_SelectedWithoutAClick_ChangesAndIsSaved() => With(async app =>
    {
        foreach (var (id, layout, saved) in new[]
                 {
                     ("GridButton", LayoutKind.Grid, "grid"), ("MainButton", LayoutKind.Main, "main"), ("ColumnsButton", LayoutKind.Columns, "columns"),
                 })
        {
            await Select(app.Window, id);
            Assert.AreEqual(layout, app.Deck.Layout);
            Assert.AreEqual(saved, WorkspaceManager.Of(app.Services).Store.All()[0].Layout);
        }
    });

    [TestMethod]
    public Task Language_SelectedWithoutAClick_ChangesAndIsSaved() => With(async app =>
    {
        var settings = OpenSettings(app);
        Assert.IsNull(Saved(app, "language"), "opening the window saves nothing");
        await Select(settings, "EnglishButton");
        Assert.AreEqual(("en-US", "en-US"), (Texts.Language, Saved(app, "language")));
        Assert.AreEqual("Settings — OmniDeck", settings.Title);
        await Select(settings, "ChineseButton");
        Assert.AreEqual(("zh-CN", "zh-CN"), (Texts.Language, Saved(app, "language")));
        settings.Close();
    });

    [TestMethod]
    public Task Theme_SelectedWithoutAClick_ChangesAndIsSaved() => With(async app =>
    {
        var settings = OpenSettings(app);
        Assert.IsNull(Saved(app, "theme"), "opening the window saves nothing");
        await Select(settings, "DarkButton");
        Assert.AreEqual((ThemeMode.Dark, "dark"), (Application.Current.ThemeMode, Saved(app, "theme")));
        await Select(settings, "LightButton");
        Assert.AreEqual((ThemeMode.Light, "light"), (Application.Current.ThemeMode, Saved(app, "theme")));
        settings.Close();
    });

    [TestMethod]
    public Task Tray_ToggledWithoutAClick_ChangesAndIsSaved() => With(async app =>
    {
        var settings = OpenSettings(app);
        Assert.IsNull(Saved(app, "close_to_tray"), "opening the window saves nothing");
        var values = new List<string?>();
        foreach (var on in new[] { true, false })
        {
            await Use<TogglePattern>(settings, "TraySwitch", TogglePattern.Pattern, p => p.Toggle());
            Assert.AreEqual(on, Preferences.Of(app.Services).CloseToTray);
            Assert.AreEqual(on, Tray.Of(app.Services).Icon is not null);
            values.Add(Saved(app, "close_to_tray"));
        }
        Assert.IsTrue(values[0] is not null && values[1] is not null && values[0] != values[1], string.Join(" / ", values));
        settings.Close();
    });

    // ---- Names ----

    private sealed record Item(string Type, string Id, string Name);

    /// <summary>Everything a user can reach. Web pages and the parts of scroll bars are left out.</summary>
    private static Task<List<Item>> Read(FrameworkElement root)
    {
        root.UpdateLayout();
        var handle = HandleOf(root);
        return Task.Run(() =>
        {
            var items = new List<Item>();
            Visit(AutomationElement.FromHandle(handle));
            return items;

            void Visit(AutomationElement element)
            {
                var info = element.Current;
                if (info.ControlType == ControlType.ScrollBar || info.ClassName.StartsWith("Chrome_")) return;
                items.Add(new Item(info.ControlType.ProgrammaticName, info.AutomationId, info.Name));
                for (var child = TreeWalker.ControlViewWalker.GetFirstChild(element); child is not null; child = TreeWalker.ControlViewWalker.GetNextSibling(child))
                    Visit(child);
            }
        });
    }

    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("en-US")]
    public Task Names_EveryControlSaysWhatItShows(string language) => With(async app =>
    {
        Preferences.Of(app.Services).SetLanguage(language);
        var all = new List<(string Place, Item Item)>();
        await Surfaces.ForEach(app, async (place, root) => all.AddRange((await Read(root)).Select(i => (place, i))));

        var controls = all.Where(a => Regex.IsMatch(a.Item.Type, "Button|Item|Edit|ComboBox|CheckBox|Hyperlink")).ToList();
        Assert.IsGreaterThan(200, controls.Count);
        Assert.AreEqual("", string.Join(Environment.NewLine, controls.Where(a => a.Item.Name.Length == 0).Distinct()), "no name");
        var profiles = app.Services.Accounts.All().ConvertAll(a => a.Profile);
        Assert.AreEqual("", string.Join(Environment.NewLine,
            all.Where(a => a.Item.Name.Contains('{') || a.Item.Name.Contains("OmniDeck.") || profiles.Any(a.Item.Name.Contains)).Distinct()), "internal text");

        foreach (var (id, key) in new[]
                 {
                     ("AddButton", "Add.Title"), ("ExportButton", "Library.Export"), ("EmptyButton", "Library.EmptyTrash"), ("RestoreButton", "Library.Restore"),
                     ("ReloadButton", "Column.Reload"), ("ExternalButton", "Column.OpenExternal"),
                 })
            CollectionAssert.AreEqual(new[] { Texts.Get(key) }, all.Where(a => a.Item.Id == id).Select(a => a.Item.Name).Distinct().ToArray(), id);

        var entries = all.Where(a => a.Item.Type.EndsWith("Item")).Select(a => (a.Place, a.Item.Name)).ToList();
        foreach (var entry in new[]
                 {
                     ("favourites", Surfaces.Workspace), ("favourites", Surfaces.OtherWorkspace), ("favourites", Surfaces.Title + "1"),
                     ("SettingsWindow", "X · " + Surfaces.Account), ("AddColumnWindow", "Facebook"),
                     ("trends", Texts.Format("Trends.InWorkspace", "暴雨预警发布", "2026-12-25")),
                 })
            Assert.Contains(entry, entries);
        Assert.Contains(("network", Texts.Format("Trends.NodeName", Texts.Get("Trends.Kind.Place"), "机场")), controls.Select(a => (a.Place, a.Item.Name)).ToList());
    });

    [TestMethod]
    public Task Names_ExistingAccountsAreCalledAsTheyAreShown() => With(async app =>
    {
        var dialog = new App.Columns.AddColumnWindow(new App.Columns.AddColumnModel(app.Services.Accounts, Texts.Get)) { Owner = app.Window, ShowActivated = false };
        dialog.Show();
        var handle = HandleOf(dialog);
        var names = await Task.Run(() =>
        {
            var box = AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "AccountBox"));
            ((ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            return box.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                .Cast<AutomationElement>().Select(i => i.Current.Name).ToArray();
        });
        CollectionAssert.AreEqual(new[] { Surfaces.Account }, names);
        dialog.Close();
    });

    // ---- Buttons inside lists ----

    /// <summary>For every entry of a list its name and the names of the buttons in it, as a screen reader finds them.</summary>
    private static Task<string[]> Buttons(Window window, string list)
    {
        window.UpdateLayout();
        var handle = HandleOf(window);
        return Task.Run(() =>
        {
            var found = AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, list));
            Assert.IsNotNull(found, list);
            return found.FindAll(TreeScope.Children, Automation.ContentViewCondition).Cast<AutomationElement>()
                .Where(e => e.Current.ControlType != ControlType.ScrollBar)
                .Select(e => e.Current.Name + ": " + string.Join(", ", e.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                    .Cast<AutomationElement>().Select(b => b.Current.Name)))
                .ToArray();
        });
    }

    /// <summary>Waits a moment, because the tree follows the windows a little later.</summary>
    private static async Task Expect(string[] expected, Window window, string list, string when)
    {
        string[] seen = [];
        for (var i = 0; i < 20; i++)
        {
            seen = await Buttons(window, list);
            if (seen.SequenceEqual(expected)) return;
            await Task.Delay(100);
        }
        Assert.Fail($"{list} {when}: {string.Join(" | ", seen)}");
    }

    [TestMethod]
    public Task Lists_KeepTheirButtonsWhenWorkspaceOrThemeChange() => With(async app =>
    {
        var manager = WorkspaceManager.Of(app.Services);
        await manager.CreateAsync("第三", app.Window);
        string[] names = [Surfaces.Workspace, Surfaces.OtherWorkspace, "第三"];
        var rail = names.Select(n => $"{n}: {n}").ToArray();
        await Expect(rail, app.Window, "Items", "at first");
        foreach (var number in new[] { 1, 2, 3, 1 })
        {
            await manager.ShowNumberAsync(number, app.Window);
            await Expect(rail, app.Window, "Items", "after switching to " + number);
        }
        manager.Rename(manager.Store.All()[1].Id, "改名");
        rail[1] = "改名: 改名";
        await Expect(rail, app.Window, "Items", "after renaming");

        var favorites = FavoriteService.Of(app.Services);
        favorites.Store.Save(new Uri("https://x.com/sample/1"), Surfaces.Title, null, "");
        app.Window.Favorites.Toggle();
        app.Window.Favorites.Panel.List.SelectedIndex = 0;
        string[] favorite = [$"{Surfaces.Title}: {string.Join(", ", new[] { "Library.Open", "Library.Edit", "Library.Delete" }.Select(Texts.Get))}"];
        await Expect(favorite, app.Window, "List", "at first");

        var settings = OpenSettings(app);
        var accounts = app.Services.Accounts.All()
            .ConvertAll(a => $"{Platform.DisplayNameOf(a.Site)} · {a.Name}: {Texts.Get("Accounts.Clear")}").ToArray();
        Assert.HasCount(3, accounts);
        await Expect(accounts, settings, "Rows", "at first");
        foreach (var theme in new[] { "DarkButton", "LightButton", "DarkButton" })
        {
            await Select(settings, theme);
            await Expect(accounts, settings, "Rows", "after " + theme);
            await Expect(rail, app.Window, "Items", "after " + theme);
            await Expect(favorite, app.Window, "List", "after " + theme);
        }
        app.Services.RaiseAccountsChanged();
        await Expect(accounts, settings, "Rows", "after filling the list again");
        settings.Close();
    });
}
