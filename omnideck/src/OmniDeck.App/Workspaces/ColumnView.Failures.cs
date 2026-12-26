using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OmniDeck.App.Workspaces;

namespace OmniDeck.App.Columns;

/// <summary>A page that stops or cannot be opened shows a message in its own column; the others keep running.</summary>
public partial class ColumnView
{
    /// <summary>Set while the page shown is a message about a failed address or a stopped page.</summary>
    public bool HasFailed => MessageHost.Content is FailureView;

    private void WatchFailures(WebView2 web)
    {
        var core = web.CoreWebView2;
        var isWebAddress = true;
        var onErrorPage = false;

        core.NavigationStarting += (_, e) =>
        {
            isWebAddress = e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            (_navigation, _arrived) = (e.NavigationId, null);
        };
        core.ContentLoading += (_, e) =>
        {
            onErrorPage = e.IsErrorPage;
            if (!onErrorPage) ShowMessage(null);
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId == _navigation) _arrived = Stopwatch.GetTimestamp();
            if (e.IsSuccess) _services.Network().PageLoaded();
            // The message takes the place of the browser's error page. Without one nothing is wrong: a download has begun, or
            // the page was left while it was still arriving. That ends like a lost connection, even after the next page is shown.
            // The error page also tries again by itself; when that fails, it is still on screen.
            if (!onErrorPage) return;
            // Pages sent with an error status, such as 404, are shown like in any browser.
            if (e.IsSuccess || e.HttpStatusCode >= 400 || !isWebAddress) return;
            if (FailureText.For(e.WebErrorStatus) is not { } hint) return;
            _services.Log.Write($"page-load-failed-{e.WebErrorStatus}", Column.Id);
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.Disconnected) _services.Network().PageSawNoNetwork();
            ShowMessage(new FailureView("Failure.CannotOpen", hint, Refresh, OpenExternal));
        };
        core.ProcessFailed += (_, e) =>
        {
            _services.Log.Write($"page-process-failed-{e.ProcessFailedKind}", Column.Id);
            _arrived ??= Stopwatch.GetTimestamp(); // the page will not come any more
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                ShowMessage(new FailureView("Failure.Stopped", "Failure.StoppedHint", Refresh));
            // Losing the whole browser is handled for all columns together, see BrowserRecovery.
        };
        BrowserRecovery.Watch(_services, core.Environment);
        ReportHidden(web);
        _deck.OnPageOpened();
    }

    /// <summary>The browser failed twice in a short time, so this column waits for the user.</summary>
    internal void ShowBrowserFailure() => ShowMessage(new FailureView("Failure.Stopped", "Failure.BrowserHint", Refresh));
}
