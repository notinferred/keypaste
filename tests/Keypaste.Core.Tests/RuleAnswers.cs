using Keypaste.Core.Agents;

namespace Keypaste.Core.Tests;

/// <summary>What rules answer about an item nobody said anything of.</summary>
internal static class RuleAnswers
{
    private static readonly AccessMap _map = AccessMaps.Of("vault", [], [new MappedItem("01", new EntryName("work", "any"), [], []) { Subjects = ["FIELD"] }]);

    /// <summary>What an agent, or all agents, get when they ask to read a value of a type.</summary>
    internal static AccessRule Answers(this AgentRules rules, FieldType type, string? agent = null) =>
        _map.Follow(rules.Sentences).Request(Who.Asking(agent), AccessActions.Read, "01", "FIELD", new RuledType(type))!.Decide(default).Answer;
}
