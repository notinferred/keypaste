namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A field being written whose type its chip shows and changes: one the edit of an item adds or opens, and one a new item adds.</summary>
internal interface ITypedField
{
    /// <summary>The grouped type menu the chip opens, on the field's type, marked "guessed" while it is keypaste's guess.</summary>
    FieldTypeMenu TypeChooser { get; }

    /// <summary>The type's name on the chip.</summary>
    string TypeName { get; }

    /// <summary>Whether the type starts hidden, which the chip marks with the eye-off icon.</summary>
    bool TypeStartsHidden { get; }

    /// <summary>Whether the type is keypaste's guess, until the person chooses one.</summary>
    bool IsTypeGuessed { get; }

    /// <summary>The field's name, as the chip's name and tip say it.</summary>
    string TypeSubject { get; }

    /// <summary>Whether the chip shows: on a field the person names.</summary>
    bool OffersType { get; }

    /// <summary>Whether keypaste may change the field.</summary>
    bool IsWritable { get; }
}
