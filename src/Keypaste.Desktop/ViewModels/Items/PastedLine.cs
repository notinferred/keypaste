using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One <c>KEY=value</c> line pasted into Add field, as its review lists it before Add N fields makes it a field of its own.</summary>
/// <param name="Name">The line's key, which names the field.</param>
/// <param name="Value">The line's value, as the person pasted it.</param>
internal sealed record PastedLine(string Name, string Value)
{
    /// <summary>The type the field would take, guessed from its name and value as a typed field's is.</summary>
    internal FieldType Type { get; } = FieldTypeGuesser.Guess(Name, Value, isProtected: false);

    internal string TypeName => FieldTypeWords.Name(Type);

    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;
}
