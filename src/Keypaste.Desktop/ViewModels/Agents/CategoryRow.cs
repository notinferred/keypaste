using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One type's row under Every agent's Per type: its name, its rule as its menu says it, and that menu.</summary>
/// <param name="Category">The type.</param>
/// <param name="Name">Its name as the row shows it.</param>
/// <param name="Choices">Ask every time, Allow without asking and Block.</param>
internal sealed record CategoryRow(RuledType Category, string Name, IReadOnlyList<CategoryChoice> Choices)
{
    /// <summary>The rule that holds, in its menu's words.</summary>
    internal string Held => Choices.FirstOrDefault(choice => choice.IsChosen)?.Words ?? "—";

    /// <summary>Whether the rule that holds is the type's own default, which the row notes.</summary>
    internal bool IsDefault => Choices.FirstOrDefault(choice => choice.IsChosen)?.Rule == Category.Default;

    /// <summary>The row's menu, its choices as menu rows.</summary>
    internal IReadOnlyList<AgentMenuChoice> Menu { get; init; } = [];
}
