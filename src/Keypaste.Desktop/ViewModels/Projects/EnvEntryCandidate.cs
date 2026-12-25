using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>An entry the add form offers for an environment.</summary>
/// <param name="Entry">The entry.</param>
/// <param name="Display">Its title.</param>
/// <param name="Icon">Its kind's icon.</param>
/// <param name="ReadBy">The stages that hold it already, "in staging, prod", or empty.</param>
internal sealed record EnvEntryCandidate(EntryName Entry, string Display, string Icon, string ReadBy)
{
    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string DisplayPath => EntryName.Shown(Entry);

    /// <summary>What a screen reader hears for the row.</summary>
    internal string Spoken => ReadBy.Length == 0 ? Display : $"{Display}, {ReadBy}";

    /// <inheritdoc/>
    public override string ToString() => Display;
}
