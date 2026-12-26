using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

namespace OmniDeck.App.Columns;

/// <summary>
/// Creates web pages. The whole app shares one browser environment; each account has its own profile,
/// so cookies, cache and site storage of different accounts never mix.
/// </summary>
public sealed class WebViewHost(string userDataFolder, AppLog log) : IProfileEraser
{
    private static readonly IntPtr MessageOnlyParent = new(-3); // HWND_MESSAGE
    private static readonly TimeSpan EraseTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Measured: 1.5 seconds were always enough, also under load.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);
    private readonly ConditionalWeakTable<WebView2, StrongBox<long>> _created = [];
    private Task<CoreWebView2Environment>? _environment;

    /// <summary>Language of the browser's own menus. Takes effect before the first page is created.</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>Given to every new page. Open pages are changed by Themes/ThemeSwitch.</summary>
    public CoreWebView2PreferredColorScheme ColorScheme { get; set; } = CoreWebView2PreferredColorScheme.Light;

    /// <summary>Tests use this to map their local pages. The app itself never subscribes.</summary>
    internal event Action<CoreWebView2>? PageCreated;

    /// <summary>Replaced by a test to act like a computer without the runtime.</summary>
    internal Func<string?> FindRuntime { get; set; } = () => CoreWebView2Environment.GetAvailableBrowserVersionString();

    public bool IsRuntimeInstalled()
    {
        try
        {
            return !string.IsNullOrEmpty(FindRuntime());
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return false;
        }
    }

    public Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (_environment is null || _environment.IsFaulted) _environment = CreateEnvironmentAsync();
        return _environment;
    }

    private Task<CoreWebView2Environment> CreateEnvironmentAsync() =>
        CoreWebView2Environment.CreateAsync(null, userDataFolder, new CoreWebView2EnvironmentOptions
        {
            Language = Language,
            IsCustomCrashReportingEnabled = true, // crash dumps stay on this computer
        });

    /// <param name="attach">Must put the control into a shown window; the browser needs its handle to start.</param>
    public async Task<WebView2> CreateAsync(string profile, Action<WebView2> attach)
    {
        var environment = await EnvironmentAsync();
        var view = new WebView2();
        try
        {
            attach(view);
            await view.EnsureCoreWebView2Async(environment, Options(environment, profile));
            Configure(view.CoreWebView2);
            _created.Add(view, new StrongBox<long>(Stopwatch.GetTimestamp()));
            return view;
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Closes a page. The browser needs a moment to set up the profile of a new page. When the page is closed before
    /// that, files of the profile stay open until the browser exits, and clearing the account could not finish.
    /// So a very new page is silenced and hidden at once, but closed a little later.
    /// </summary>
    public async Task CloseAsync(WebView2 view)
    {
        try
        {
            if (_created.TryGetValue(view, out var created) && SettleTime - Stopwatch.GetElapsedTime(created.Value) is var rest && rest > TimeSpan.Zero)
            {
                view.CoreWebView2.IsMuted = true;
                view.CoreWebView2.Stop();
                view.Visibility = Visibility.Hidden;
                await Task.Delay(rest);
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            log.Write("page-close-without-browser", error: e); // the browser has failed, so there is nothing to wait for
        }
        finally
        {
            view.Dispose();
        }
    }

    private static CoreWebView2ControllerOptions Options(CoreWebView2Environment environment, string profile)
    {
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.ProfileName = profile;
        return options;
    }

    private void Configure(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsReputationCheckingRequired = true; // decision D2, option A: keep SmartScreen
        // Pages get no channel into the app.
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        core.Profile.PreferredColorScheme = ColorScheme;
        PageCreated?.Invoke(core);
    }

    /// <summary>
    /// Deletes a profile through an invisible page, whether or not the account was open.
    /// Returns when its folder is gone or after a timeout; the caller checks which.
    /// </summary>
    public async Task EraseAsync(string profile)
    {
        var environment = await EnvironmentAsync();
        var controller = await environment.CreateCoreWebView2ControllerAsync(MessageOnlyParent, Options(environment, profile));
        // This page may have started the browser, namely when no other account has a page open. Then its profile is as new
        // as that of a page just opened, and deleting it at once would leave files that stay open, see CloseAsync.
        await Task.Delay(SettleTime);
        controller.CoreWebView2.Profile.Delete();

        var folder = Path.Combine(userDataFolder, "EBWebView", "WV2Profile_" + profile);
        var deadline = DateTime.UtcNow + EraseTimeout;
        while (Directory.Exists(folder) && DateTime.UtcNow < deadline) await Task.Delay(50);

        try
        {
            controller.Close();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            log.Write("erase-page-already-closed", error: e); // deleting the profile closes its pages
        }
    }
}
