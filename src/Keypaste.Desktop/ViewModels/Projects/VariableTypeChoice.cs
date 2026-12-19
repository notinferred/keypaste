using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>One type the add row offers for a new variable.</summary>
/// <param name="Type">The type, or null to guess it from the name and value.</param>
/// <param name="Label">How the menu names it.</param>
internal sealed record VariableTypeChoice(FieldType? Type, string Label)
{
    /// <summary>A type as the menu names it: its word with a capital, such as "One-time code".</summary>
    internal static string Named(FieldType type) => FieldTypes.Word(type) is var word && word.Length > 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word;

    /// <inheritdoc/>
    public override string ToString() => Label;
}
