using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>The ⋯ at a row's end. It asks for the row's context menu as a right-click or the menu key does, so the row has one menu, and the menu opens under it.</summary>
internal sealed class RowMenuButton : FieldActionButton
{
    /// <summary>The row's label, which the button's name and tooltip say: never the value.</summary>
    internal static readonly StyledProperty<string?> SubjectProperty =
        AvaloniaProperty.Register<RowMenuButton, string?>(nameof(Subject));

    public RowMenuButton()
    {
        Classes.AddRange(["hover-button", "more"]);
        Content = new KpIcon { Icon = "ellipsis", Classes = { "small" } };
    }

    internal string? Subject
    {
        get => GetValue(SubjectProperty);
        set => SetValue(SubjectProperty, value);
    }

    /// <summary>Whether the keyboard, not a click, brought focus here, so it comes back here once the menu closes.</summary>
    internal bool HoldsKeyboard => IsFocused && Classes.Contains(":focus-visible");

    protected override void Activate() => RaiseEvent(new ContextRequestedEventArgs());

    /// <summary>Places <paramref name="menu"/> under the button, which stays lit until it closes.</summary>
    internal void OpenUnder(PointerMenu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);

        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        menu.Gap = Token.Of<double>("KpMenuGap");
        var held = HoldsKeyboard ? new HeldKeyboard(this, IsShown: true) : null;

        // The button clears its own :flyout-open as Space comes up.
        PseudoClasses.Set(":menu-open", true);
        menu.Closed += OnClosed;

        void OnClosed(object? sender, EventArgs e)
        {
            menu.Closed -= OnClosed;
            PseudoClasses.Set(":menu-open", false);

            // The menu gives the keyboard back without its ring, once it has closed.
            Dispatcher.UIThread.Post(() =>
            {
                if (IsFocused)
                {
                    held?.GiveTo(this);
                }
            });
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == SubjectProperty)
        {
            var name = UseText.MoreFor(Subject);
            AutomationProperties.SetName(this, name);
            ToolTip.SetTip(this, name);
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        // A key that chose in the menu and is still down doesn't open it again.
        RowKeys.WaitForHeld(this);
    }
}
