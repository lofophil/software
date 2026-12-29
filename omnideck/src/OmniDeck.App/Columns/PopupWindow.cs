using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Columns;

/// <summary>A window opened by a page, usually to sign in. It shares the login data of the column that opened it.</summary>
public sealed class PopupWindow : Window
{
    /// <summary>An empty page reports nothing, so waiting for the hand-over has to end by itself.</summary>
    private static readonly TimeSpan HandOverLimit = TimeSpan.FromSeconds(2);
    private readonly AppServices _services;
    private readonly ColumnView _column;
    private readonly string _profile;
    private Task _opening = Task.CompletedTask;
    private bool _closeAsked;
    private bool _closed;

    private PopupWindow(AppServices services, ColumnView column, CoreWebView2WindowFeatures features)
    {
        _services = services;
        _column = column;
        _profile = column.Account.Profile;
        AccountId = column.Account.Id;

        Owner = GetWindow(column);
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        Width = Math.Clamp(features.HasSize ? features.Width + 16.0 : 520, 360, Math.Max(360, area.Width));
        Height = Math.Clamp(features.HasSize ? features.Height + 40.0 : 640, 320, Math.Max(320, area.Height));
        Title = column.DisplayTitle;
        Content = new Grid();

        Closing += (_, _) => _closeAsked = true;
        _ = new ClosingGuard(this, () => [Creating]);
        services.Popups.Add(this);
        Closed += (_, _) =>
        {
            _closed = true;
            services.Popups.Remove(this);
            Web?.Dispose();
        };
    }

    public long AccountId { get; }
    public long ColumnId => _column.Column.Id;
    public WebView2? Web { get; private set; }

    /// <summary>
    /// Not completed while the browser creates the page and takes it over, see <see cref="ClosingGuard"/>.
    /// If the page went away during that, the page that opened it would wait for its new window for good.
    /// </summary>
    internal Task Creating { get; private set; } = Task.CompletedTask;

    /// <summary>Handles a page's request for a new window according to <see cref="NewWindowRule"/>.</summary>
    public static async void Handle(AppServices services, ColumnView column, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true; // never let the browser open a window of its own
        if (services.IsClearing(column.Account.Id)) return; // this page is about to be closed
        var features = e.WindowFeatures;
        var open = services.Popups.Count(p => p.ColumnId == column.Column.Id);
        try
        {
            switch (NewWindowRule.Decide(e.Uri, features.HasSize || features.HasPosition, e.IsUserInitiated, open, column.Account.Site))
            {
                case NewWindowAction.Column:
                    column.OpenBeside(NewWindowRule.Secure(e.Uri));
                    break;
                case NewWindowAction.Here:
                    column.Visit(NewWindowRule.Secure(e.Uri).AbsoluteUri);
                    break;
                case NewWindowAction.External:
                    services.System.OpenExternal(e.Uri);
                    break;
                case NewWindowAction.Popup:
                    using (e.GetDeferral())
                    {
                        var popup = new PopupWindow(services, column, features);
                        popup.Show();
                        popup._opening = popup.OpenAsync(e);
                        await popup._opening;
                    }
                    break;
            }
        }
        catch (Exception error)
        {
            services.Log.Write("new-window-failed", column.Column.Id, error);
        }
    }

    private async Task OpenAsync(CoreWebView2NewWindowRequestedEventArgs e)
    {
        try
        {
            var creating = _services.Web.CreateAsync(_profile, view => ((Grid)Content).Children.Add(view));
            Creating = creating;
            var web = await creating;
            if (_closed)
            {
                await _services.Web.CloseAsync(web);
                return;
            }
            Web = web;
            if (_closeAsked) return; // the page that asked gets no window, and this one closes now
            // The address matters here: this is where a password gets typed.
            web.CoreWebView2.SourceChanged += (_, _) => Title = HostOf(web.CoreWebView2.Source) ?? _column.DisplayTitle;
            web.CoreWebView2.WindowCloseRequested += (_, _) => Close();
            web.CoreWebView2.NewWindowRequested += (_, inner) => Handle(_services, _column, inner);
            Creating = HandOverAsync(web.CoreWebView2);
            e.NewWindow = web.CoreWebView2;
        }
        catch (Exception error)
        {
            _services.Log.Write("popup-open-failed", ColumnId, error);
            if (!_closed) Close();
        }
    }

    private static async Task HandOverAsync(CoreWebView2 core)
    {
        var started = new TaskCompletionSource();
        core.NavigationStarting += (_, _) => started.TrySetResult();
        await Task.WhenAny(started.Task, Task.Delay(HandOverLimit));
    }

    /// <summary>Closes the window once its page exists, so that no late page can recreate a deleted profile.</summary>
    public async Task ReleaseAsync()
    {
        await _opening;
        await Creating;
        if (!_closed) Close();
    }

    private static string? HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? $"{uri.Scheme}://{uri.IdnHost}" : null;
}
