using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>An entry a new key can be written on, as the add form offers it.</summary>
/// <param name="Entry">The entry, or null for the variable's own item, not yet created.</param>
/// <param name="Display">What the form shows.</param>
internal sealed record EnvEntryChoice(EntryName? Entry, string Display)
{
    /// <inheritdoc/>
    public override string ToString() => Display;
}
