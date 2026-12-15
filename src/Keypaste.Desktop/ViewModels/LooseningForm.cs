using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One fact a loosening confirmation names about what changes, such as its agent or its project.</summary>
/// <param name="Name">What the fact is.</param>
/// <param name="Value">Its value, every name in it sanitized.</param>
internal sealed record LooseningFact(string Name, string Value);

/// <summary>
/// A change that gives agents more, put to the person as DESIGN's Confirmation form: a title naming the action, one boxed statement saying
/// exactly what it allows, the affected things, Cancel as the default and a button named for the action.
/// </summary>
/// <param name="Title">The action, asked.</param>
/// <param name="Statement">Exactly what it allows.</param>
/// <param name="Facts">What it covers: the rule's type, agent, vault and project; empty for a switch.</param>
/// <param name="Action">The confirming button's words.</param>
/// <param name="Caption">Where the person undoes it.</param>
/// <param name="Confirm">Makes the change.</param>
/// <param name="Cancel">Drops it, leaving the rules as they are.</param>
internal sealed record LooseningForm(string Title, string Statement, IReadOnlyList<LooseningFact> Facts, string Action, string Caption, ICommand Confirm, ICommand Cancel)
{
    internal bool HasFacts => Facts.Count > 0;

    /// <summary>The rule's type, agent, vault, project and answer, as the form lists them.</summary>
    /// <param name="scope">The rule's scope.</param>
    /// <param name="rule">The rule, or null for the rule removed.</param>
    /// <returns>The facts.</returns>
    internal static IReadOnlyList<LooseningFact> FactsOf(TypeRule scope, AccessRule? rule)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return
        [
            new(Strings.FieldType, scope.Type is { } type ? Capitalized(type.Shown) : "Every type"),
            new("Agent", AgentShown(scope.Agent)),
            new("Vault", scope.ThisVault ? "This vault" : "Every vault"),
            new("Project", scope.Project is { } project ? EntryNameSanitizer.Sanitize(project).Text : "Every project"),
            new("Rule", rule switch
            {
                AccessRule.Allow => Strings.AllowWithoutAsking,
                AccessRule.Block => Strings.Block,
                AccessRule.Ask => Strings.AskEveryTime,
                _ => "Removed, so a broader rule or the default decides",
            }),
        ];
    }

    /// <summary>What a loosening allows, and for a setup key, a Private key or a Passkey that a rule naming it releases the stored value itself.</summary>
    /// <param name="scope">The rule's scope.</param>
    /// <param name="allows">What the rules say it allows.</param>
    /// <returns>The statement.</returns>
    internal static string StatementOf(TypeRule scope, string allows)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return scope.Type is { NamedOnly: true } named ? $"{allows} {RawValue(named)}" : allows;
    }

    /// <summary>What a rule naming a target only a named rule loosens releases: the raw value, not a code or nothing.</summary>
    /// <param name="target">The target.</param>
    /// <returns>One sentence.</returns>
    internal static string RawValue(RuledType target) => target.SetupKey
        ? "This releases the raw setup key, from which every future code can be made, not only the current code."
        : $"This releases the raw {target.One} itself, which no rule for every type ever gives.";

    /// <summary>The form's title for a rule's change.</summary>
    /// <param name="scope">The rule's scope.</param>
    /// <param name="rule">The rule, or null for the rule removed.</param>
    /// <returns>The action, asked.</returns>
    internal static string TitleOf(TypeRule scope, AccessRule? rule)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var who = AgentShown(scope.Agent);
        var shown = scope.Type?.Shown ?? "every type of value";
        var where = $"{(scope.Project is { } project ? $" in project {Sanitized(project)}" : string.Empty)}{(scope.ThisVault ? " in this vault" : string.Empty)}";
        return rule switch
        {
            AccessRule.Allow => $"Allow {who} to get {shown} without asking{where}?",
            AccessRule.Ask => $"Let {who} ask for {shown}{where}?",
            AccessRule.Block => $"Block {shown} for {who}{where}?",
            _ => $"Remove the rule for {Sanitized(scope.Scope)}?",
        };
    }

    /// <summary>An agent's name as a form shows it, or Every agent.</summary>
    internal static string AgentShown(string? agent) => agent is null ? "Every agent" : EntryNameSanitizer.Sanitize(agent, AgentNames.MaximumLength).Text;

    private static string Sanitized(string text) => EntryNameSanitizer.Sanitize(text).Text;

    private static string Capitalized(string shown) => char.ToUpperInvariant(shown[0]) + shown[1..];
}
