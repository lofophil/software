using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace OmniDeck.App.Columns;

/// <summary>What happens to a workspace nobody sees: it becomes silent at once and is paused after a few seconds.</summary>
public partial class DeckView
{
    /// <summary>Time in the background before pages are paused. Tests shorten both.</summary>
    internal static TimeSpan PauseDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A page may refuse to pause, for example while it plays sound. It is asked again after this time.</summary>
    internal static TimeSpan PauseRetry { get; set; } = TimeSpan.FromSeconds(30);

    private DispatcherTimer? _pause;
    private Task? _loading;
    private bool _active = true;

    /// <summary>True for the deck used last. There is only one, however many windows are open.</summary>
    public bool IsActive
    {
        get => _active;
        internal set
        {
            if (_active == value) return;
            _active = value;
            ApplySound();
        }
    }

    /// <summary>True while the workspace is switched away, or its window is minimised or hidden.</summary>
    public bool InBackground { get; private set; }

    /// <summary>Whether the current column is heard. In any other deck it is as silent as the columns beside it.</summary>
    internal bool PlaysSound => IsActive && !InBackground;

    private void ApplySound()
    {
        foreach (var view in _views) view.IsCurrent = view == Current; // the setter applies the sound again
    }

    /// <summary>The user worked in this deck, by mouse, keyboard or inside a page.</summary>
    internal event Action<DeckView>? Used;

    internal void RaiseUsed() => Used?.Invoke(this);

    /// <summary>Opens the pages the first time. Later it only opens pages that are missing.</summary>
    internal Task EnsureLoadedAsync() => _loading is null ? _loading = LoadAsync() : OpenMissingAsync();

    /// <summary>The assistant works with a page of this deck, see ColumnView.InUse.cs.</summary>
    internal bool IsInUse => _views.Exists(v => v.IsInUse);

    /// <summary>Raised when the assistant begins or ends its work with a page.</summary>
    internal event Action<DeckView>? UseChanged;

    internal void OnUseChanged()
    {
        UseChanged?.Invoke(this);
        Relayout();
        if (InBackground) RestartPause();
    }

    internal void SetBackground(bool background)
    {
        if (InBackground == background) return;
        InBackground = background;
        ApplySound();
        if (background)
        {
            RestartPause();
            return;
        }
        _pause?.Stop();
        foreach (var view in _views) view.Wake();
    }

    private void RestartPause()
    {
        if (_pause is null)
        {
            _pause = new DispatcherTimer();
            _pause.Tick += async (_, _) => await PauseAsync();
        }
        _pause.Stop();
        _pause.Interval = PauseDelay;
        _pause.Start();
    }

    private async Task PauseAsync()
    {
        _pause!.Stop();
        var paused = await Task.WhenAll(_views.Where(v => !v.Column.KeepAlive).Select(v => v.TryPauseAsync()));
        if (!InBackground || paused.All(done => done)) return;
        _pause.Interval = PauseRetry;
        _pause.Start();
    }

    /// <summary>Called for every page that comes into being, also after a reload or a cleared account.</summary>
    internal void OnPageOpened()
    {
        if (InBackground) RestartPause();
    }

    /// <summary>Ends all timers of this deck. Its pages are closed by the caller.</summary>
    internal void StopBackgroundWork()
    {
        InBackground = false;
        _pause?.Stop();
    }

    /// <summary>Opens every page that is not open, for example after the browser itself had failed in the background.</summary>
    internal Task OpenMissingAsync() => Task.WhenAll(_views.Where(v => v.NeedsPage).Select(v => v.OpenAsync()));
}

public partial class ColumnView
{
    public void SetKeepAlive(bool keepAlive) => Save(Column with { KeepAlive = keepAlive });

    /// <summary>The page was suspended by the browser.</summary>
    public bool IsPaused => Web?.CoreWebView2 is { } core && core.IsSuspended;

    /// <summary>Completes when the page exists or has failed.</summary>
    internal Task EnsureOpenAsync() => NeedsPage ? OpenAsync() : _opening;

    internal bool NeedsPage => Web is null && _opening.IsCompleted && !_closed && MessageHost.Content is null;

    internal MenuItem KeepAliveEntry()
    {
        var entry = MenuEntry("Column.KeepAlive", Column.KeepAlive ? "Icon.Check" : "Icon.KeepAlive", () => SetKeepAlive(!Column.KeepAlive));
        entry.IsChecked = Column.KeepAlive;
        return entry;
    }

    /// <summary>The browser only suspends a page that is hidden, so the page is hidden first.</summary>
    internal async Task<bool> TryPauseAsync()
    {
        if (IsInUse) return false;
        if (Web is not { } web) return _opening.IsCompleted;
        try
        {
            if (web.CoreWebView2 is not { } core) return true;
            if (core.IsSuspended) return true;
            web.Visibility = Visibility.Hidden;
            return await core.TrySuspendAsync();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // The page failed or was closed meanwhile; its own error handling takes over.
            _services.Log.Write("page-pause-failed", Column.Id, e);
            return true;
        }
    }

    /// <summary>
    /// The control tells the browser about its visibility only when that changes. A page created out of sight,
    /// beyond the edge or in a background workspace, would count as visible and could never be paused.
    /// Showing and hiding it within one call, before anything is drawn, makes the control report it.
    /// </summary>
    private static void ReportHidden(UIElement page)
    {
        if (page.IsVisible) return;
        var hidden = new List<UIElement>();
        for (DependencyObject? e = page; e is not null and not Window; e = VisualTreeHelper.GetParent(e))
            if (e is UIElement { Visibility: not Visibility.Visible } element) hidden.Add(element);
        var before = hidden.ConvertAll(e => e.Visibility);
        foreach (var element in hidden) element.Visibility = Visibility.Visible;
        for (var i = 0; i < hidden.Count; i++) hidden[i].Visibility = before[i];
    }

    /// <summary>Showing a suspended page makes the browser resume it.</summary>
    internal void Wake()
    {
        if (Web is { } web) web.Visibility = Visibility.Visible;
    }
}
