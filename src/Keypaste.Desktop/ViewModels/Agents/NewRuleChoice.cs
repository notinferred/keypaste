using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One of a new rule's three answers on More specific rules; the one chosen is raised.</summary>
/// <param name="Rule">The answer.</param>
/// <param name="Words">What the segment says.</param>
/// <param name="IsChosen">Whether it is chosen.</param>
internal sealed record NewRuleChoice(AccessRule Rule, string Words, bool IsChosen);
