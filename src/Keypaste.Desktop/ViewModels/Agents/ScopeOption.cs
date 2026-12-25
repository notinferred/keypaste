using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One entry of a scope menu on More specific rules: a type, an agent, a vault or a project, or every one.</summary>
/// <param name="Words">What the menu says.</param>
/// <param name="Type">The type, for the type menu; null for every type.</param>
/// <param name="Name">The agent's or project's name; null for every agent or every project.</param>
/// <param name="ThisVault">Whether it holds for this vault alone, for the vault menu.</param>
internal sealed record ScopeOption(string Words, RuledType? Type = null, string? Name = null, bool ThisVault = false)
{
    /// <inheritdoc/>
    public override string ToString() => Words;
}
