using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>A key's name, which opens the key: under its row while every environment is in view, and in every environment from one.</summary>
internal sealed class TableKeyButton : Button
{
    protected override Type StyleKeyOverride => typeof(TableKeyButton);

    /// <summary>Whether the key is open under its row, or null where it opens elsewhere.</summary>
    internal bool? IsOpen
    {
        get;
        set
        {
            var was = field;
            field = value;

            if (was is { } before && value is { } now && before != now && ControlAutomationPeer.FromElement(this) is { } peer)
            {
                peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, State(before), State(now));
            }
        }
    }

    internal static ExpandCollapseState State(bool isOpen) => isOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(TableKeyButton owner) : ButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        public ExpandCollapseState ExpandCollapseState => owner.IsOpen is { } open ? State(open) : ExpandCollapseState.LeafNode;

        public bool ShowsMenu => false;

        public void Expand() => Press(true);

        public void Collapse() => Press(false);

        private void Press(bool open)
        {
            if (owner.IsOpen is { } now && now != open)
            {
                owner.Command?.Execute(owner.CommandParameter);
            }
        }
    }
}
