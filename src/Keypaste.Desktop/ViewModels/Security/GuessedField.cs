using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>A custom field whose type keypaste guessed and the person has not confirmed, which an agent now gets without asking.</summary>
/// <param name="Entry">The item.</param>
/// <param name="EntryUuid">The item's UUID as hex.</param>
/// <param name="Field">The field's name.</param>
/// <param name="Type">The guessed type.</param>
/// <param name="Agents">Who gets it without asking: null for Every agent, else each agent's name.</param>
/// <param name="Projects">The projects its item is in.</param>
internal sealed record GuessedField(EntryName Entry, string EntryUuid, string Field, FieldType Type, IReadOnlyList<string?> Agents, IReadOnlyList<string> Projects)
{
    /// <summary>Every guessed field of the vault's items that its rules now release to an agent without asking, by item and then field.</summary>
    /// <param name="vault">The open vault, read under its lock.</param>
    /// <param name="entries">Its live entries.</param>
    /// <param name="rules">This computer's rules for it.</param>
    /// <returns>The fields.</returns>
    internal static IReadOnlyList<GuessedField> Scan(Vault vault, IReadOnlyList<VaultEntry> entries, AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(rules);

        // Every agent first, so a field every agent gets names it alone; then each agent this computer knows or a rule names.
        List<string?> agents = [null, .. rules.Agents.Select(agent => agent.Name).Concat(rules.Rules.Select(rule => rule.Agent).OfType<string>()).Distinct(StringComparer.Ordinal)];
        var tags = EntriesViewModel.TagsByName(vault);
        List<GuessedField> found = [];

        foreach (var entry in entries.Where(entry => entry.Uuid is not null))
        {
            // By its UUID, as two items may share a title in one folder.
            var name = EntryName.Of(entry) with { Uuid = entry.Uuid };

            if (vault.Fields(name) is not { } fields || !fields.Any(field => field.IsTypeGuessed))
            {
                continue;
            }

            var projects = ProjectTag.ProjectsOf(tags.GetValueOrDefault((entry.GroupPath, entry.Title), []));

            foreach (var field in fields.Where(field => field.IsTypeGuessed && field.Type is not null))
            {
                var type = FieldTypes.OfCustom(field.Name, entry.Kind, field.Type, field.IsProtected);
                List<string?> allowed = [.. agents.Where(agent => rules.DecideHeld(agent, entry.Uuid, field.Name, type, projects).Rule == AccessRule.Allow)];

                if (allowed.Count > 0)
                {
                    found.Add(new GuessedField(name, entry.Uuid!, field.Name, field.Type!.Value, allowed.Contains(null) ? [null] : allowed, projects));
                }
            }
        }

        return [.. found.OrderBy(field => field.Entry.Title, StringComparer.Ordinal).ThenBy(field => field.Field, StringComparer.Ordinal)];
    }
}
