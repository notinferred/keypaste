using Keypaste.Core;
using Keypaste.Core.Agents;

namespace Keypaste.Desktop.Tests;

/// <summary>Rules by type as a desktop test sets them, each change one the app makes with the person's confirmation.</summary>
internal static class TypeRuleTesting
{
    /// <summary>The rules with a type set to Allow for every agent or one.</summary>
    internal static AgentRules Allowing(this AgentRules rules, FieldType type, string? agent = null) =>
        rules.Ruling(type, AccessRule.Allow, agent);

    /// <summary>The rules with a type set to a rule, or its rule removed, for every agent or one.</summary>
    internal static AgentRules Ruling(this AgentRules rules, FieldType type, AccessRule? rule, string? agent = null) =>
        rules.Setting(new TypeRule(new RuledType(type), agent, ThisVault: false, Project: null, AccessRule.Ask), rule, confirmed: true);
}
