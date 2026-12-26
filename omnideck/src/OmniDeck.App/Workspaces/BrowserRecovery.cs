using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using OmniDeck.App.Shell;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Workspaces;

/// <summary>
/// All pages share one browser process. When it fails, every page is dead: visible workspaces are opened again
/// once, the others when they are next shown. A second failure within a minute leaves the decision to the user.
/// </summary>
internal sealed class BrowserRecovery
{
    private static readonly ConditionalWeakTable<AppServices, BrowserRecovery> All = [];
    private readonly AppServices _services;
    private readonly RestartLimiter _limiter = new();
    private CoreWebView2Environment? _watched;

    private BrowserRecovery(AppServices services) => _services = services;

    public static void Watch(AppServices services, CoreWebView2Environment environment) =>
        All.GetValue(services, s => new BrowserRecovery(s)).Watch(environment);

    private void Watch(CoreWebView2Environment environment)
    {
        // Pages may hand out different objects for one environment. Only the newest one counts, so one failure is handled once.
        if (_watched == environment) return;
        _watched = environment;
        environment.BrowserProcessExited += (_, e) =>
        {
            if (environment != _watched || e.BrowserProcessExitKind != CoreWebView2BrowserProcessExitKind.Failed) return;
            _watched = null;
            // Leave the browser's event before its controls are thrown away.
            Application.Current.Dispatcher.InvokeAsync(RecoverAsync);
        };
    }

    private async Task RecoverAsync()
    {
        var restart = _limiter.ShouldRestart();
        _services.Log.Write(restart ? "browser-failed-restarting" : "browser-failed-again");
        try
        {
            foreach (var popup in _services.Popups.ToList()) await popup.ReleaseAsync();
            foreach (var deck in _services.Decks.ToList())
            {
                await Task.WhenAll(deck.Views.ToList().Select(v => v.ReleaseAsync()));
                if (!restart)
                {
                    foreach (var view in deck.Views) view.ShowBrowserFailure();
                    continue;
                }
                foreach (var view in deck.Views) view.ShowMessage(null);
                if (!deck.InBackground) _ = deck.OpenMissingAsync();
            }
        }
        catch (Exception e)
        {
            _services.Log.Write("browser-recovery-failed", error: e);
            foreach (var view in _services.Decks.SelectMany(d => d.Views).Where(v => v.Web is null)) view.ShowBrowserFailure();
        }
    }
}
