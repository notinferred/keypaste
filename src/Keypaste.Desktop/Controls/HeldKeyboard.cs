using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>The control that held the keyboard in a part of the window about to be turned off or drawn again, either of which leaves the keyboard on nothing.</summary>
/// <param name="Control">The control in the part; the one a menu or list opened from while the keyboard was in that.</param>
/// <param name="IsShown">Whether its focus was drawn, as it is once a key moved it there, or a key chose the menu row that is taking it away.</param>
internal sealed record HeldKeyboard(Control Control, bool IsShown)
{
    // A box drops its selection as the keyboard leaves it, and some take their whole text as it comes back.
    private readonly (int Start, int End, int Caret, int Text)? _typing = Control is TextBox box ? (box.SelectionStart, box.SelectionEnd, box.CaretIndex, HashOf(box)) : null;

    /// <summary>What holds the keyboard in the window of <paramref name="part"/> now, or null while another window or nothing does.</summary>
    internal static HeldKeyboard? InWindowOf(Visual part) =>
        TopLevel.GetTopLevel(part)?.FocusManager?.GetFocusedElement() is Control focused && HeldKeys.WindowOf(focused) == HeldKeys.WindowOf(part)
            ? new HeldKeyboard(focused, focused.Classes.Contains(":focus-visible"))
            : null;

    /// <summary>What holds the keyboard in <paramref name="part"/> now, or null while something outside it does.</summary>
    internal static HeldKeyboard? In(Visual part)
    {
        var focused = TopLevel.GetTopLevel(part)?.FocusManager?.GetFocusedElement() as Control;

        for (StyledElement? at = focused; at is not null; at = at is Popup { PlacementTarget: { } opener } ? opener : at.Parent)
        {
            if (at is Control { Focusable: true } control && part.IsVisualAncestorOf(control))
            {
                // A menu's row takes the keyboard without its focus drawn, however it was reached.
                return new HeldKeyboard(control, focused!.Classes.Contains(":focus-visible") || (focused is MenuItem && HeldKeys.In(part).Count > 0));
            }
        }

        return null;
    }

    /// <summary>
    /// Gives the keyboard to <paramref name="control"/>, unless something else took it meanwhile or the control can't hold it. A card or menu that closes
    /// gives the keyboard back itself, without the focus drawn, so a control that has it already is given it again. A text box has its caret and
    /// selection as they were, or only the caret once its text has changed, so the next key replaces nothing the person didn't select.
    /// </summary>
    /// <returns>Whether nothing more is to be done.</returns>
    internal bool GiveTo(Control? control)
    {
        if (control is null || TopLevel.GetTopLevel(control)?.FocusManager is not { } focus)
        {
            return false;
        }

        if (IsShown && control.IsFocused && !control.Classes.Contains(":focus-visible"))
        {
            focus.Focus(null);
        }

        var isHeld = focus.GetFocusedElement() is not null || (control.IsEffectivelyVisible && control.Focus(IsShown ? NavigationMethod.Tab : NavigationMethod.Pointer));

        if (control is TextBox { IsFocused: true } box && ReferenceEquals(control, Control) && _typing is { } typing)
        {
            var isSame = typing.Text == HashOf(box);
            var caret = Math.Min(typing.Caret, box.Text?.Length ?? 0);
            box.CaretIndex = caret;
            box.SelectionStart = isSame ? typing.Start : caret;
            box.SelectionEnd = isSame ? typing.End : caret;
        }

        return isHeld;
    }

    // Tells whether the text changed without a second copy of it.
    private static int HashOf(TextBox box) => string.GetHashCode(box.Text ?? string.Empty, StringComparison.Ordinal);
}
