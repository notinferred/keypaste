using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One type in the grouped type menu: its words and icon, whether it starts hidden, and whether the field has it or keypaste guessed it.</summary>
/// <param name="Type">The type.</param>
/// <param name="IsChosen">Whether the field has it now.</param>
/// <param name="IsGuessed">Whether it is keypaste's guess the person has not confirmed, which the row marks "guessed".</param>
/// <param name="IsOffered">Whether choosing it is offered here; a row not offered is drawn dim.</param>
/// <param name="Command">What chooses it, given the option.</param>
internal sealed record FieldTypeOption(FieldType Type, bool IsChosen, bool IsGuessed, bool IsOffered, ICommand Command)
{
    internal string Label => FieldTypeWords.Name(Type);

    internal string Icon => FieldTypeWords.Icon(Type);

    /// <summary>Whether the type's value is masked until shown, which the menu marks with the eye-off icon.</summary>
    internal bool StartsHidden => FieldTypes.Of(Type).StartsHidden;

    /// <summary>What a screen reader says for the row: its name, whether it starts hidden, and whether it is the guess.</summary>
    internal string Spoken => string.Join(", ", new[] { Label, StartsHidden ? Strings.StartsHidden : null, IsGuessed ? Strings.Guessed : null }.OfType<string>());
}

/// <summary>
/// The type menu every field shares, grouped by what an agent gets: Can be shown, Asked and Special (DESIGN, Field row, Add field). It opens on
/// the field's type, and marks keypaste's guess "guessed" until the person chooses a type.
/// </summary>
internal sealed class FieldTypeMenu
{
    /// <param name="chosen">The field's type now.</param>
    /// <param name="guessed">Whether that type is keypaste's guess.</param>
    /// <param name="choose">What a choice does.</param>
    /// <param name="offered">Which types may be chosen here; every type when null.</param>
    internal FieldTypeMenu(FieldType chosen, bool guessed, Action<FieldType> choose, Func<FieldType, bool>? offered = null)
    {
        ArgumentNullException.ThrowIfNull(choose);

        var command = new RelayCommand<FieldTypeOption>(option => choose(option!.Type), option => option is { IsOffered: true });
        Options = [.. FieldTypes.All.Select(descriptor => new FieldTypeOption(descriptor.Type, descriptor.Type == chosen, guessed && descriptor.Type == chosen, offered?.Invoke(descriptor.Type) ?? true, command))];
    }

    internal IReadOnlyList<FieldTypeOption> Options { get; }

    internal IReadOnlyList<FieldTypeOption> CanBeShown => Group(FieldMenuGroup.CanBeShown);

    internal IReadOnlyList<FieldTypeOption> Asked => Group(FieldMenuGroup.Asked);

    internal IReadOnlyList<FieldTypeOption> Special => Group(FieldMenuGroup.Special);

    private FieldTypeOption[] Group(FieldMenuGroup group) => [.. Options.Where(option => FieldTypes.Of(option.Type).Group == group)];
}

/// <summary>A type's name and icon as the app draws them, and what agents get from it in the person's words.</summary>
internal static class FieldTypeWords
{
    /// <summary>The type's name, as the menu, the chip and Type and rules show it.</summary>
    internal static string Name(FieldType type) => type switch
    {
        FieldType.Text => Strings.FieldTypeText,
        FieldType.Secret => Strings.FieldTypeSecret,
        FieldType.Url => Strings.FieldTypeUrl,
        FieldType.Email => Strings.FieldTypeEmail,
        FieldType.Date => Strings.FieldTypeDate,
        FieldType.Note => Strings.FieldTypeNote,
        FieldType.OneTimeCode => Strings.FieldTypeOneTimeCode,
        FieldType.Checkbox => Strings.FieldTypeCheckbox,
        FieldType.File => Strings.FieldTypeFile,
        FieldType.Certificate => Strings.FieldTypeCertificate,
        FieldType.PrivateKey => Strings.FieldTypePrivateKey,
        FieldType.Passkey => Strings.FieldTypePasskey,
        FieldType.Reference => Strings.FieldTypeReference,
        _ => type.ToString(),
    };

    /// <summary>The type's icon, one interface icon per type, as Theme/Icons/icon-meanings.json gives it.</summary>
    internal static string Icon(FieldType type) => type switch
    {
        FieldType.Text => "file-text",
        FieldType.Url => "globe",
        FieldType.Email => "mail",
        FieldType.Date => "calendar",
        FieldType.Checkbox => "square-check",
        FieldType.Secret => "password",
        FieldType.Note => "book-open",
        FieldType.File => "file",
        FieldType.Certificate => "certificate",
        FieldType.OneTimeCode => "one-time-code",
        FieldType.PrivateKey => "private-key",
        FieldType.Passkey => "passkey",
        FieldType.Reference => "reference",
        _ => "file-text",
    };

    /// <summary>The menu group's heading.</summary>
    internal static string Group(FieldMenuGroup group) => group switch
    {
        FieldMenuGroup.CanBeShown => Strings.CanBeShown,
        FieldMenuGroup.Asked => Strings.Asked,
        _ => Strings.Special,
    };

    /// <summary>
    /// The one line a Special type carries under its row, saying what agents get by default (DESIGN, Field row): null for every other type,
    /// which carries none.
    /// </summary>
    /// <param name="type">The field's type.</param>
    /// <param name="source">For a Reference, its source as "Item › Field".</param>
    internal static string? AgentsGet(FieldType type, string? source = null) => type switch
    {
        FieldType.OneTimeCode => Strings.AgentsGetOnlyTheCurrentCode,
        FieldType.PrivateKey or FieldType.Passkey => Strings.AgentsDontGetItsValueUnlessYouAllowItInKeypaste,
        FieldType.Reference => UseText.AgentsGetWhatGives(source ?? Strings.ItsSourceField),
        _ => null,
    };
}
