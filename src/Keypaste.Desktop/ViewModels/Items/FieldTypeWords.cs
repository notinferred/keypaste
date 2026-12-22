using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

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
