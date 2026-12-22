using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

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
