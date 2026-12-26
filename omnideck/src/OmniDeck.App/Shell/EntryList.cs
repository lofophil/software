using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace OmniDeck.App.Shell;

/// <summary>
/// A list whose entries contain buttons. For a screen reader the usual list remembers each entry by its value. When the list is
/// filled again or the theme changes, an entry of the same value would keep pointing at controls that are gone, and its buttons
/// could not be found any more. Here every entry on screen speaks for itself.
/// </summary>
public sealed class EntryList : ItemsControl
{
    protected override DependencyObject GetContainerForItemOverride() => new Entry();

    protected override bool IsItemItsOwnContainerOverride(object item) => item is Entry;

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, AutomationControlType.List);

    private sealed class Entry : ContentPresenter
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, AutomationControlType.DataItem);
    }

    private sealed class Peer(FrameworkElement owner, AutomationControlType type) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => type;

        protected override string GetClassNameCore() => Owner.GetType().Name;

        /// <summary>The name of an entry is the text of its item.</summary>
        protected override string GetNameCore() => Owner is Entry entry ? entry.Content?.ToString() ?? "" : base.GetNameCore();
    }
}
