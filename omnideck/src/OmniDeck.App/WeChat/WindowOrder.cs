namespace OmniDeck.App.WeChat;

internal enum WindowKind
{
    Docked,

    /// <summary>The main window of OmniDeck that has the docked window.</summary>
    Own,

    /// <summary>A dialog of that main window.</summary>
    Dialog,
    Other,
}

/// <param name="Window">What moves.</param>
/// <param name="Behind">It goes right behind this one, or in front of all ordinary windows when this is zero.</param>
internal readonly record struct OrderStep(IntPtr Window, IntPtr Behind);

/// <summary>
/// Decides how the windows are put in order. From the front: dialogs of OmniDeck, the docked window, OmniDeck. All of them come forward
/// together, but only when one of them is what the user works with; otherwise they only stay together, behind whatever is in front.
/// The decision is apart from the windows themselves, so that a test can try every order there is.
/// </summary>
internal static class WindowOrder
{
    /// <summary>Whether anything has to be done, and whether that is only because another program lies in front.</summary>
    /// <param name="order">From the front to the back. The docked window is missing while it is in front of everything.</param>
    /// <param name="front">What the user works with. A dialog counts as OmniDeck.</param>
    public static (bool IsTogether, bool IsBehind) Look(IReadOnlyList<(IntPtr Window, WindowKind Kind)> order, WindowKind front)
    {
        var (docked, own, other) = (Find(order, WindowKind.Docked), Find(order, WindowKind.Own), Find(order, WindowKind.Other));
        var lastDialog = -1;
        for (var i = 0; i < order.Count; i++)
            if (order[i].Kind == WindowKind.Dialog) lastDialog = i;
        var isTogether = docked >= 0 && own == docked + 1 && lastDialog < docked;
        // Another program can only be in front of what the user works with if it does not play by the rules, or for a moment.
        return (isTogether, front == WindowKind.Own && other >= 0 && other < Math.Max(docked, own));
    }

    /// <summary>What to do next. Windows needs some time for it; then the order is looked at again.</summary>
    public static IReadOnlyList<OrderStep> Next(IReadOnlyList<(IntPtr Window, WindowKind Kind)> order, WindowKind front, IntPtr docked, IntPtr own)
    {
        var (isTogether, isBehind) = Look(order, front);
        if (isTogether && !isBehind) return [];
        var (dockedAt, ownAt, otherAt) = (Find(order, WindowKind.Docked), Find(order, WindowKind.Own), Find(order, WindowKind.Other));
        List<IntPtr> dialogs = [.. order.Where(w => w.Kind == WindowKind.Dialog).Select(w => w.Window)];

        if (front == WindowKind.Docked)
        {
            if (dockedAt < 0) return [new(docked, IntPtr.Zero)]; // first it becomes an ordinary window again
            // The dialogs keep their order and come in front of the docked window by its going behind them.
            var steps = new List<OrderStep>();
            var last = docked;
            foreach (var dialog in dialogs)
            {
                steps.Add(new(dialog, last));
                last = dialog;
            }
            steps.Add(new(own, last));
            if (dialogs.Count > 0) steps.Add(new(docked, last));
            return steps;
        }
        if (dialogs.Count > 0)
        {
            // The dialogs first, the last of them first, so that they keep their order. OmniDeck goes behind them even if it lay in front
            // of them, so this ends well from every order.
            var steps = isBehind ? Enumerable.Reverse(dialogs).Select(d => new OrderStep(d, IntPtr.Zero)).ToList() : [];
            return [.. steps, new(own, dialogs[^1]), new(docked, dialogs[^1])];
        }
        if (front == WindowKind.Own)
        {
            // Once it is in front, OmniDeck has to follow. Raising it again would go on for ever.
            var isRaised = dockedAt >= 0 && dockedAt < ownAt && (otherAt < 0 || dockedAt < otherAt);
            return isRaised ? [new(own, docked)] : [new(docked, IntPtr.Zero)];
        }
        // Somebody else is in front.
        if (dockedAt >= 0 && dockedAt < ownAt) return [new(own, docked)];
        // Going right in front of OmniDeck needs no permission. With nothing there, all that can be seen are these two.
        var before = Enumerable.Range(0, Math.Max(0, ownAt)).Reverse().Select(i => order[i].Window).FirstOrDefault(w => w != docked);
        return [new(docked, before)];
    }

    private static int Find(IReadOnlyList<(IntPtr Window, WindowKind Kind)> order, WindowKind kind)
    {
        for (var i = 0; i < order.Count; i++)
            if (order[i].Kind == kind) return i;
        return -1;
    }
}
