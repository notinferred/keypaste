using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A variable's type chip: "guessed Secret" until the person chooses a type from its menu.</summary>
/// <param name="TypeSubject">The variable's name, or what stands for it, for a screen reader.</param>
/// <param name="Type">The type shown.</param>
/// <param name="IsTypeGuessed">Whether it is keypaste's guess.</param>
/// <param name="TypeChooser">The grouped type menu the chip opens.</param>
internal sealed record FieldTypeChip(string TypeSubject, FieldType Type, bool IsTypeGuessed, FieldTypeMenu TypeChooser) : ITypedField
{
    /// <inheritdoc/>
    public string TypeName => FieldTypeWords.Name(Type);

    /// <inheritdoc/>
    public bool TypeStartsHidden => HidesVariable(Type);

    /// <summary>Whether a project's variable of a type starts hidden: as the type says, and a Note too, since only an item's notes show by default.</summary>
    internal static bool HidesVariable(FieldType type) => type == FieldType.Note || FieldTypes.Of(type).StartsHidden;

    /// <inheritdoc/>
    public bool OffersType => true;

    /// <inheritdoc/>
    public bool IsWritable => true;
}
