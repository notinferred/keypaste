namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A custom field a template names: in its New form, named and empty, and in an item of its kind, a row in the item's own card.</summary>
/// <param name="Name">The field's name, which is its label.</param>
/// <param name="IsProtected">Whether it is written protected.</param>
/// <param name="Example">What its empty input shows as an example, or empty for none; a protected field never has one.</param>
/// <param name="IsMultiline">Whether its input takes lines.</param>
/// <param name="StartsInForm">Whether the New form starts with it as a custom field's row; one the form keeps a row of its own for, or only knows on an item, does not.</param>
/// <param name="IsBuilt">Whether the New form builds its value from the other fields rather than taking one typed.</param>
/// <param name="OnlyWhenHeld">Whether it is a name of the kind's set the template does not offer, such as a card's PIN an import writes: a row of the kind only on an item that holds it.</param>
internal sealed record PresetField(
    string Name, bool IsProtected, string Example = "", bool IsMultiline = false, bool StartsInForm = true, bool IsBuilt = false, bool OnlyWhenHeld = false)
{
    /// <summary>A name of the kind's set that only an item holding it shows.</summary>
    internal static PresetField Held(string name, bool isProtected) => new(name, isProtected, StartsInForm: false, OnlyWhenHeld: true);
}
