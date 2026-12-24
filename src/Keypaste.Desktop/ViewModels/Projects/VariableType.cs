using Keypaste.Core;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What a stage's table says of a variable: the type Core gives it, and whether Core lets its value show. The one place the table asks.</summary>
/// <param name="Name">The type's name.</param>
/// <param name="ShowsValue">Whether the value shows with nothing pressed.</param>
internal sealed record VariableType(string Name, bool ShowsValue)
{
    /// <summary>Before the vault was read: no name, and the value hidden.</summary>
    internal static VariableType Unread { get; } = new(string.Empty, false);

    /// <summary>What Core answers for the field read as the type that decides it, which is never looser than this computer last recorded.</summary>
    /// <param name="field">The field holding the value, or null for a variable whose value is an attachment.</param>
    /// <param name="decides">The type that decides the variable.</param>
    /// <param name="kind">The kind of the item holding it.</param>
    internal static VariableType Of(EntryField? field, FieldType decides, ItemKind kind) =>
        new(FieldTypeWords.Name(decides), field is not null && FieldTypes.ShowsValue(field with { Type = decides }, kind));
}
