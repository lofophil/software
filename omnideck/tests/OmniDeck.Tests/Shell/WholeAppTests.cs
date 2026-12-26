using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OmniDeck.App.Library;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;
using OmniDeck.Core.Workspaces;
using OmniDeck.Tests.Columns;
using LayoutKind = OmniDeck.Core.Workspaces.LayoutKind;

namespace OmniDeck.Tests.Shell;

/// <summary>All modules together: what one does must still be right for the others, also after a restart.</summary>
[TestClass]
public sealed class WholeAppTests
{
    private const string SiteA = "a.omnideck.test";
    private const string SiteB = "b.omnideck.test";

    /// <summary>
    /// Search, pausing and the shortcut wait with timers. A tooltip that opens just when one of them is due must not stop it.
    /// The timer of the tooltip is started here in the same way as WPF does it.
    /// </summary>
    [TestMethod]
    public Task Timers_KeepRunningWhenATooltipOpens() => Ui.Run(async () =>
    {
        var fired = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            fired = true;
        };
        var tooltip = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ToolTipService.GetShowDuration(new Button())) };
        try
        {
            timer.Start();
            Thread.Sleep(150); // the interface is busy for a moment, so the timer is due but has not run yet
            tooltip.Start();
            await Ui.Until(() => fired, "the timer", 3);
        }
        finally
        {
            timer.Stop();
            tooltip.Stop();
        }
    });

    [TestMethod]
    public Task Day_OfUse_IsKeptOverARestart() => Ui.Run(async () =>
    {
        var folder = TestApp.NewFolder();
        TestApp.Seed(folder, (SiteA, "甲", TestApp.A), (SiteA, "乙", TestApp.A), (SiteB, "甲", TestApp.B));
        var app = await TestApp.StartAsync(folder);
        var (manager, favorites) = (WorkspaceManager.Of(app.Services), FavoriteService.Of(app.Services));
        try
        {
            // Two accounts of one site, one of them signed in, and a page of it saved.
            var second = app.Deck.Views[1];
            await app.Login(second, "yi");
            favorites.SavePage(second);
            favorites.Popup.TagsBox.Text = "地图 周末";
            favorites.Popup.IsOpen = false;
            app.Deck.SetWidth(second, 480);
            second.SetZoom(1.2);
            app.Deck.SetLayout(LayoutKind.Grid);

            // The saved page opens in another workspace, still signed in with the account it was saved with.
            var work = await manager.CreateAsync("工作", app.Window);
            var saved = favorites.Search.Find("周末").Single();
            await favorites.OpenAsync(saved, app.Deck);
            var opened = app.Deck.Views.Single();
            await app.Ready(opened);
            Assert.AreEqual("乙", opened.Account.Name);
            Assert.AreEqual("yi|yi|yi", await app.Who(opened));

            Preferences.Of(app.Services).SetTheme(AppTheme.Dark);
            Preferences.Of(app.Services).SetLanguage("en-US");
            Assert.AreEqual("工作 — OmniDeck", app.Window.Title);
            await app.CloseAsync();

            app = await TestApp.StartAsync(folder);
            (manager, favorites) = (WorkspaceManager.Of(app.Services), FavoriteService.Of(app.Services));
            Assert.AreEqual(work, app.Deck.WorkspaceId);
            Assert.AreEqual(("en-US", ThemeMode.Dark), (Texts.Language, Application.Current.ThemeMode));
            Assert.AreEqual("yi|yi|yi", await app.Who(app.Deck.Views.Single()));

            await manager.ShowNumberAsync(1, app.Window);
            foreach (var view in app.Deck.Views) await app.Ready(view);
            Assert.AreEqual(LayoutKind.Grid, app.Deck.Layout);
            Assert.AreEqual((480d, 1.2), (app.Deck.Views[1].Column.Width, app.Deck.Views[1].Column.Zoom));
            Assert.AreEqual("||", await app.Who(app.Deck.Views[0]));

            // Clearing the account signs it out in both workspaces. The favourite and all columns stay.
            var background = manager.Windows[0].Decks.All.Single(d => d.WorkspaceId == work).Views.Single();
            Assert.AreEqual(ClearResult.Cleared, await app.Services.ClearAccountAsync(saved.AccountId!.Value));
            foreach (var view in new[] { app.Deck.Views[1], background })
            {
                await app.Ready(view);
                Assert.AreEqual("||", await app.Who(view));
            }
            Assert.AreEqual("地图 周末", favorites.Store.All().Single().Tags);
            Assert.HasCount(3, app.Deck.Views);
        }
        finally
        {
            await app.CloseAsync();
            Texts.Apply("zh-CN");
            ThemeSwitch.ShowWindows(dark: false);
        }
    });

    // ---- The real OmniDeck.exe, with its data in a folder given from outside ----

    private static Process Start(string dataFolder)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.exe")) { UseShellExecute = false };
        info.Environment[DataPaths.FolderVariable] = dataFolder;
        return Process.Start(info)!;
    }

    /// <summary>A database with one empty workspace, so that no web page is opened.</summary>
    private static string EmptyWorkspace()
    {
        var folder = TestApp.NewFolder();
        using var db = Database.Open(new DataPaths(folder).Database);
        new ColumnStore(db).AddWorkspace("空");
        return folder;
    }

    /// <summary>Texts inside a message box of the process, or null when there is none.</summary>
    private static (IntPtr Handle, string Text)? MessageBoxOf(Process process)
    {
        for (var box = FindWindowEx(0, 0, "#32770", null); box != 0; box = FindWindowEx(0, box, "#32770", null))
        {
            GetWindowThreadProcessId(box, out var owner);
            if (owner != process.Id || !IsWindowVisible(box)) continue;
            var text = new StringBuilder();
            for (var part = FindWindowEx(box, 0, "Static", null); part != 0; part = FindWindowEx(box, part, "Static", null))
            {
                var buffer = new char[2000];
                text.Append(buffer, 0, GetWindowText(part, buffer, buffer.Length));
            }
            if (text.Length > 0) return (box, text.ToString());
        }
        return null;
    }

    private static async Task<string> AnswerMessageBox(Process process)
    {
        (IntPtr Handle, string Text)? box = null;
        await Ui.Until(() => (box = MessageBoxOf(process)) is not null || process.HasExited, "message", 20);
        Assert.IsNotNull(box, "the program ended without a message");
        PostMessage(box.Value.Handle, 0x0010 /* WM_CLOSE */, 0, 0);
        return box.Value.Text;
    }

    [TestMethod]
    public async Task Exe_UsesTheGivenFolderAndClosesWithCodeZero()
    {
        var folder = EmptyWorkspace();
        using var process = Start(folder);
        try
        {
            await Ui.Until(() => { process.Refresh(); return process.MainWindowTitle == "空 — OmniDeck"; }, "window", 20);
            Assert.IsTrue(File.Exists(new DataPaths(folder).Database + "-wal"), "the database in the given folder is in use");
            Assert.IsTrue(process.CloseMainWindow());
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    /// <summary>The way to start the program with test pages by hand, see tests/README.md.</summary>
    [TestMethod]
    public async Task TestHost_Open_IsTheUsualProgramWithTestPages()
    {
        var folder = TestApp.NewFolder();
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "OmniDeck.Tests.exe")) { UseShellExecute = false };
        foreach (var arg in new[] { "--host", folder, "open" }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        try
        {
            await Ui.Until(() => { process.Refresh(); return process.MainWindowTitle.EndsWith("OmniDeck"); }, "window", 20);
            await Task.Delay(4000);
            process.CloseMainWindow();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
        using var db = Database.Open(new DataPaths(folder).Database);
        var columns = new ColumnStore(db).Columns(1);
        CollectionAssert.AreEqual(new[] { TestApp.A, TestApp.B }, columns.Select(c => c.HomeUrl).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Exe_DamagedOrMissingDatabase_SaysSoAndGoesOnWithTheBackup(bool missing)
    {
        var folder = EmptyWorkspace();
        var file = new DataPaths(folder).Database;
        using (var db = Database.Open(file)) db.BackUp();
        if (missing) File.Delete(file);
        else File.WriteAllText(file, new string('x', 5000));
        File.Delete(file + "-wal");
        File.Delete(file + "-shm");

        using var process = Start(folder);
        try
        {
            Assert.AreEqual("数据库损坏或丢失，已恢复最近的备份。损坏的文件不会删除，改名保留在数据文件夹中。", await AnswerMessageBox(process));
            await Ui.Until(() => { process.Refresh(); return process.MainWindowTitle == "空 — OmniDeck"; }, "window", 20);
            // The window is already there behind the message and cannot be used until the message has gone.
            await Ui.Until(() => MessageBoxOf(process) is null && process.CloseMainWindow(), "usable window", 10);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
        Assert.HasCount(missing ? 0 : 1, Directory.GetFiles(folder, "omnideck.db.damaged-*"));
    }

    [TestMethod]
    public async Task Exe_UnusableDataFolder_ExplainsAndStops()
    {
        var file = Path.Combine(TestApp.NewFolder(), "file");
        File.WriteAllText(file, "");
        using var process = Start(Path.Combine(file, "data")); // cannot be created below a file
        try
        {
            StringAssert.StartsWith(await AnswerMessageBox(process), "无法使用数据文件夹");
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string type, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, char[] text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, uint message, nint w, nint l);
}
