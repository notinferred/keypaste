using Keypaste.Core.Agents;

namespace Keypaste.Core.Tests;

/// <summary>What rules answer about an item nobody said anything of.</summary>
internal static class RuleAnswers
{
    private static readonly AccessMap _map = AccessMaps.Of("vault", [], [new MappedItem("01", new EntryName("work", "any"), [], []) { Subjects = ["FIELD"] }]);

    /// <summary>What is said to an agent, or all agents, of reading a value of a type, where values are read at all.</summary>
    internal static AccessRule Answers(this AgentRules rules, FieldType type, string? agent = null) =>
        _map.Follow(rules.Sentences.Reading().Shown()).Request(Who.Asking(agent), AccessActions.Read, "01", "FIELD", new RuledType(type))!.Decide(default).Answer;
}
