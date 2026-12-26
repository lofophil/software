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
        var isDownload = false;

        core.NavigationStarting += (_, e) =>
        {
            isWebAddress = e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            isDownload = false;
        };
        core.DownloadStarting += (_, _) => isDownload = true;
        core.ContentLoading += (_, e) =>
        {
            if (!e.IsErrorPage) ShowMessage(null);
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess) _services.Network().PageLoaded();
            // Pages sent with an error status, such as 404, are shown like in any browser.
            if (e.IsSuccess || e.HttpStatusCode >= 400 || !isWebAddress || isDownload) return;
            if (FailureText.For(e.WebErrorStatus) is not { } hint) return;
            _services.Log.Write($"page-load-failed-{e.WebErrorStatus}", Column.Id);
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.Disconnected) _services.Network().PageSawNoNetwork();
            ShowMessage(new FailureView("Failure.CannotOpen", hint, Refresh, OpenExternal));
        };
        core.ProcessFailed += (_, e) =>
        {
            _services.Log.Write($"page-process-failed-{e.ProcessFailedKind}", Column.Id);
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
