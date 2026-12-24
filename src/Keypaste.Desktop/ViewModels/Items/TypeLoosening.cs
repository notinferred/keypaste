using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The one check of a field's type before this computer records it for agents: whether they would get more than by the type that decides the
/// field now, and the sheet that asks first.
/// </summary>
internal static class TypeLoosening
{
    /// <summary>The type this computer's app recorded for a field, which agents get it as while a looser one set elsewhere waits; null when none is.</summary>
    /// <param name="session">The vault.</param>
    /// <param name="item">The item's UUID as hex, or null when it has none.</param>
    /// <param name="field">The field's name.</param>
    internal static FieldType? HeldFor(AppVaultSession session, string? item, string field)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (item is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var read = session.Read();
            return read.Vault is { } vault ? session.ReadAgentRules(vault).ConfirmedFor(item, field) : null;
        }
        catch (VaultException)
        {
            return null;
        }
    }

    /// <summary>The type agents get a field as now, when recording another gives them more; null when it does not.</summary>
    /// <param name="session">The vault.</param>
    /// <param name="item">The item's UUID as hex, or null when it has none.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="has">The type the field has, which a stricter one held on this computer decides over.</param>
    /// <param name="to">The type to record.</param>
    internal static FieldType? From(AppVaultSession session, string? item, string field, FieldType has, FieldType to)
    {
        var decides = HeldFor(session, item, field) is { } held ? FieldTypes.Stricter(has, held) : has;
        return Loosens(decides, to) ? decides : null;
    }

    /// <summary>The rules' sheet for type changes that give agents more, naming what they then get.</summary>
    /// <param name="session">The vault, whose rules say what agents get.</param>
    /// <param name="projects">The projects the item is in.</param>
    /// <param name="changes">Each field, the type that decides it now and the one to record.</param>
    /// <param name="confirm">Makes the changes.</param>
    /// <param name="cancel">Keeps the types.</param>
    internal static LooseningForm Ask(AppVaultSession session, IReadOnlyList<string> projects, IReadOnlyList<(string Field, FieldType From, FieldType To)> changes, ICommand confirm, ICommand cancel)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(changes);

        AgentRules? rules = null;

        try
        {
            using var read = session.Read();
            rules = read.Vault is { } vault ? session.ReadAgentRules(vault) : null;
        }
        catch (VaultException)
        {
            // Said by the defaults when the rules can't be read.
        }

        var first = changes[0];
        return new LooseningForm(
            changes.Count == 1
                ? UseText.ChangeFieldType(EntryNameSanitizer.Sanitize(first.Field).Text, FieldTypeWords.Name(first.To))
                : UseText.ChangeFieldsTypes(changes.Count),
            string.Join(" ", changes.Select(change => GetsAfter(rules, projects, change))),
            [.. changes.Select(change => new LooseningFact(EntryNameSanitizer.Sanitize(change.Field).Text, $"{FieldTypeWords.Name(change.From)} → {FieldTypeWords.Name(change.To)}"))],
            changes.Count == 1 ? UseText.MakeIt(FieldTypeWords.Name(first.To)) : Strings.ChangeTypes,
            Strings.ChangeTheTypeBackToGiveLess,
            confirm,
            cancel);
    }

    /// <summary>
    /// Whether a field going from one type to another gives agents more: a type less strict, or one that leaves a Private key, a Passkey or a
    /// one-time code, whose stored value no rule for every type releases.
    /// </summary>
    private static bool Loosens(FieldType from, FieldType to) =>
        from != to && (FieldTypes.Strictness(to) < FieldTypes.Strictness(from) || from is FieldType.PrivateKey or FieldType.Passkey or FieldType.OneTimeCode);

    /// <summary>What agents get from a field once it has its new type, naming the agent the rules give the most.</summary>
    private static string GetsAfter(AgentRules? rules, IReadOnlyList<string> projects, (string Field, FieldType From, FieldType To) change)
    {
        var target = new RuledType(change.To);
        var (decided, agent) = rules?.LoosestFor(target, projects) ?? (new DecidedRule(target.Default, RuleLevel.Default, target, target.Release), null);
        var who = agent is { } named ? EntryNameSanitizer.Sanitize(named, AgentNames.MaximumLength).Text : Strings.EveryAgentInASentence;
        var field = EntryNameSanitizer.Sanitize(change.Field).Text;

        return decided.Rule switch
        {
            AccessRule.Allow => UseText.AsTypeGetsWithoutAsking(FieldTypeWords.Name(change.To), who, field, FieldTypes.Gives(decided.Release)),
            AccessRule.Ask => UseText.AsTypeIsAsked(FieldTypeWords.Name(change.To), who, field, FieldTypes.Gives(decided.Release)),
            _ => UseText.AsTypeAgentsDontGet(FieldTypeWords.Name(change.To), field),
        };
    }
}
