using Keypaste.Core;
using Keypaste.Desktop.Presentation;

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

    /// <summary>The type a value is kept as: <paramref name="type"/>, or a Note for a value of several lines that a one-line box would cut.</summary>
    internal static FieldType KeepingLines(FieldType type, string value) => Masks(type) || !SecretField.HasLines(value) ? type : FieldType.Note;

    /// <summary>
    /// The type guessed for a field a person is adding, from its name and the value it holds. A guess never brings a masked value out: while one is
    /// filled, a guess whose input shows it leaves the type as it is, and only a type the person chooses shows it. Nor does one swap the input under a
    /// value still being typed, which is not yet what it looks like, except to hide it.
    /// </summary>
    /// <param name="name">The name typed.</param>
    /// <param name="masked">The value typed masked, which the field holds when it is filled.</param>
    /// <param name="shown">The value typed in the clear, which the field holds otherwise.</param>
    /// <param name="current">The type the field has.</param>
    /// <param name="typing">Whether the value is still being typed.</param>
    /// <param name="staysMasked">Whether the form keeps a type's value in its masked input.</param>
    internal static FieldType Guess(string name, SecretField masked, string shown, FieldType current, bool typing, Func<FieldType, bool> staysMasked)
    {
        var value = masked.HasValue ? masked.Compose() : shown;
        var guess = FieldTypeGuesser.Guess(name.Trim(), value, isProtected: false);

        // The date's box shows only a date written exactly, so one with a space around it would look empty there.
        return ((typing || masked.HasValue) && !staysMasked(guess)) || (guess == FieldType.Date && !FieldTypes.TryReadDate(value, out _)) ? current : guess;
    }

    /// <inheritdoc/>
    public override string ToString() => Label;
}
