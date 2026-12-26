using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The Type popover from a field's or a variable's ⋯ menu: its type as a dropdown and whether it starts hidden.
/// </summary>
/// <remarks>
/// Whether a value starts hidden follows its type, so the switch shows it and the type changes it; a Note starts readable and the switch hides it. A type chosen here
/// is saved and recorded on this computer as the person's own.
/// </remarks>
internal sealed class TypePopoverViewModel
{
    private readonly Action<FieldType> _retype;
    private readonly Action _close;

    /// <param name="field">The field's name as the pane draws it.</param>
    /// <param name="type">Its type.</param>
    /// <param name="guessed">Whether its type is keypaste's guess.</param>
    /// <param name="retypes">Whether the type can be changed here.</param>
    /// <param name="retype">Saves another type.</param>
    /// <param name="close">Closes the popover.</param>
    internal TypePopoverViewModel(string field, FieldType type, bool guessed, bool retypes, Action<FieldType> retype, Action close)
    {
        Field = field;
        Type = type;
        IsGuessed = guessed;
        CanRetype = retypes;
        _retype = retype;
        _close = close;
        Menu = new FieldTypeMenu(type, guessed, Choose, retypes ? null : _ => false);
        CloseCommand = new RelayCommand(close);
    }

    /// <summary>What it was opened from, which it is placed under.</summary>
    internal object? Anchor { get; init; }

    /// <summary>The field's name, the popover's heading.</summary>
    internal string Field { get; }

    internal FieldType Type { get; }

    internal string TypeName => FieldTypeWords.Name(Type);

    /// <summary>Whether its type is keypaste's guess, which the dropdown marks "guessed" until the person chooses.</summary>
    internal bool IsGuessed { get; }

    internal bool CanRetype { get; }

    /// <summary>The grouped type menu the dropdown opens.</summary>
    internal FieldTypeMenu Menu { get; }

    /// <summary>Whether the value starts hidden, as its type says, and for a Note as the person chose.</summary>
    internal required bool StartsHidden { get; init; }

    /// <summary>Hides a Note, or shows it again; null for every other type.</summary>
    internal RelayCommand? HideCommand { get; init; }

    internal bool CanHide => HideCommand is not null;

    /// <summary>Whether a later version of keypaste keeps which notes are hidden in a form this one can't change.</summary>
    internal bool HideKeptByNewer { get; init; }

    /// <summary>Why the switch can't be pressed, or null where it can, and where only Edit or a vault that can't be written stops it.</summary>
    internal string? HiddenTip => HideKeptByNewer ? Strings.UpdateKeypasteToChangeWhatIsHidden
        : Type == FieldType.Note ? null
        : Strings.ItsTypeDecidesWhetherItStartsHidden;

    internal RelayCommand CloseCommand { get; }

    private void Choose(FieldType type)
    {
        if (!CanRetype)
        {
            return;
        }

        _close();
        _retype(type);
    }
}
