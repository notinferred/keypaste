using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A variable's type chip: "guessed Secret" until the person chooses a type from its menu.</summary>
/// <param name="Subject">The variable's name, or what stands for it, for a screen reader.</param>
/// <param name="Type">The type shown.</param>
/// <param name="IsGuessed">Whether it is keypaste's guess.</param>
/// <param name="Menu">The grouped type menu the chip opens.</param>
internal sealed record FieldTypeChip(string Subject, FieldType Type, bool IsGuessed, FieldTypeMenu Menu)
{
    internal string Name => FieldTypeWords.Name(Type);

    internal bool StartsHidden => HidesVariable(Type);

    /// <summary>Whether a project's variable of a type starts hidden: as the type says, and a Note too, since only an item's notes show by default.</summary>
    internal static bool HidesVariable(FieldType type) => type == FieldType.Note || FieldTypes.Of(type).StartsHidden;

    /// <summary>The chip's words, such as "guessed Text".</summary>
    internal string Text => IsGuessed ? UseText.Guessed(Name) : Name;

    /// <summary>What a screen reader hears for the chip, such as "Type of NODE_ENV: guessed Text".</summary>
    internal string Spoken => UseText.TypeOf(Subject, Text);
}
