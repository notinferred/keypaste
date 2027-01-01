using Keypaste.Access;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One setting of what happens when an agent uses something.</summary>
/// <param name="Actions">What the request does.</param>
/// <param name="Place">Where, a project, environment, folder or item by its ID.</param>
internal sealed record AccessSetting(AccessActions Actions, AccessPlace Place)
{
    /// <summary>The kind of value, for one that is given only by naming it, such as a private key.</summary>
    internal RuledType? Kind { get; init; }
}
