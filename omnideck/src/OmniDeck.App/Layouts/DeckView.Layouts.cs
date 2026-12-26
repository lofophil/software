using OmniDeck.Core.Data;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Columns;

/// <summary>The three layouts. Columns never leave their panel, so changing the layout does not reload a page.</summary>
public partial class DeckView
{
    public LayoutKind Layout { get; private set; }

    /// <summary>Share of the first column in the "main" layout.</summary>
    public double MainRatio { get; private set; } = 0.45;

    public event Action? LayoutChanged;

    private DeckLayout Cells => new(Layout, _views.ConvertAll(v => v.Column.Width), MainRatio, Strip.ActualWidth, Strip.ActualHeight);

    private void RestoreLayout(Workspace saved)
    {
        Layout = WorkspaceStore.ParseLayout(saved.Layout);
        MainRatio = WorkspaceStore.ClampRatio(saved.MainRatio);
        LayoutChanged?.Invoke();
    }

    /// <summary>Changes the layout and keeps the current column in view.</summary>
    public void SetLayout(LayoutKind layout)
    {
        if (layout == Layout) return;
        EndGesture(apply: false);
        Layout = layout;
        SaveLayout();
        // The scroll position counts different things in each layout.
        ScrollIndex = Current is null ? 0 : Math.Min(Cells.ScrollToShow(0, _views.IndexOf(Current)), Cells.MaxScroll());
        if (Maximized is not null) SetMaximized(null);
        else Relayout();
        SaveView();
        LayoutChanged?.Invoke();
    }

    public void SetMainRatio(double ratio, bool save = true)
    {
        MainRatio = WorkspaceStore.ClampRatio(ratio);
        if (save) SaveLayout();
        Relayout();
    }

    private void SaveLayout() => new WorkspaceStore(_services.Db).SaveLayout(WorkspaceId, Layout, MainRatio);
}
