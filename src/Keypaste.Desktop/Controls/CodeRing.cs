using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls.Primitives;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A one-time code's time left (DESIGN, Field types): a small ring whose arc, from the top and clockwise, is the part of the code's period
/// still to run.
/// </summary>
internal sealed class CodeRing : TemplatedControl
{
    /// <summary>How much of the period is left, from 1 to 0.</summary>
    internal static readonly StyledProperty<double> LeftProperty =
        AvaloniaProperty.Register<CodeRing, double>(nameof(Left), coerce: (_, value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1));

    /// <summary>The arc's angle in degrees, which the template draws.</summary>
    internal static readonly DirectProperty<CodeRing, double> SweepProperty =
        AvaloniaProperty.RegisterDirect<CodeRing, double>(nameof(Sweep), ring => ring.Sweep);

    private double _sweep;

    internal double Left
    {
        get => GetValue(LeftProperty);
        set => SetValue(LeftProperty, value);
    }

    internal double Sweep
    {
        get => _sweep;
        private set => SetAndRaise(SweepProperty, ref _sweep, value);
    }

    /// <summary>Read by its name, the seconds left, as the countdown's words were.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == LeftProperty)
        {
            Sweep = Left * 360;
        }
    }
}
