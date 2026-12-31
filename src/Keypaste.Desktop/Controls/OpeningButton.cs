using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>A button that opens and closes what stands under it, and says to a screen reader whether that is open.</summary>
internal class OpeningButton : Button
{
    /// <summary>Whether what it opens is open.</summary>
    internal static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<OpeningButton, bool>(nameof(IsOpen));

    protected override Type StyleKeyOverride => typeof(Button);

    internal bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == IsOpenProperty)
        {
            (ControlAutomationPeer.FromElement(this) as Peer)?.Moved(IsOpen);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(OpeningButton owner) : ButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        public ExpandCollapseState ExpandCollapseState => State(owner.IsOpen);

        public bool ShowsMenu => false;

        public void Expand()
        {
            if (!owner.IsOpen)
            {
                Invoke();
            }
        }

        public void Collapse()
        {
            if (owner.IsOpen)
            {
                Invoke();
            }
        }

        internal void Moved(bool open) =>
            RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, State(!open), State(open));

        private static ExpandCollapseState State(bool open) => open ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
    }
}
