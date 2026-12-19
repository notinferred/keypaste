using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A rule saved for this agent in one project, as its own row of the agent's limits: where it holds, its answer and its menu.</summary>
/// <param name="Scope">The rule as saved.</param>
/// <param name="Before">The row's words before the project's name: "In", or the type it names and "in".</param>
/// <param name="Project">The project's name, drawn in mono.</param>
/// <param name="Held">Its answer, as the row says it.</param>
/// <param name="Choices">Its menu: each answer, the one that holds checked, then Forget.</param>
internal sealed record SavedRuleRow(TypeRule Scope, string Before, string Project, string Held, IReadOnlyList<RuleChoice> Choices)
{
    /// <summary>What a screen reader calls the row and its menu.</summary>
    internal string Name => $"{Before} {Project}";
}
