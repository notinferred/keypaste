using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>Where a generated value goes, as the window names it.</summary>
/// <param name="Icon">The icon of the item, project or vault.</param>
/// <param name="Name">The item's or key's name.</param>
/// <param name="Detail">The field, the project and environment or whose request it answers.</param>
/// <param name="IsMachineName">Whether the name is a key's, set in the machine face.</param>
internal sealed record GeneratorPlace(string Icon, string Name, string Detail, bool IsMachineName = false)
{
    /// <summary>What stands before the name.</summary>
    internal string Lead { get; init; } = Strings.For;

    /// <summary>Whether the name is a site's, whose end says whose it is, so a long one is cut at its start.</summary>
    internal bool IsSite { get; init; }
}
