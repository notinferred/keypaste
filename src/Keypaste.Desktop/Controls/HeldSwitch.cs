using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>A switch that shows what holds: a press or a drag asks for a change through its command, and it moves once the change is made.</summary>
internal sealed class HeldSwitch : ToggleSwitch
{
    /// <summary>What holds: on, off, or null where only a part is on.</summary>
    internal static readonly StyledProperty<bool?> HeldProperty = AvaloniaProperty.Register<HeldSwitch, bool?>(nameof(Held), defaultValue: false);

    protected override Type StyleKeyOverride => typeof(ToggleSwitch);

    internal bool? Held
    {
        get => GetValue(HeldProperty);
        set => SetValue(HeldProperty, value);
    }

    protected override void Toggle()
    {
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == HeldProperty)
        {
            SetCurrentValue(IsCheckedProperty, Held);
        }
        else if (change.Property == IsCheckedProperty && IsChecked != Held)
        {
            // A drag of the knob sets it with no press.
            SetCurrentValue(IsCheckedProperty, Held);
            Command?.Execute(CommandParameter);
        }
    }
}
