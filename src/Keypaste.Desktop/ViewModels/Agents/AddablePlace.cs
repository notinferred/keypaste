using Keypaste.Access;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A place the person can tick.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Icon">Its icon, or null for none.</param>
/// <param name="IsName">Whether its name is one in code.</param>
/// <param name="Place">Where.</param>
internal sealed record AddablePlace(string Name, string? Icon, bool IsName, AccessPlace Place)
{
    /// <summary>The row it is on an agent's page, or null for one made of the place alone.</summary>
    internal AccessNode? Row { get; init; }
}
