using Keypaste.Access;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One setting of what an agent can find.</summary>
/// <param name="Kind">The switch.</param>
/// <param name="Project">The ID of the project in its list, or null for the switch itself.</param>
internal sealed record ScopeSetting(ScopeKind Kind, string? Project = null);
