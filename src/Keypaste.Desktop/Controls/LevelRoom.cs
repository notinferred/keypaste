using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>The room before a row that stands inside another: one step for each level it is in.</summary>
internal sealed class LevelRoom : Control
{
    internal static readonly StyledProperty<int> LevelProperty = AvaloniaProperty.Register<LevelRoom, int>(nameof(Level));

    internal static readonly StyledProperty<double> StepProperty = AvaloniaProperty.Register<LevelRoom, double>(nameof(Step));

    static LevelRoom() => AffectsMeasure<LevelRoom>(LevelProperty, StepProperty);

    /// <summary>How many levels in the row is.</summary>
    internal int Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <summary>The width of one level.</summary>
    internal double Step
    {
        get => GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Level * Step, 0);
}
