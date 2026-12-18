using Avalonia;
using Avalonia.Controls;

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
/// The slot is always laid out at <see cref="SlotWidth"/>, whatever it holds, so a value's end never depends on its icons, and the
/// icons never lie over the value. They are faint at rest and full while the row is pointed at or holds the keyboard.
/// </para>
/// </remarks>
internal class FieldCell : ContentControl
{
    /// <summary>The slot's width: two 24px icons and the 4 between them.</summary>
    internal const double SlotWidth = 52;

    /// <summary>The space between the value and the slot, as the template in Theme/Patterns/Groups.axaml lays them.</summary>
    internal const double SlotSpacing = 8;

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

        if (change.Property == HasErrorProperty)
        {
            PseudoClasses.Set(":error", change.GetNewValue<bool>());
        }
    }
}
