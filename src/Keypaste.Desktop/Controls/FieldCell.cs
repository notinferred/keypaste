using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A field's value in its cell, and the slot at the row's end that holds its icons: the one shape every field takes, viewed or
/// edited, so nothing moves between the two.
/// </summary>
/// <remarks>
/// <para>
/// The cell is 28 high with 8 of padding inside a 1px edge, transparent while the value is only read; <c>Classes="in-place"</c> draws
/// the edit line under the same cell for a value being typed, its input bare inside, so the text starts
/// at the same x in both (DESIGN Interaction 19).
/// </para>
/// <para>
/// The slot reserves room for the icons or hover buttons whether or not the pointer is over the row, so the
/// icons never lie over the value. They are faint at rest and full while the row is pointed at or holds the keyboard.
/// </para>
/// <para>
/// A value read in lines (<see cref="FoldedLines"/>) runs to the row's end under the slot, and only its first line stops before it.
/// </para>
/// </remarks>
internal class FieldCell : ContentControl
{
    private HoverActions? _slot;
    private Border? _cell;
    private double _plainWidth;
    private double _besideWidth;

    /// <summary>Keys offered while the row itself holds keyboard focus.</summary>
    internal static readonly StyledProperty<bool> KeyHintsProperty =
        AvaloniaProperty.Register<FieldCell, bool>(nameof(KeyHints));

    internal bool KeyHints
    {
        get => GetValue(KeyHintsProperty);
        set => SetValue(KeyHintsProperty, value);
    }

    /// <summary>The room at the end of a value's first line that its row's buttons take, or 0; the value under it reads it as it wraps.</summary>
    internal static readonly AttachedProperty<double> BesideFirstLineProperty =
        AvaloniaProperty.RegisterAttached<FieldCell, Control, double>("BesideFirstLine", inherits: true);

    internal static double GetBesideFirstLine(Control control) => control.GetValue(BesideFirstLineProperty);

    private bool HoldsLines => Content is FoldedLines;

    private bool HasButtons => Actions is not null || More is not null;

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
        // Only ordinary text and public summaries can give the buttons their actual width to fit beside. The first pass comes before a part's template.
        _plainWidth = 0;
        if (HasButtons && Classes.Contains("words") && Content is Control value)
        {
            var plain = value.Classes.Contains("value-line") || (value is TextBlock { IsVisible: true } && value.Classes.Contains("value"))
                ? value
                : value.GetSelfAndVisualDescendants().Concat(value.GetLogicalDescendants().OfType<Visual>()).OfType<SelectableValueText>().FirstOrDefault(text => text.IsVisible);
            if (plain is not null)
            {
                plain.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                _plainWidth = plain.DesiredSize.Width;
            }
        }

        KeepRoomBesideTheFirstLine(availableSize);
        var desired = base.MeasureOverride(availableSize);

        // Read once measured, since the text is not in the tree before its first measure.
        _besideWidth = (Content as Control)?.GetSelfAndVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(text => text.IsEffectivelyVisible && text.Classes.Contains("value-source"))?.DesiredSize.Width ?? 0;
        return desired;
    }

    private void KeepRoomBesideTheFirstLine(Size availableSize)
    {
        if (_slot is not { } slot || _cell?.GetVisualParent() is not Grid grid)
        {
            return;
        }

        var lines = HoldsLines && slot.IsVisible && HasButtons;

        // Shortcut hints widen the buttons, so a value that reaches them would wrap again whenever the keyboard came to its row.
        slot.KeyHints = KeyHints && !(lines && ShownSecret is { PassesItsRoom: true });
        slot.Measure(availableSize);
        StopTheFirstLineBefore(slot, grid.ColumnSpacing + _cell.Padding.Left);
    }

    private void StopTheFirstLineBefore(HoverActions slot, double clear)
    {
        var room = HoldsLines && slot.IsVisible && HasButtons ? slot.DesiredSize.Width + clear : 0;

        // Copied, wider than Copy, stands a moment in what is clear before the buttons rather than wrap the value again.
        if (!SaysCopied || room < GetBesideFirstLine(this) || room >= GetBesideFirstLine(this) + clear)
        {
            SetValue(BesideFirstLineProperty, room);
        }
    }

    /// <summary>Whether a button's word stands in for another for a moment, once its value was copied.</summary>
    protected virtual bool SaysCopied => false;

    private RevealedValue? ShownSecret => (Content as Control)?.GetSelfAndVisualDescendants().OfType<RevealedValue>().FirstOrDefault(part => part.IsVisible);

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_slot is { Faint: false, IsVisible: true } slot && _cell is { } cell && cell.GetVisualParent() is Grid grid && HasButtons)
        {
            // A secret takes fixed room, even in the clear, so the actions never publish its length.
            var value = ShownSecret?.RoomForASecret(slot.KeyHints) ?? _plainWidth;
            var inset = (2 * cell.Padding.Left) + cell.BorderThickness.Left + cell.BorderThickness.Right;

            if (slot.Fit(finalSize.Width - value - _besideWidth - inset - grid.ColumnSpacing, slot.DesiredSize.Width) && HoldsLines)
            {
                InvalidateMeasure();
            }

            // Words that gave way are measured after this cell, so the room they left is known only now.
            if (HoldsLines)
            {
                StopTheFirstLineBefore(slot, grid.ColumnSpacing + cell.Padding.Left);
            }
        }

        return base.ArrangeOverride(finalSize);
    }

    /// <summary>What the slot holds, such as the eye and Generate of a password being edited.</summary>
    internal static readonly StyledProperty<object?> ActionsProperty =
        AvaloniaProperty.Register<FieldCell, object?>(nameof(Actions));

    /// <summary>What stands last in the slot, after the actions, such as the row's ⋯.</summary>
    internal static readonly StyledProperty<Control?> MoreProperty =
        AvaloniaProperty.Register<FieldCell, Control?>(nameof(More));

    /// <summary>Whether the value in the cell was refused, such as a keep the vault would not take; the cell shows it as <c>:error</c>.</summary>
    internal static readonly StyledProperty<bool> HasErrorProperty =
        AvaloniaProperty.Register<FieldCell, bool>(nameof(HasError));

    internal object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    internal Control? More
    {
        get => GetValue(MoreProperty);
        set => SetValue(MoreProperty, value);
    }

    internal bool HasError
    {
        get => GetValue(HasErrorProperty);
        set => SetValue(HasErrorProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ContentProperty || change.Property == ActionsProperty || change.Property == MoreProperty)
        {
            RemeasureWords();
            PseudoClasses.Set(":lines", HoldsLines);
            InvalidateMeasure();
        }
        else if (change.Property == KeyHintsProperty)
        {
            InvalidateMeasure();
        }
        else if (change.Property == HasErrorProperty)
        {
            PseudoClasses.Set(":error", change.GetNewValue<bool>());
        }
    }
}
