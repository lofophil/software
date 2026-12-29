using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Columns;
using OmniDeck.App.Shell;
using OmniDeck.App.Themes;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Data;

namespace OmniDeck.Tests.Columns;

/// <summary>Records instead of opening a browser or touching the clipboard.</summary>
internal sealed class FakeSystem : SystemActions
{
    public List<string> Opened { get; } = [];
    public List<string> Copied { get; } = [];
    public override bool OpenExternal(string url) { Opened.Add(url); return true; }
    public override void CopyText(string text) => Copied.Add(text);

    /// <summary>What the user has copied in another program, and how often the app looked.</summary>
    public string? Clipboard { get; set; }
    public int ClipboardReads { get; private set; }
    public override Task<string?> ReadTextAsync()
    {
        ClipboardReads++;
        return Task.FromResult(Clipboard);
    }
}

/// <summary>One UI thread with one WPF Application for the whole test process.</summary>
internal static class Ui
{
    private static readonly Lazy<Dispatcher> Thread = new(Start);

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                var app = new OmniDeck.App.Shell.App();
                app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                ThemeSwitch.ShowWindows(dark: false);
                Texts.Apply("zh-CN");
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception e)
            {
                ready.TrySetException(e);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    public static Task Run(Func<Task> work, TimeSpan? limit = null) =>
        Thread.Value.InvokeAsync(work).Task.Unwrap().WaitAsync(limit ?? TimeSpan.FromSeconds(120));

    public static async Task Until(Func<bool> done, string what, double seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for: " + what);
            await Task.Delay(30);
        }
    }

    public static async Task Until(Func<Task<bool>> done, string what, double seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for: " + what);
            await Task.Delay(50);
        }
    }

    public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }

    /// <summary>Everything a click does; raising only the Click event would not select a radio button or turn a switch.</summary>
    public static void Click(ButtonBase button)
    {
        Assert.IsTrue(button.IsEnabled, $"Button {button.Name} is disabled");
        if (button is ToggleButton) ClickMethod.Invoke(button, null);
        else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }

    private static readonly System.Reflection.MethodInfo ClickMethod =
        typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    public static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
}

/// <summary>
/// The real app on a temporary data folder. Every https://*.omnideck.test address is served from the
/// local "site" folder, so no test needs the internet or an account.
/// </summary>
internal sealed class TestApp
{
    public const string A = "https://a.omnideck.test/index.html";
    public const string B = "https://b.omnideck.test/index.html";
    private static readonly string Site = Path.Combine(AppContext.BaseDirectory, "Columns", "site");
    private uint _browserProcess;

    private TestApp(AppServices services, MainWindow window)
    {
        Services = services;
        Window = window;
    }

    public AppServices Services { get; }
    public MainWindow Window { get; }
    public DeckView Deck => Window.Deck;
    public FakeSystem System => (FakeSystem)Services.System;

    private static readonly List<string> Folders = [];

    public static string NewFolder()
    {
        var folder = Directory.CreateTempSubdirectory("omnideck-").FullName;
        lock (Folders) Folders.Add(folder);
        return folder;
    }

    /// <summary>Runs last, because helper processes of the browser keep files open for some seconds.</summary>
    public static void DeleteFolders()
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        foreach (var folder in Folders)
            while (Directory.Exists(folder))
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        Console.Error.WriteLine($"Test folder left behind: {Path.GetFileName(folder)}");
                        break;
                    }
                    Thread.Sleep(250);
                }
            }
    }

    /// <summary>Writes a workspace with the given columns before the first start.</summary>
    public static void Seed(string folder, params (string Site, string Account, string Url)[] columns)
    {
        using var services = new AppServices(new DataPaths(folder));
        var workspace = services.Columns.AddWorkspace("测试");
        foreach (var (site, name, url) in columns)
        {
            var account = services.Accounts.ForSite(site).Find(a => a.Name == name) ?? services.Accounts.Create(site, name);
            services.Columns.Add(workspace, account.Id, url);
        }
    }

    /// <summary>Serves https://a.omnideck.test to https://f.omnideck.test from a local folder. https://missing.omnideck.test always answers with 404.</summary>
    public static void ServePages(AppServices services, string? site = null) => services.Web.PageCreated += core =>
    {
        foreach (var host in "abcdef")
            core.SetVirtualHostNameToFolderMapping($"{host}.omnideck.test", site ?? Site, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter("https://missing.omnideck.test/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = core.Environment.CreateWebResourceResponse(
            new MemoryStream("<!doctype html><meta charset=utf-8><title>没有这一页</title><p id=own>这是网站自己的 404 页"u8.ToArray()),
            404, "Not Found", "Content-Type: text/html; charset=utf-8");
    };

    public static async Task<TestApp> StartAsync(string folder, Action<AppServices>? prepare = null, bool activate = false)
    {
        var services = new AppServices(new DataPaths(folder)) { System = new FakeSystem() };
        ServePages(services);
        // No test may reach the real Sogou by accident. Those about its articles ask for it, see Assistant/ArticleSearchTests.cs.
        if (services.Db.GetSetting("ask_articles") is null) services.Db.SetSetting("ask_articles", "0");
        prepare?.Invoke(services);
        var window = Program.CreateMainWindow(services);
        window.ShowActivated = activate;
        window.Show();
        var app = new TestApp(services, window);
        await window.LoadAsync();
        foreach (var view in app.Deck.Views) await app.Ready(view);
        app._browserProcess = app.Deck.Views.FirstOrDefault(v => v.Web is not null)?.Web!.CoreWebView2.BrowserProcessId ?? 0;
        return app;
    }

    /// <summary>Waits until the column shows a test page that has finished its script.</summary>
    public async Task Ready(ColumnView view)
    {
        await Ui.Until(() => view.Web?.CoreWebView2 is not null, "page of column " + view.Column.Id);
        await Ui.Until(async () => await Js(view, "document.readyState==='complete' && (typeof who==='string' || !window.show)") == "true",
            "test page of column " + view.Column.Id);
    }

    public Task<string> Js(ColumnView view, string script) => view.Web!.CoreWebView2.ExecuteScriptAsync(script);

    /// <summary>Runs a script as if the user had just clicked, and waits for its promise.</summary>
    public static async Task Gesture(CoreWebView2 core, string script) => await core.CallDevToolsProtocolMethodAsync(
        "Runtime.evaluate", JsonSerializer.Serialize(new { expression = script, userGesture = true, awaitPromise = true }));

    public Task Login(ColumnView view, string name) => Gesture(view.Web!.CoreWebView2, $"login('{name}')");

    /// <summary>Cookie, localStorage and IndexedDB, for example "甲|甲|甲". Read again after a reload.</summary>
    public async Task<string> Who(ColumnView view)
    {
        await Gesture(view.Web!.CoreWebView2, "show()");
        return JsonSerializer.Deserialize<string>(await Js(view, "who"))!;
    }

    public async Task<int> Loads(ColumnView view) => int.Parse(JsonSerializer.Deserialize<string>(await Js(view, "sessionStorage.loads"))!);

    /// <summary>Closes the window like the user does and waits for the browser to finish writing.</summary>
    public async Task CloseAsync()
    {
        Window.Close();
        // A window waits for pages that are still being created. With the tray setting on it is only hidden.
        await Ui.Until(() => WorkspaceManager.Of(Services).Windows.All(w => !w.IsVisible), "closed windows");
        Services.Dispose();
        if (_browserProcess != 0) await Ui.Until(() => !IsRunning((int)_browserProcess), "browser exit", 20);
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = global::System.Diagnostics.Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
