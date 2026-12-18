using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels;

/// <summary>A custom field whose type keypaste guessed and the person has not confirmed, which an agent now gets without asking.</summary>
/// <param name="Entry">The item.</param>
/// <param name="EntryUuid">The item's UUID as hex.</param>
/// <param name="Field">The field's name.</param>
/// <param name="Type">The guessed type.</param>
/// <param name="Agents">Who gets it without asking: null for Every agent, else each agent's name.</param>
internal sealed record GuessedField(EntryName Entry, string EntryUuid, string Field, FieldType Type, IReadOnlyList<string?> Agents)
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
                var type = FieldTypes.OfRequest(field.Name, entry.Kind, field.Type, field.IsProtected);
                List<string?> allowed = [.. agents.Where(agent => rules.Decide(agent, entry.Uuid, field.Name, type, projects).Rule == AccessRule.Allow)];

                if (allowed.Count > 0)
                {
                    found.Add(new GuessedField(name, entry.Uuid!, field.Name, field.Type!.Value, allowed.Contains(null) ? [null] : allowed));
                }
            }
        }

        return [.. found.OrderBy(field => field.Entry.Title, StringComparer.Ordinal).ThenBy(field => field.Field, StringComparer.Ordinal)];
    }
}

/// <summary>One guessed field agents now get without asking, as Security lists it, opening its item, with Confirm type.</summary>
internal sealed class GuessedFieldRow : IOpensItem
{
    internal GuessedFieldRow(RecommendationsViewModel owner, GuessedField finding)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(finding);

        Finding = finding;
        Entry = owner.Named(finding.Entry);
        Mark = owner.MarkOf(finding.EntryUuid);
        Field = EntryNameSanitizer.Sanitize(finding.Field).Text;
        OpenCommand = new RelayCommand(() => owner.Open(this));
        ConfirmTypeCommand = new AsyncRelayCommand(() => owner.ConfirmTypeAsync(this));
    }

    internal GuessedField Finding { get; }

    /// <summary>The item's title as a sentence names it.</summary>
    internal string Entry { get; }

    /// <summary>The item's group path and title, for its tooltip.</summary>
    internal string EntryPath => RecommendationsViewModel.Shown(Finding.Entry);

    /// <summary>The field's name, sanitized for display.</summary>
    internal string Field { get; }

    /// <summary>The tile Items draws for the item.</summary>
    internal Controls.ItemMark Mark { get; }

    /// <summary>What picks the tile's hue, as Items picks it: the item's UUID.</summary>
    internal Guid Hue => Guid.TryParseExact(Finding.EntryUuid, "N", out var id) ? id : Guid.Empty;

    /// <summary>The guessed type and who gets the field without asking, such as <c>Guessed text · every agent gets it without asking</c>.</summary>
    internal string Detail => $"Guessed {FieldTypes.Word(Finding.Type)} · {Who} {(Finding.Agents is [_] ? "gets" : "get")} it without asking";

    /// <summary>The button's words, naming the type it confirms.</summary>
    internal string ConfirmLabel => $"Confirm {FieldTypes.Word(Finding.Type)}";

    /// <summary>What a screen reader hears for the row.</summary>
    internal string Description => $"{Entry}, {Field}: {Detail}";

    internal RelayCommand OpenCommand { get; }

    RelayCommand IOpensItem.OpenCommand => OpenCommand;

    internal AsyncRelayCommand ConfirmTypeCommand { get; }

    private string Who => Finding.Agents is [null]
        ? "every agent"
        : string.Join(", ", Finding.Agents.Select(agent => LooseningForm.AgentShown(agent)));
}
