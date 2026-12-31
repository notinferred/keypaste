namespace Keypaste.Desktop.ViewModels.Generator;

/// <summary>Where a generated value goes, as the window names it.</summary>
/// <param name="Name">The item's, key's or site's name.</param>
/// <param name="Detail">The field, the project and environment or whose request it answers.</param>
/// <param name="IsMachineName">Whether the name is a key's, set in the machine face.</param>
internal sealed record GeneratorPlace(string Name, string Detail, bool IsMachineName = false)
{
    /// <summary>Whether the name is a site's, whose end says whose it is, so a long one is cut at its start.</summary>
    internal bool IsSite { get; init; }
}
