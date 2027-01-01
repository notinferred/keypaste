using Keypaste.Access;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The settings that decide a request, for the Agents screen to open and mark: rows of Scope where it has some, or else of Access.</summary>
/// <param name="Agent">The agent they are set for, by the name its requests carry, or null for all agents.</param>
internal sealed record DecidingSettings(string? Agent)
{
    /// <summary>What decides what happens when it uses something.</summary>
    internal IReadOnlyList<AccessSetting> Access { get; init; } = [];

    /// <summary>What decides whether it can find something.</summary>
    internal IReadOnlyList<ScopeSetting> Scope { get; init; } = [];

    /// <summary>The page they are on.</summary>
    internal AgentTab Tab => Scope.Count > 0 ? AgentTab.Scope : AgentTab.Access;
}

/// <summary>One setting of what happens when an agent uses something.</summary>
/// <param name="Actions">What the request does.</param>
/// <param name="Place">Where, a project, environment, folder or item by its ID.</param>
internal sealed record AccessSetting(AccessActions Actions, AccessPlace Place)
{
    /// <summary>The kind of value, for one that is given only by naming it, such as a private key.</summary>
    internal RuledType? Kind { get; init; }
}

/// <summary>One setting of what an agent can find.</summary>
/// <param name="Kind">The switch.</param>
/// <param name="Project">The ID of the project in its list, or null for the switch itself.</param>
internal sealed record ScopeSetting(ScopeKind Kind, string? Project = null);
