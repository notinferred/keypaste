using Keypaste.Core;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>An entry the add form offers to tag into an environment.</summary>
/// <param name="Entry">The entry.</param>
/// <param name="Display">Its title.</param>
internal sealed record EnvEntryCandidate(EntryName Entry, string Display)
{
    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string DisplayPath => EntryName.Shown(Entry);

    /// <inheritdoc/>
    public override string ToString() => Display;
}
