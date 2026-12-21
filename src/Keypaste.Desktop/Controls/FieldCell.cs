using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A field's value in its cell, and the slot at the row's end that holds its icons: the one shape every field takes, viewed or
/// edited, so nothing moves between the two.
/// </summary>
/// <remarks>
/// <para>
/// The cell is 28 high with 8 of padding inside a 1px edge, transparent while the value is only read; <c>Classes="input"</c> draws
/// the control edge and the card's ground round the same cell for a value being typed, its input bare inside, so the text starts
/// at the same x in both (DESIGN Interaction 19).
/// </para>
/// <para>
/// The slot reserves room for the icons or hover buttons whether or not the pointer is over the row, so the
/// icons never lie over the value. They are faint at rest and full while the row is pointed at or holds the keyboard.
/// </para>
/// </remarks>
internal class FieldCell : ContentControl
{
    private HoverActions? _slot;
    private Border? _cell;
    private double _plainWidth;

    /// <summary>Keys offered while the row itself holds keyboard focus.</summary>
    internal static readonly StyledProperty<bool> KeyHintsProperty =
        AvaloniaProperty.Register<FieldCell, bool>(nameof(KeyHints));

    internal bool KeyHints
    {
        get => GetValue(KeyHintsProperty);
        set => SetValue(KeyHintsProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnApplyTemplate(e);
        _slot = e.NameScope.Find<HoverActions>("Slot");
        _cell = e.NameScope.Find<Border>("Cell");
    }

    protected void RemeasureWords() => _slot?.RemeasureWords();

    protected override Size MeasureOverride(Size availableSize)
    {
        // Only ordinary text and public summaries can give the buttons their actual width to fit beside.
        _plainWidth = 0;
        if (Actions is not null && Classes.Contains("words") && Content is Control value)
        {
            var plain = value.Classes.Contains("value-line")
                ? value
                : value.GetSelfAndVisualDescendants().OfType<SelectableValueText>().FirstOrDefault(text => text.IsVisible);
            if (plain is not null)
            {
                plain.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                _plainWidth = plain.DesiredSize.Width;
            }
        }

        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_slot is { Faint: false, IsVisible: true } slot && _cell is { } cell && cell.GetVisualParent() is Grid grid && Actions is not null)
        {
            // A secret takes fixed room, even in the clear, so the actions never publish its length.
            var secret = (Content as Control)?.GetSelfAndVisualDescendants().OfType<RevealedValue>().FirstOrDefault(part => part.IsVisible);
            var value = secret?.RoomForASecret ?? _plainWidth;
            var inset = cell.Padding.Left + cell.Padding.Right + cell.BorderThickness.Left + cell.BorderThickness.Right;
            var keys = KeyHints ? slot.GetVisualDescendants().OfType<Control>()
                .Where(part => part.Classes.Contains("key-hint") && part.IsVisible)
                .Sum(part => part.DesiredSize.Width + ((part.Parent as StackPanel)?.Spacing ?? 0)) : 0;
            slot.Fit(finalSize.Width - value - inset - grid.ColumnSpacing, slot.DesiredSize.Width - keys);
        }

        return base.ArrangeOverride(finalSize);
    }

    /// <summary>What the slot holds, such as the eye and Generate of a password being edited.</summary>
    internal static readonly StyledProperty<object?> ActionsProperty =
        AvaloniaProperty.Register<FieldCell, object?>(nameof(Actions));

    /// <summary>Whether the value in the cell was refused, such as a keep the vault would not take; the cell shows it as <c>:error</c>.</summary>
    internal static readonly StyledProperty<bool> HasErrorProperty =
        AvaloniaProperty.Register<FieldCell, bool>(nameof(HasError));

    internal object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    internal bool HasError
    {
        get => GetValue(HasErrorProperty);
        set => SetValue(HasErrorProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ContentProperty || change.Property == ActionsProperty)
        {
            RemeasureWords();
        }
        else if (change.Property == HasErrorProperty)
        {
            PseudoClasses.Set(":error", change.GetNewValue<bool>());
        }
    }
}
