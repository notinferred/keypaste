namespace Keypaste.Core;

/// <summary>How an item's fields appear and which values start hidden.</summary>
public static class FieldDisplay
{
    /// <summary>How a field shows.</summary>
    /// <param name="field">The field, with the type stored for it.</param>
    /// <param name="kind">The item's kind, whose set may name the field plain.</param>
    /// <returns>
    /// For a protected field, <see cref="FieldType.Secret"/> unless its stored type is one that is asked or special, which never
    /// shows its value in the clear either, since protection in the file wins over a type that would. Otherwise its stored type; with none,
    /// <see cref="FieldType.Text"/> for a <see cref="KnownPlainFields"/> name and <see cref="FieldType.Secret"/> for any
    /// other, because an imported item often keeps a secret in an unprotected field.
    /// </returns>
    public static FieldType ShownAs(EntryField field, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(field);

        if (field.IsProtected)
        {
            return field.Type is { } stored && FieldTypes.Of(stored).Group != FieldMenuGroup.CanBeShown ? stored : FieldType.Secret;
        }

        return field.Type ?? (KnownPlainFields.IsPlain(field.Name, false, kind) ? FieldType.Text : FieldType.Secret);
    }

    /// <summary>Whether a field's value is masked until the person shows it: the one rule for a field, which reads it as the item's page draws it.</summary>
    /// <param name="field">The field, with the type stored for it; an item's own notes as a <see cref="FieldType.Note"/> named <c>Notes</c>.</param>
    /// <param name="kind">The item's kind.</param>
    /// <returns>
    /// For an item's own notes and a field the person made a Note, whether the person hid it and nothing else. A field keypaste only guessed is a
    /// Note is hidden until the person chooses that type, unless it is an unprotected <see cref="KnownPlainFields"/> name. For any other field,
    /// <see langword="true"/> when the file protects it, and otherwise what the type says.
    /// </returns>
    public static bool StartsHidden(EntryField field, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(field);

        var drawn = DrawnAs(field, kind);

        return drawn == FieldType.Note
            ? field.IsMarkedHidden || (field is { Type: FieldType.Note, IsTypeGuessed: true } && !KnownPlainFields.IsPlain(field.Name, field.IsProtected, kind))
            : field.IsProtected || FieldTypes.Of(drawn).StartsHidden;
    }

    /// <summary>Whether the item's page shows a field's stored value with nothing pressed, which is what search may read of it.</summary>
    /// <param name="field">The field, as <see cref="StartsHidden"/> takes it.</param>
    /// <param name="kind">The item's kind.</param>
    /// <returns>
    /// <see langword="true"/> for a Text, URL, Email, Date, Checkbox or Note that does not start hidden; never for a type whose page shows
    /// something else in the value's place, such as a one-time code's current code or a reference's source.
    /// </returns>
    public static bool ShowsValue(EntryField field, ItemKind kind)
    {
        var drawn = DrawnAs(field, kind);

        return (drawn == FieldType.Note || FieldTypes.Of(drawn).Group == FieldMenuGroup.CanBeShown) && !StartsHidden(field, kind);
    }

    /// <summary>The type a field's row draws: <see cref="ShownAs"/>, with a kind's own text of several lines drawn as a note.</summary>
    private static FieldType DrawnAs(EntryField field, ItemKind kind) =>
        ShownAs(field, kind) is var shown && shown == FieldType.Text && KindFieldNames.HoldsLines(kind, field.Name) ? FieldType.Note : shown;

    /// <summary>Whether a field of the set is written protected: every name but its plain ones, which <see cref="KnownPlainFields"/> lists.</summary>
    /// <param name="name">A name of the set.</param>
    /// <returns><see langword="true"/> unless the set keeps it plain.</returns>
    public static bool IsProtected(string name) => !KnownPlainFields.IsPlainOnSomeKind(name);
}
