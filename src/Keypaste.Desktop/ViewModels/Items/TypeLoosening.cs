using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>A type for a field that gives agents more than the type that decides it now, checked before this computer records it.</summary>
/// <param name="Field">The field's name.</param>
/// <param name="From">The type that decides it now.</param>
/// <param name="To">The type to record.</param>
/// <param name="Most">Who gets the most by it, and what.</param>
internal sealed record TypeLoosening(string Field, FieldType From, FieldType To, AgentGain Most)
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

    /// <summary>What recording another type for a field gives agents; null when nobody gets more.</summary>
    /// <param name="session">The vault.</param>
    /// <param name="item">The item's UUID as hex, or null when it has none.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="has">The type the field has, which a stricter one held on this computer decides over.</param>
    /// <param name="to">The type to record.</param>
    internal static TypeLoosening? Of(AppVaultSession session, string? item, string field, FieldType has, FieldType to)
    {
        var from = HeldFor(session, item, field) is { } held ? FieldTypes.Stricter(has, held) : has;

        if (item is not { Length: > 0 })
        {
            return null;
        }

        using var read = session.Read();
        return read.Vault is { } vault && session.ReadAccess(vault) is { } access
            && AgentGain.ByType(access, item, field, from, to, session.Clock.GetUtcNow()).MinBy(gain => gain.After == AccessRule.Allow ? 0 : 1) is { } most
            ? new TypeLoosening(field, from, to, most)
            : null;
    }

    /// <summary>The sheet for type changes that give agents more, naming what they then get.</summary>
    /// <param name="changes">Each change.</param>
    /// <param name="confirm">Makes the changes.</param>
    /// <param name="cancel">Keeps the types.</param>
    internal static LooseningForm Ask(IReadOnlyList<TypeLoosening> changes, ICommand confirm, ICommand cancel)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var first = changes[0];
        return new LooseningForm(
            changes.Count == 1
                ? UseText.ChangeFieldType(EntryNameSanitizer.Sanitize(first.Field).Text, FieldTypeWords.Name(first.To))
                : UseText.ChangeFieldsTypes(changes.Count),
            string.Join(" ", changes.Select(change => change.GetsAfter())),
            [.. changes.Select(change => new LooseningFact(EntryNameSanitizer.Sanitize(change.Field).Text, $"{FieldTypeWords.Name(change.From)} → {FieldTypeWords.Name(change.To)}"))],
            changes.Count == 1 ? UseText.MakeIt(FieldTypeWords.Name(first.To)) : Strings.ChangeTypes,
            Strings.ChangeTheTypeBackToGiveLess,
            confirm,
            cancel);
    }

    /// <summary>What agents get from the field once it has its new type.</summary>
    private string GetsAfter()
    {
        var who = Most.Who.Name is { } named ? EntryNameSanitizer.Sanitize(named, AgentNames.MaximumLength).Text : Strings.EveryAgentInASentence;
        var shown = EntryNameSanitizer.Sanitize(Field).Text;
        var gives = FieldTypes.Gives(new RuledType(To).Release);

        return Most.After == AccessRule.Allow
            ? UseText.AsTypeGetsWithoutAsking(FieldTypeWords.Name(To), who, shown, gives)
            : UseText.AsTypeIsAsked(FieldTypeWords.Name(To), who, shown, gives);
    }
}
