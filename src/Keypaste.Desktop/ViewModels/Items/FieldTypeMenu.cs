using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The type menu every field shares, grouped by what an agent gets: Can be shown, Asked and Special (DESIGN, Field row, Add field). It opens on
/// the field's type, and marks keypaste's guess "guessed" until the person chooses a type.
/// </summary>
internal sealed class FieldTypeMenu
{
    /// <param name="chosen">The field's type now.</param>
    /// <param name="guessed">Whether that type is keypaste's guess.</param>
    /// <param name="choose">What a choice does.</param>
    /// <param name="offered">Which of the types a field of text may take can be chosen here; every one when null.</param>
    /// <param name="hides">Which types start hidden here; as each type says when null.</param>
    internal FieldTypeMenu(FieldType chosen, bool guessed, Action<FieldType> choose, Func<FieldType, bool>? offered = null, Func<FieldType, bool>? hides = null)
    {
        ArgumentNullException.ThrowIfNull(choose);

        var command = new RelayCommand<FieldTypeOption>(option => choose(option!.Type), option => option is { IsOffered: true });
        Options = [.. FieldTypes.All.Select(descriptor => new FieldTypeOption(descriptor.Type, descriptor.Type == chosen, guessed && descriptor.Type == chosen, FieldTypes.IsForText(descriptor.Type) && offered?.Invoke(descriptor.Type) != false, hides?.Invoke(descriptor.Type) ?? descriptor.StartsHidden, command))];
    }

    internal IReadOnlyList<FieldTypeOption> Options { get; }

    internal IReadOnlyList<FieldTypeOption> CanBeShown => Group(FieldMenuGroup.CanBeShown);

    internal IReadOnlyList<FieldTypeOption> Asked => Group(FieldMenuGroup.Asked);

    internal IReadOnlyList<FieldTypeOption> Special => Group(FieldMenuGroup.Special);

    private FieldTypeOption[] Group(FieldMenuGroup group) => [.. Options.Where(option => FieldTypes.Of(option.Type).Group == group)];
}
