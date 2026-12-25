using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One of a type's three rules for Every agent on Agents › Every agent; the one that holds is raised.</summary>
/// <param name="Category">The type it sets.</param>
/// <param name="Rule">The rule.</param>
/// <param name="Words">What its menu row says.</param>
/// <param name="IsChosen">Whether it holds now.</param>
internal sealed record CategoryChoice(RuledType Category, AccessRule Rule, string Words, bool IsChosen);
