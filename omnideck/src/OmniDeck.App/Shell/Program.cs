using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using OmniDeck.App.Settings;
using OmniDeck.App.Workspaces;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Shell;

public static class Program
{
    [STAThread]
    public static int Main() =>
        Run(DataPaths.Resolve(AppContext.BaseDirectory, chosen: Environment.GetEnvironmentVariable(DataPaths.FolderVariable)));

    /// <param name="prepare">The test program uses this to serve its local pages. The app itself passes nothing.</param>
    internal static int Run(DataPaths paths, Action<AppServices>? prepare = null)
    {
        using var instance = SingleInstance.TryAcquire(paths.Root);
        if (instance is null) return 0; // the running copy has been asked to come forward
        using var running = InstalledCopy.MarkRunning(paths);

        var app = new App();
        app.InitializeComponent();
        app.Prepare(new AppLog(paths.Logs));
        app.Startup += async (_, _) => await StartAsync(app, paths, instance, prepare);
        return app.Run();
    }

    private static async Task StartAsync(App app, DataPaths paths, SingleInstance instance, Action<AppServices>? prepare)
    {
        AppServices services;
        try
        {
            paths.EnsureWritable();
            services = new AppServices(paths);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or DatabaseTooNewException)
        {
            new AppLog(paths.Logs).Write("startup-data-unavailable", error: e);
            var key = e is DatabaseTooNewException ? "Start.DataTooNew" : "Start.DataUnavailable";
            MessageBox.Show(Texts.Format(key, paths.Root), "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Error);
            app.Shutdown(1);
            return;
        }

        app.Exit += (_, _) => services.Dispose();
        prepare?.Invoke(services);
        var window = CreateMainWindow(services);
        app.MainWindow = window;
        var workspaces = WorkspaceManager.Of(services);
        instance.ActivationRequested += () => app.Dispatcher.InvokeAsync(Tray.Of(services).OpenAsync);
        window.Show();

        if (services.Db.OpenResult != DatabaseOpenResult.Normal)
        {
            var key = services.Db.OpenResult == DatabaseOpenResult.RestoredFromBackup ? "Start.Restored" : "Start.Recreated";
            MessageBox.Show(window, Texts.Get(key), "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        await Task.WhenAll(window.LoadAsync(), workspaces.OpenOtherWindowsAsync());
    }

    /// <summary>Everything between an open database and a window. Tests start the app through this too.</summary>
    internal static MainWindow CreateMainWindow(AppServices services)
    {
        Preferences.Of(services).ApplyAtStart();
        services.AccountCleaner.PurgePending();
        SiteUpgrade.Apply(services.Db, services.Log);
        FirstRun.EnsureDefaults(services.Db, Texts.Get("Default.Workspace"), Texts.Get("Default.Account"));
        return WorkspaceManager.Of(services).CreateFirstWindow();
    }
}
