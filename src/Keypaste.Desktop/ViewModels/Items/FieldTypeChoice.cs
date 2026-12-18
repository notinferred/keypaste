using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One field type as the type menu offers it: the type and its words.</summary>
/// <remarks>The words are read when asked, not when the list is first made, so the list never keeps the words of the language it was first read in.</remarks>
internal sealed record FieldTypeChoice(FieldType Type)
{
    internal static IReadOnlyList<FieldTypeChoice> All { get; } =
    [
        new(FieldType.Text),
        new(FieldType.Secret),
        new(FieldType.Url),
        new(FieldType.Email),
        new(FieldType.Date),
        new(FieldType.Note),
        new(FieldType.OneTimeCode),
        new(FieldType.Checkbox),
    ];

    internal string Label => Type switch
    {
        FieldType.Text => Resources.Strings.FieldTypeText,
        FieldType.Secret => Resources.Strings.FieldTypeSecret,
        FieldType.Url => Resources.Strings.FieldTypeUrl,
        FieldType.Email => Resources.Strings.FieldTypeEmail,
        FieldType.Date => Resources.Strings.FieldTypeDate,
        FieldType.Note => Resources.Strings.FieldTypeNote,
        FieldType.OneTimeCode => Resources.Strings.FieldTypeOneTimeCode,
        FieldType.Checkbox => Resources.Strings.FieldTypeCheckbox,
        _ => Type.ToString(),
    };

    internal static FieldTypeChoice Of(FieldType type) => All.FirstOrDefault(choice => choice.Type == type) ?? new(type);

    /// <summary>Whether a field of this type is drawn masked and kept protected: one that starts hidden, or a special one, which never shows its stored value as is.</summary>
    /// <remarks>A Note's row shows its lines while edited (DX-034), since the masked input takes one line; a Reference shows where it leads.</remarks>
    internal static bool Masks(FieldType type) =>
        type is not (FieldType.Note or FieldType.Reference) && FieldTypes.Of(type) is { StartsHidden: true } or { Group: FieldMenuGroup.Special };

    /// <inheritdoc/>
    public override string ToString() => Label;
}
