using System.Windows;
using System.Windows.Input;
using OmniDeck.Core.Workspaces;

namespace OmniDeck.App.Columns;

/// <summary>Dragging the lines inside the "main" and "grid" layouts.</summary>
public partial class DeckView
{
    private SplitLine _line;
    private DeckSplit _splitBefore = DeckSplit.Even;
    private DeckSlot[] _slotsBefore = [];

    public DeckSplit Split { get; private set; } = DeckSplit.Even;

    public void SetSplit(DeckSplit split, bool save = true)
    {
        Split = split;
        if (save) _services.Columns.SaveSplit(WorkspaceId, split.Rows, split.Columns);
        Relayout();
    }

    private Cursor? CursorAt(Point at) => DeckSplit.LineAt(Layout, _slots, at.X, at.Y) switch
    {
        SplitLine.Rows => Cursors.SizeNS,
        SplitLine.Grid => Cursors.SizeWE,
        _ => Cells.ResizeAt(_slots, at.X) >= 0 ? Cursors.SizeWE : null,
    };

    /// <returns>False when there is no line at this point.</returns>
    private bool BeginLine(Point at, MouseButtonEventArgs e)
    {
        var line = DeckSplit.LineAt(Layout, _slots, at.X, at.Y);
        if (line == SplitLine.None) return false;
        (_line, _splitBefore, _slotsBefore) = (line, Split, _slots);
        BeginGesture(Gesture.MovingLine, _views[Array.FindIndex(_slots, s => s.Visible)], e);
        return true;
    }

    private void MoveLine(Point at) => SetSplit(
        _splitBefore.Drag(_line, _slotsBefore, Strip.ActualHeight, at.X - _gestureStart.X, at.Y - _gestureStart.Y), save: false);

    private void EndLine(bool apply) => SetSplit(apply ? Split : _splitBefore);
}
