using System.Windows.Input;
using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One type's menu under Per type…, kept across reads so the keyboard stays on its button.</summary>
internal sealed partial class KindRule : ObservableObject
{
    internal KindRule(RuledType category, string name, ICommand choose)
    {
        Category = category;
        Name = name;
        Choices = [.. new AccessRule?[] { null, AccessRule.Ask, AccessRule.Allow, AccessRule.Block }.Select(rule => new RuleChoice(category, rule, command: choose))];
    }

    internal RuledType Category { get; }

    /// <summary>The type as its row names it.</summary>
    internal string Name { get; }

    /// <summary>The default, marked, then Ask every time, Allow without asking and Block.</summary>
    internal IReadOnlyList<RuleChoice> Choices { get; }

    /// <summary>What its button says: the entry that holds.</summary>
    [ObservableProperty]
    internal partial string Held { get; set; } = string.Empty;
}
