using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A rule narrower than Every agent's for a type, as More specific rules lists it, with what Remove takes away.</summary>
/// <param name="Rule">The rule.</param>
/// <param name="Scope">What it covers, in keypaste's words.</param>
/// <param name="Words">Its answer.</param>
internal sealed record ScopedRuleRow(TypeRule Rule, string Scope, string Words);
