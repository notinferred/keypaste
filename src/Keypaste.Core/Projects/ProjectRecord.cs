using System.Buffers;
using System.Text.Json;

namespace Keypaste.Core.Projects;

/// <summary>The random IDs keypaste gives a project, its stages and its variables, so a reference keeps finding a value after a rename.</summary>
public static class ProjectIds
{
    /// <summary>How many characters keypaste writes in an ID.</summary>
    public const int Length = 8;

    // Lowercase letters and digits without l, o, 0 and 1, which read alike: 32 symbols, so 8 of them are 40 random bits.
    private const string _alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>Whether a text can be an ID: 6 to 16 lowercase ASCII letters and digits, so a later release may write longer ones.</summary>
    /// <param name="id">The text.</param>
    /// <returns>True for a well-formed ID.</returns>
    public static bool IsValid(string? id) =>
        id is { Length: >= 6 and <= 16 } && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9'));

    /// <summary>A new ID from the system's random generator, none of <paramref name="taken"/>, which it joins.</summary>
    internal static string New(ISet<string> taken)
    {
        string id;

        do
        {
            id = RandomNumberGenerator.GetString(_alphabet, Length);
        }
        while (!taken.Add(id));

        return id;
    }
}

/// <summary>One stage of a project as its record names it.</summary>
/// <param name="Id">The stage's ID.</param>
/// <param name="Name">The stage's name, as its tags spell it.</param>
public sealed record ProjectStageId(string Id, string Name);

/// <summary>One variable as its record names it: the item and the field that hold its value.</summary>
/// <param name="Id">The variable's ID, which a reference's <c>?id=</c> carries.</param>
/// <param name="Item">The item's UUID, as <see cref="VaultEntry.Uuid"/> spells it.</param>
/// <param name="Field">The field holding the value, which is the variable's name.</param>
public sealed record ProjectVariableId(string Id, string Item, string Field)
{
    /// <summary>Whether this names one item's field.</summary>
    internal bool Names(string item, string field) =>
        string.Equals(Item, item, StringComparison.OrdinalIgnoreCase) && string.Equals(Field, field, StringComparison.Ordinal);
}

/// <summary>The person's pick of which item answers for a variable in one stage, where two items hold it with different values.</summary>
/// <param name="Stage">The stage's ID.</param>
/// <param name="Variable">The ID of the variable that wins: one item's field.</param>
public sealed record ProjectPick(string Stage, string Variable);

/// <summary>One item a deletion took from one stage of its project; both empty in the row that says an empty project was deleted.</summary>
/// <param name="Deletion">The deletion's ID.</param>
/// <param name="Stage">The stage's ID.</param>
/// <param name="Item">The item's UUID as hex, lower-case.</param>
internal sealed record RetiredItem(string Deletion, string Stage, string Item);

/// <summary>A project's record: its ID, its name, and the IDs of its stages and variables.</summary>
/// <param name="Id">The project's ID.</param>
/// <param name="Name">The project's name, as its tags spell it.</param>
/// <param name="Stages">Each stage the record has given an ID.</param>
/// <param name="Variables">Each variable the record has given an ID.</param>
public sealed record ProjectRecord(string Id, string Name, IReadOnlyList<ProjectStageId> Stages, IReadOnlyList<ProjectVariableId> Variables)
{
    /// <summary>The record entry's UUID, or null for a record not written yet.</summary>
    internal Guid? Entry { get; init; }

    /// <summary>When the record entry was created, which orders two records of one project.</summary>
    internal DateTime Created { get; init; }

    /// <summary>The IDs of variables removed from the project, kept so a reference carrying one is refused rather than resolved by its name.</summary>
    public IReadOnlyList<string> Removed { get; init; } = [];

    /// <summary>The names the project had before a rename, so a reference spelling one still follows its IDs here.</summary>
    public IReadOnlyList<string> Formerly { get; init; } = [];

    /// <summary>
    /// What each deletion of the project took from which of its stages, oldest first. The record and its IDs outlive the project, so these
    /// tell one made again under its name from the one before.
    /// </summary>
    internal IReadOnlyList<RetiredItem> Retired { get; init; } = [];

    /// <summary>The project's last deletion, which every one made under the name since has in common; null before the first.</summary>
    internal string? Life => Retired.Count > 0 ? Retired[^1].Deletion : null;

    /// <summary>Each stage's picks between two items holding one variable with different values.</summary>
    public IReadOnlyList<ProjectPick> Picks { get; init; } = [];

    /// <summary>The ID the record gives one item's field, or null.</summary>
    /// <param name="item">The item's UUID.</param>
    /// <param name="field">The field.</param>
    /// <returns>The variable's ID, or null when the record names no such variable.</returns>
    public string? VariableId(string? item, string field) =>
        item is null ? null : Variables.FirstOrDefault(variable => variable.Names(item, field))?.Id;
}

/// <summary>A project record entry as the vault holds it: its UUID, its creation time and its <c>keypaste.</c> fields.</summary>
internal sealed record StoredProjectRecord(Guid Entry, DateTime Created, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>The <c>keypaste.</c> fields of each of the entry's history versions, which hold IDs a merge of two edits may have dropped.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> History { get; init; } = [];
}

/// <summary>What a variable ID answers to in one vault.</summary>
internal enum VariableLookupKind
{
    /// <summary>No record in this vault knows the ID, as for a file written against another vault.</summary>
    Unknown = 0,

    /// <summary>The ID names one variable whose item and field are there.</summary>
    Found = 1,

    /// <summary>A record knows the ID but its variable is gone, ambiguous or in another project.</summary>
    Refused = 2,
}

/// <summary>Where a variable ID leads: the project and name it answers to now, or why it leads nowhere.</summary>
internal sealed record VariableLookup(VariableLookupKind Kind, string? Project = null, string? Key = null, string? Refusal = null);

/// <summary>What <see cref="ProjectRecords.Ensure"/> did.</summary>
/// <param name="Record">The project's record, or null for a project no item is tagged into.</param>
/// <param name="Changed">Whether the record was created or gained an ID, a change for the caller to save.</param>
public sealed record ProjectRecordUpdate(ProjectRecord? Record, bool Changed);

/// <summary>What a record names that the vault no longer answers clearly, left as it is for the person to settle.</summary>
public enum ProjectRecordFindingKind
{
    /// <summary>A variable's field is gone from its item, and no single new field on the item takes its place.</summary>
    VariableUnmatched = 0,

    /// <summary>No item is tagged into the record's project any longer, and its variables' items are tagged into no single other project.</summary>
    ProjectUnmatched = 1,
}

/// <summary>One thing a project record names that keypaste did not match back on its own.</summary>
/// <param name="Kind">What is unclear.</param>
/// <param name="Project">The project as the record names it.</param>
/// <param name="VariableId">The variable's ID, for <see cref="ProjectRecordFindingKind.VariableUnmatched"/>.</param>
/// <param name="Name">The variable's field, or the project's name, as the record names it.</param>
/// <param name="Candidates">What it could have become: the item's new fields, or the projects its items are tagged into.</param>
public sealed record ProjectRecordFinding(ProjectRecordFindingKind Kind, string Project, string? VariableId, string Name, IReadOnlyList<string> Candidates)
{
    /// <summary>The finding in one sentence a front end can show; names are sanitized and no value appears.</summary>
    public string Text
    {
        get
        {
            var project = EntryNameSanitizer.Sanitize(Project).Text;
            var candidates = string.Join(", ", Candidates.Select(candidate => EntryNameSanitizer.Sanitize(candidate).Text));

            return Kind == ProjectRecordFindingKind.ProjectUnmatched
                ? $"No item is tagged into {project} any longer" + (Candidates.Count == 0 ? "." : $"; its items are now in {candidates}.")
                : $"{EntryNameSanitizer.Sanitize(Name).Text} in {project} is no longer on its item" +
                  (Candidates.Count == 0 ? "." : $"; it may now be {candidates}.");
        }
    }
}

/// <summary>
/// Each project's record: one entry per project in <see cref="ReservedGroups.Projects"/>, holding the project's ID and name and the
/// IDs of its stages and variables, each variable naming the item UUID and field that hold it.
/// </summary>
/// <remarks>
/// <para>
/// An item per project, not the database's custom data, because KeePassXC's merge keeps both sides' items and the newer copy of an
/// item both changed, where it keeps one side's database custom data whole (S-0001a). Tags still decide which items are in a project.
/// </para>
/// <para>
/// A record is made the first time something writes one of the project's references, never at unlock, so an unlock adds no save.
/// A rename in keypaste keeps the IDs; a field or project renamed in another app is matched back when the vault opens, in memory,
/// and saved with the next save; what cannot be matched clearly is left and listed by <see cref="Findings"/>.
/// </para>
/// <para>
/// Two copies that each made a record for one project before they synced keep both entries. Every record of one name is one
/// project: the oldest, by creation time and then entry UUID, is its primary, and the others' project and variable IDs answer too.
/// </para>
/// </remarks>
public static class ProjectRecords
{
    /// <summary>The prefix of every field keypaste reads on a record.</summary>
    internal const string FieldPrefix = "keypaste.";

    /// <summary>The project's ID; an entry holding it is a record.</summary>
    internal const string IdField = "keypaste.project";

    /// <summary>The project's name.</summary>
    internal const string NameField = "keypaste.name";

    /// <summary>The stages as JSON, <c>[{"id":"…","name":"dev"}]</c>.</summary>
    internal const string StagesField = "keypaste.stages";

    /// <summary>The variables as JSON, <c>[{"id":"…","item":"&lt;UUID&gt;","field":"KEY"}]</c>.</summary>
    internal const string VariablesField = "keypaste.variables";

    /// <summary>The IDs of variables removed from the project, as a JSON list of strings.</summary>
    internal const string RemovedField = "keypaste.removed";

    /// <summary>The project's former names, as a JSON list of strings.</summary>
    internal const string FormerlyField = "keypaste.formerly";

    /// <summary>The person's picks as JSON, <c>[{"stage":"&lt;stage ID&gt;","variable":"&lt;variable ID&gt;"}]</c>.</summary>
    internal const string PicksField = "keypaste.picks";

    /// <summary>The project's deletions as JSON, <c>[{"id":"&lt;deletion ID&gt;","stage":"&lt;stage ID&gt;","item":"&lt;UUID&gt;"}]</c>.</summary>
    internal const string RetiredField = "keypaste.retired";

    /// <summary>Every project record in the vault, oldest first; a record keypaste cannot read is skipped.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>The records.</returns>
    public static IReadOnlyList<ProjectRecord> Read(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return Parse(vault.ReadProjectRecords());
    }

    /// <summary>A project's primary record: the oldest of those naming it, since two copies that each made one keep both.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <returns>The record, or null when the project has none yet.</returns>
    public static ProjectRecord? Find(Vault vault, string project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return Find(Read(vault), project);
    }

    /// <summary>The primary record of the project one of its records' IDs names, so an ID another copy gave the project is accepted too.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="projectId">A project ID, the primary's or another record's of the same project.</param>
    /// <returns>The project's primary record, or null when no record holds the ID.</returns>
    public static ProjectRecord? FindById(Vault vault, string projectId)
    {
        ArgumentNullException.ThrowIfNull(projectId);

        return FindById(Read(vault), projectId);
    }

    /// <summary>
    /// Gives the project, each of its stages and each of its variables an ID where none of its records has one, making the record the
    /// first time; IDs already given stay. The caller saves.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <returns>The primary record and whether it changed; no record for a project no item is tagged into.</returns>
    public static ProjectRecordUpdate Ensure(Vault vault, string project) => GiveIds(vault, project, evenEmpty: false, namedStage: null);

    /// <summary>
    /// The same for a place a sentence about access names, which gets its IDs even with no key in it: a yes is about a project's ID, and is
    /// not given for one that has none. The caller saves.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage, or null for the whole project.</param>
    /// <returns>The primary record and whether it changed.</returns>
    public static ProjectRecordUpdate EnsurePlace(Vault vault, string project, string? stage) => GiveIds(vault, project, evenEmpty: true, stage);

    private static ProjectRecordUpdate GiveIds(Vault vault, string project, bool evenEmpty, string? namedStage)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        var snapshot = vault.ReadEnvSnapshot();
        var records = Parse(snapshot.Records);
        var group = Group(records, project);
        var current = group.Count > 0 ? group[0] : null;
        var (stages, variables) = Members(snapshot.Entries, project);

        if (current is null && stages.Count == 0 && !evenEmpty)
        {
            return new ProjectRecordUpdate(null, false);
        }

        var taken = new HashSet<string>(records.SelectMany(IdsOf), StringComparer.Ordinal);
        var record = current ?? new ProjectRecord(ProjectIds.New(taken), project, [], []);
        var updated = record with
        {
            Stages =
            [
                .. record.Stages,
                .. stages.Concat(namedStage is null ? [] : [namedStage]).Distinct(StringComparer.Ordinal)
                    .Where(stage => FindStageByName(group, stage) is null)
                    .Select(stage => new ProjectStageId(ProjectIds.New(taken), stage)),
            ],
            Variables =
            [
                .. record.Variables,
                .. variables.Where(variable => !group.Any(held => held.Variables.Any(named => named.Names(variable.Item, variable.Field))))
                    .Select(variable => new ProjectVariableId(ProjectIds.New(taken), variable.Item, variable.Field)),
            ],
        };

        if (current is not null && updated.Stages.Count == current.Stages.Count && updated.Variables.Count == current.Variables.Count)
        {
            return new ProjectRecordUpdate(current, false);
        }

        vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));
        return new ProjectRecordUpdate(updated, true);
    }

    /// <summary>
    /// Writes that a project is being deleted into each of its records, which stay so that references keep their IDs: what was allowed for it
    /// ends, what was refused stays on the items it had, and one made again under its name is another. Called before its items change;
    /// <see cref="ProjectDeletion.TryApply"/> does it for every project, an empty one too. The caller saves.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <returns>Whether it had a record.</returns>
    public static bool Retire(Vault vault, string project)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        if (Find(vault, project) is null)
        {
            return false;
        }

        Ensure(vault, project);
        var records = Read(vault);
        var group = Group(records, project);
        var deletion = ProjectIds.New(new HashSet<string>(records.SelectMany(IdsOf).Concat(records.SelectMany(record => record.Retired).Select(row => row.Deletion)), StringComparer.Ordinal));
        List<(string Stage, string Item)> items =
        [
            .. from entry in vault.ReadEnvSnapshot().Entries
               where entry.Uuid is not null && !entry.IsInReservedGroup
               from membership in entry.Memberships
               where string.Equals(membership.Project, project, StringComparison.Ordinal)
               select (membership.Environment, entry.Uuid),
        ];

        foreach (var record in group)
        {
            vault.WriteProjectRecord(record.Entry, record.Name, Encode(Retiring(record, group, deletion, items)));
        }

        return true;
    }

    /// <summary>A record once a deletion took its project's items, each by the name of its stage, which is written by every ID the project's records give that name.</summary>
    internal static ProjectRecord Retiring(ProjectRecord record, IReadOnlyList<ProjectRecord> records, string deletion, IEnumerable<(string Stage, string Item)> items) => record with
    {
        Retired =
        [
            .. record.Retired,
            new RetiredItem(deletion, string.Empty, string.Empty),
            .. from item in items
               from stage in records.SelectMany(held => held.Stages).Where(stage => string.Equals(stage.Name, item.Stage, StringComparison.Ordinal)).Select(stage => stage.Id).Distinct(StringComparer.Ordinal)
               select new RetiredItem(deletion, stage, item.Item.ToLowerInvariant()),
        ],
    };

    /// <summary>What each project record names that the vault no longer answers clearly, for a front end to list.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>Each finding, by project and then by variable.</returns>
    public static IReadOnlyList<ProjectRecordFinding> Findings(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var snapshot = vault.ReadEnvSnapshot();
        return Plan(Parse(snapshot.Records), snapshot.Entries).Findings;
    }

    /// <summary>
    /// Records the person's pick of the item whose field answers for a variable in one stage, where two items hold it with different
    /// values, giving the project, the stage and the variable IDs first where they have none; it replaces any earlier pick of that
    /// variable in that stage. The caller saves.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="item">The item that wins.</param>
    /// <param name="field">Its field, the variable's name.</param>
    /// <returns>Whether the pick was recorded; false when the item is not in the project or the record cannot name it.</returns>
    public static bool Pick(Vault vault, string project, string stage, EntryName item, string field)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(field);

        // Read again after Ensure, so a record it just made is written in place rather than made twice.
        if (Ensure(vault, project).Record is null || Find(vault, project) is not { } record || vault.Find(item)?.Uuid is not { } uuid)
        {
            return false;
        }

        var stageId = record.Stages.FirstOrDefault(held => string.Equals(held.Name, stage, StringComparison.Ordinal))?.Id;
        var variableId = record.VariableId(uuid, field);

        if (stageId is null || variableId is null)
        {
            return false;
        }

        // Every other variable of the same name keeps no pick in this stage, so exactly one item answers.
        var sameName = record.Variables.Where(variable => string.Equals(variable.Field, field, StringComparison.Ordinal)).Select(variable => variable.Id).ToHashSet(StringComparer.Ordinal);
        var updated = record with
        {
            Picks = [.. record.Picks.Where(pick => !(string.Equals(pick.Stage, stageId, StringComparison.Ordinal) && sameName.Contains(pick.Variable))), new ProjectPick(stageId, variableId)],
        };

        return vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated)) || updated.Picks.SequenceEqual(record.Picks);
    }

    /// <summary>Records the person's pick of one of a clash's holders, as <see cref="Pick(Vault, string, string, EntryName, string)"/> does. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="clash">The clash.</param>
    /// <param name="holder">The index of the holder picked.</param>
    /// <returns>Whether the pick was recorded.</returns>
    public static bool Pick(Vault vault, EnvClash clash, int holder)
    {
        ArgumentNullException.ThrowIfNull(clash);

        var chosen = clash.Holders[holder];
        return Pick(vault, clash.Project, clash.Stage, chosen.Source.Entry with { Uuid = chosen.Item.Length > 0 ? chosen.Item : null }, chosen.Source.Field);
    }

    /// <summary>The item UUID and field a project's records pick for a variable in one stage, the primary's first, or null.</summary>
    /// <param name="records">The vault's records, parsed.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="field">The variable's name.</param>
    /// <returns>The picked item's UUID and field, or null when nobody picked.</returns>
    internal static (string Item, string Field)? Picked(IReadOnlyList<ProjectRecord> records, string project, string stage, string field)
    {
        foreach (var record in Group(records, project))
        {
            var stageIds = record.Stages.Where(held => string.Equals(held.Name, stage, StringComparison.Ordinal)).Select(held => held.Id).ToHashSet(StringComparer.Ordinal);

            foreach (var pick in record.Picks.Where(pick => stageIds.Contains(pick.Stage)))
            {
                if (record.Variables.FirstOrDefault(variable => string.Equals(variable.Id, pick.Variable, StringComparison.Ordinal)) is { } variable
                    && string.Equals(variable.Field, field, StringComparison.Ordinal))
                {
                    return (variable.Item, variable.Field);
                }
            }
        }

        return null;
    }

    /// <summary>Gives every record of <paramref name="project"/> its new name, keeping its IDs and the old name among its former ones.</summary>
    /// <returns>Whether a record changed.</returns>
    internal static bool Rename(Vault vault, string project, string renamed)
    {
        var changed = false;

        foreach (var record in Read(vault).Where(record => string.Equals(record.Name, project, StringComparison.Ordinal)))
        {
            var updated = Renamed(record, renamed);
            changed |= vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));
        }

        return changed;
    }

    /// <summary>Gives a stage of <paramref name="project"/> its new name in every record of the project, keeping its ID.</summary>
    /// <returns>Whether a record changed.</returns>
    internal static bool RenameStage(Vault vault, string project, string stage, string renamed)
    {
        var changed = false;

        foreach (var record in Read(vault).Where(record => string.Equals(record.Name, project, StringComparison.Ordinal)
            && record.Stages.Any(held => string.Equals(held.Name, stage, StringComparison.Ordinal) || string.Equals(held.Name, renamed, StringComparison.Ordinal))))
        {
            var updated = record with { Stages = Renaming(record.Stages, stage, renamed) };
            changed |= vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));
        }

        return changed;
    }

    /// <summary>The stages once one is renamed. One that had the new name before, which has no items, goes with its ID, so nothing said of it passes to this one.</summary>
    internal static IReadOnlyList<ProjectStageId> Renaming(IReadOnlyList<ProjectStageId> stages, string stage, string renamed) =>
    [
        .. stages.Where(held => !string.Equals(held.Name, renamed, StringComparison.Ordinal))
            .Select(held => string.Equals(held.Name, stage, StringComparison.Ordinal) ? held with { Name = renamed } : held),
    ];

    /// <summary>
    /// Follows an edit of one item's fields in every record: a renamed field keeps its variable's ID under the new name, and a removed
    /// one leaves the records with its ID kept as removed, since the person removed it.
    /// </summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="item">The item's UUID.</param>
    /// <param name="renames">Each field edited, from its old name to its new one, or to null for a removal.</param>
    /// <param name="write">Writes one record, as <see cref="Vault.WriteProjectRecord"/> does.</param>
    internal static void FollowFieldEdits(
        IReadOnlyList<StoredProjectRecord> stored, string item, IReadOnlyList<(string From, string? To)> renames, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        foreach (var record in Parse(stored))
        {
            List<ProjectVariableId> variables = [];
            List<string> removed = [.. record.Removed];

            foreach (var variable in record.Variables)
            {
                var edit = renames.FirstOrDefault(rename => variable.Names(item, rename.From));

                if (edit.From is null)
                {
                    variables.Add(variable);
                }
                else if (edit.To is { } to)
                {
                    variables.Add(variable with { Field = to });
                }
                else if (!removed.Contains(variable.Id, StringComparer.Ordinal))
                {
                    removed.Add(variable.Id);
                }
            }

            if (!variables.SequenceEqual(record.Variables))
            {
                var updated = record with { Variables = variables, Removed = removed };
                write(updated.Entry, updated.Name, Encode(updated));
            }
        }
    }

    /// <summary>Points each variable the vault upgrade moved from a home item at its own item in every record, keeping its ID.</summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="moved">The variables moved.</param>
    /// <param name="write">Writes one record, as <see cref="Vault.WriteProjectRecord"/> does.</param>
    internal static void FollowSplit(
        IReadOnlyList<StoredProjectRecord> stored, IReadOnlyList<Upgrades.SplitVariable> moved, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        foreach (var record in Parse(stored))
        {
            List<ProjectVariableId> variables =
                [.. record.Variables.Select(variable => moved.FirstOrDefault(split => split.Moves(variable)) is { Own.Uuid: { } item } ? variable with { Item = item } : variable)];

            if (!variables.SequenceEqual(record.Variables))
            {
                var updated = record with { Variables = variables };
                write(updated.Entry, updated.Name, Encode(updated));
            }
        }
    }

    /// <summary>
    /// Writes, as the vault opens, the variables a merge of two edits dropped that its history still holds (<see cref="Restore"/>)
    /// and every match <see cref="Plan"/> finds clear; nothing when there is neither.
    /// </summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="entries">The vault's live entries.</param>
    /// <param name="write">Writes one record.</param>
    internal static void Repair(
        IReadOnlyList<StoredProjectRecord> stored, Func<IReadOnlyList<EnvEntry>> entries, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        if (stored.Count == 0)
        {
            return;
        }

        var live = entries();
        var records = Parse(stored);
        var restored = Restore(stored, records, live);
        Dictionary<Guid, ProjectRecord> changed = [];

        foreach (var (record, before) in restored.Zip(records).Where(pair => !ReferenceEquals(pair.First, pair.Second)))
        {
            changed[before.Entry!.Value] = record;
        }

        foreach (var record in Plan(restored, live).Repaired)
        {
            changed[record.Entry!.Value] = record;
        }

        foreach (var record in changed.Values)
        {
            write(record.Entry, record.Name, Encode(record));
        }
    }

    /// <summary>
    /// Each record with what its history versions hold that a merge dropped: a variable whose ID no record holds now and whose item,
    /// still tagged into the project, still has its field; an ID kept as removed; and a former name. The rest stays as it is.
    /// </summary>
    /// <remarks>
    /// KeePassXC's merge of a record both copies changed keeps the newer copy and puts the older in its history, so a variable only
    /// the older copy gave an ID would otherwise lose it.
    /// </remarks>
    internal static IReadOnlyList<ProjectRecord> Restore(IReadOnlyList<StoredProjectRecord> stored, IReadOnlyList<ProjectRecord> records, IReadOnlyList<EnvEntry> entries)
    {
        var live = Live(entries);
        var used = records.SelectMany(IdsOf).Concat(records.SelectMany(record => record.Removed)).ToHashSet(StringComparer.Ordinal);
        var current = records.SelectMany(record => record.Variables).Select(variable => variable.Id).ToHashSet(StringComparer.Ordinal);
        List<ProjectRecord> restored = [];

        foreach (var record in records)
        {
            var history = stored.FirstOrDefault(candidate => candidate.Entry == record.Entry)?.History ?? [];
            List<ProjectVariableId> variables = [.. record.Variables];
            List<string> removed = [.. record.Removed];
            List<string> formerly = [.. record.Formerly];
            var group = Group(records, record.Name);

            foreach (var version in history.Reverse())
            {
                if (Decode(new StoredProjectRecord(Guid.Empty, default, version)) is not { } old)
                {
                    continue;
                }

                foreach (var variable in old.Variables)
                {
                    if (!used.Contains(variable.Id)
                        && live.TryGetValue(variable.Item, out var entry)
                        && entry.FieldNames.Contains(variable.Field, StringComparer.Ordinal)
                        && entry.IsTaggedInto(record.Name)
                        && !group.Any(held => held.Variables.Any(named => named.Names(variable.Item, variable.Field)))
                        && !variables.Any(named => named.Names(variable.Item, variable.Field)))
                    {
                        variables.Add(variable);
                        used.Add(variable.Id);
                    }
                }

                removed.AddRange(old.Removed.Where(id => !current.Contains(id) && !removed.Contains(id, StringComparer.Ordinal)));
                formerly.AddRange(old.Formerly.Where(name => !string.Equals(name, record.Name, StringComparison.Ordinal) && !formerly.Contains(name, StringComparer.Ordinal)));
            }

            restored.Add(variables.Count == record.Variables.Count && removed.Count == record.Removed.Count && formerly.Count == record.Formerly.Count
                ? record
                : record with { Variables = variables, Removed = removed, Formerly = formerly });
        }

        return restored;
    }

    /// <summary>
    /// What renames in another app did to each project: the records it matches back clearly, and what it cannot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every record of one name is one project. A variable whose field is gone from its item is relinked, in each of the project's
    /// records, when it is the item's only field gone and the item has exactly one variable field no record names and keypaste's field
    /// layout (<c>keypaste.fields</c>) did not already list, since a field renamed elsewhere keeps its item's UUID and the layout keeps
    /// naming the old field (S-0001a). A field deleted and another added on the same item in another app reads the same way, so it is
    /// relinked as a rename. Anything else is a finding.
    /// </para>
    /// <para>
    /// A project no item is tagged into any longer takes the name of the one project all its variables' live items are now tagged
    /// into, when that project has no record of its own, and keeps the old name among its former ones. A deleted item or project is
    /// not a finding, and neither is an item taken out of the project: nothing was renamed.
    /// </para>
    /// </remarks>
    internal static (IReadOnlyList<ProjectRecord> Repaired, IReadOnlyList<ProjectRecordFinding> Findings) Plan(
        IReadOnlyList<ProjectRecord> records, IReadOnlyList<EnvEntry> entries)
    {
        var live = Live(entries);
        var tagged = live.Values.SelectMany(entry => entry.Projects).ToHashSet(StringComparer.Ordinal);
        var named = records.Select(record => record.Name).ToHashSet(StringComparer.Ordinal);
        var claimed = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var variable in records.SelectMany(record => record.Variables))
        {
            Claim(variable.Item, variable.Field);
        }

        List<ProjectRecord> repaired = [];
        List<ProjectRecordFinding> findings = [];

        foreach (var project in records.GroupBy(record => record.Name, StringComparer.Ordinal))
        {
            var name = project.Key;
            var members = project.ToList();
            var all = members.SelectMany(record => record.Variables).ToList();

            if (!tagged.Contains(name))
            {
                var items = all.Select(variable => live.GetValueOrDefault(variable.Item)).OfType<EnvEntry>().Distinct().ToList();
                var projects = items.SelectMany(item => item.Projects).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

                if (items.Count > 0 && projects is [var only] && items.TrueForAll(item => item.IsTaggedInto(only)) && named.Add(only))
                {
                    name = only;
                }
                else if (items.Count > 0)
                {
                    findings.Add(new ProjectRecordFinding(ProjectRecordFindingKind.ProjectUnmatched, project.Key, null, project.Key, projects));
                }
            }

            List<(string Item, string From, string To)> relinks = [];

            foreach (var onItem in all.GroupBy(variable => variable.Item, StringComparer.OrdinalIgnoreCase))
            {
                if (!live.TryGetValue(onItem.Key, out var entry) || !entry.IsTaggedInto(name))
                {
                    continue;
                }

                var gone = onItem.Where(variable => !entry.FieldNames.Contains(variable.Field, StringComparer.Ordinal))
                    .DistinctBy(variable => variable.Field, StringComparer.Ordinal)
                    .ToList();

                if (gone.Count == 0)
                {
                    continue;
                }

                var fresh = entry.FieldNames
                    .Where(field => EnvConvention.IsVariableField(field, entry.Name.Title)
                        && !(claimed.TryGetValue(onItem.Key, out var fields) && fields.Contains(field))
                        && !entry.LaidOutFields.Contains(field, StringComparer.Ordinal))
                    .ToList();

                if (gone is [var renamed] && fresh is [var to])
                {
                    relinks.Add((onItem.Key, renamed.Field, to));
                    Claim(onItem.Key, to);
                    continue;
                }

                findings.AddRange(gone.Select(variable => new ProjectRecordFinding(ProjectRecordFindingKind.VariableUnmatched, name, variable.Id, variable.Field, fresh)));
            }

            foreach (var record in members)
            {
                List<ProjectVariableId> variables =
                [
                    .. record.Variables.Select(variable =>
                        relinks.FirstOrDefault(relink => variable.Names(relink.Item, relink.From)) is { To: { } to } ? variable with { Field = to } : variable),
                ];
                var moved = !string.Equals(name, record.Name, StringComparison.Ordinal);

                if (moved || !variables.SequenceEqual(record.Variables))
                {
                    repaired.Add((moved ? Renamed(record, name) : record) with { Variables = variables });
                }
            }
        }

        return (repaired, findings);

        void Claim(string item, string field)
        {
            if (!claimed.TryGetValue(item, out var fields))
            {
                claimed[item] = fields = new HashSet<string>(StringComparer.Ordinal);
            }

            fields.Add(field);
        }
    }

    /// <summary>
    /// The project and variable name a variable ID answers to now, followed only within the project a reference names: the project
    /// itself, or the project that was called that before a rename while no other project uses the name.
    /// </summary>
    /// <param name="records">The vault's records, parsed.</param>
    /// <param name="entries">The vault's live entries.</param>
    /// <param name="id">The variable ID the reference carries.</param>
    /// <param name="project">The project the reference names.</param>
    /// <returns>
    /// Unknown when no record in the vault knows the ID; found when it names one variable of that project whose item, still tagged
    /// into the project, still has its field; refused, naming the cause, for anything else, so a known ID never falls back to a name.
    /// </returns>
    internal static VariableLookup Locate(IReadOnlyList<ProjectRecord> records, IReadOnlyList<EnvEntry> entries, string id, string project)
    {
        var claims = records
            .SelectMany(record => record.Variables.Where(variable => string.Equals(variable.Id, id, StringComparison.Ordinal)).Select(variable => (record.Name, Variable: variable)))
            .ToList();

        if (records.Any(record => record.Removed.Contains(id, StringComparer.Ordinal)))
        {
            return Refuse("its ID names a variable that was removed from its project");
        }

        if (claims.Count == 0)
        {
            return new VariableLookup(VariableLookupKind.Unknown);
        }

        var (name, variable) = claims[0];

        if (claims.Exists(claim => !string.Equals(claim.Name, name, StringComparison.Ordinal) || !claim.Variable.Names(variable.Item, variable.Field)))
        {
            return Refuse("its ID names more than one variable in this vault");
        }
        var shown = $"{name}/{variable.Field}";
        var live = Live(entries);

        if (!string.Equals(name, project, StringComparison.Ordinal))
        {
            if (!Group(records, name).Any(record => record.Formerly.Contains(project, StringComparer.Ordinal)))
            {
                return Refuse($"its ID names {shown}, a variable of another project");
            }

            // A former name another project uses now is that project's, so following it would reach across projects (T-31).
            if (Find(records, project) is not null || live.Values.Any(item => item.IsTaggedInto(project)))
            {
                return Refuse($"its ID names a variable of {name}, which was called {project} before; {project} is another project now, so write {name} in the reference");
            }
        }

        if (!live.TryGetValue(variable.Item, out var entry))
        {
            return Refuse($"its ID names {shown}, whose item is no longer in this vault");
        }

        if (!entry.IsTaggedInto(name))
        {
            return Refuse($"its ID names {shown}, whose item is no longer in {name}");
        }

        if (!entry.FieldNames.Contains(variable.Field, StringComparer.Ordinal))
        {
            var finding = Plan(records, entries).Findings.FirstOrDefault(found => string.Equals(found.VariableId, id, StringComparison.Ordinal)
                || (found.Kind == ProjectRecordFindingKind.VariableUnmatched && string.Equals(found.Project, name, StringComparison.Ordinal)
                    && string.Equals(found.Name, variable.Field, StringComparison.Ordinal)));

            return Refuse(finding is null
                ? $"its ID names {shown}, which is no longer on its item"
                : $"its ID names a variable keypaste could not match: {finding.Text.TrimEnd('.')}");
        }

        return new VariableLookup(VariableLookupKind.Found, name, variable.Field);

        static VariableLookup Refuse(string reason) => new(VariableLookupKind.Refused, Refusal: reason);
    }

    /// <summary>Each variable's ID, by its name, for the sources of one of a project's stages: those any of its records gives an ID.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="sources">Where each variable lives, as a listing of the stage reads it.</param>
    /// <returns>Each ID by variable name; a variable its records name no ID for, or a project with no record, has none.</returns>
    public static IReadOnlyDictionary<string, string> IdsOf(Vault vault, string project, IReadOnlyList<EnvSource> sources)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sources);

        var snapshot = vault.ReadEnvSnapshot();
        var group = Group(Parse(snapshot.Records), project);
        Dictionary<string, string> ids = new(StringComparer.Ordinal);

        foreach (var source in sources)
        {
            if (IdOf(snapshot, group, source) is { } id)
            {
                ids.TryAdd(source.Key, id);
            }
        }

        return ids;
    }

    /// <summary>The ID a project's records give the variable one source names, the primary's first, or null.</summary>
    internal static string? IdOf(EnvSnapshot snapshot, IReadOnlyList<ProjectRecord> group, EnvSource source)
    {
        var item = source.Item ?? snapshot.Entries.FirstOrDefault(entry => entry.Name == source.Entry)?.Uuid;
        return group.Select(record => record.VariableId(item, source.Field)).FirstOrDefault(id => id is not null);
    }

    /// <summary>The records the vault holds, read, oldest first, then by UUID so every copy orders them alike.</summary>
    internal static IReadOnlyList<ProjectRecord> Parse(IReadOnlyList<StoredProjectRecord> stored) =>
    [
        .. stored.Select(Decode).OfType<ProjectRecord>().OrderBy(record => record.Created).ThenBy(record => record.Entry),
    ];

    /// <summary>Each earlier version the vault keeps of its records, which hold the names a project or stage had, one lost to a merge included.</summary>
    internal static IReadOnlyList<ProjectRecord> Earlier(IReadOnlyList<StoredProjectRecord> stored) =>
        [.. stored.SelectMany(record => record.History).Select(version => Decode(new StoredProjectRecord(Guid.Empty, default, version))).OfType<ProjectRecord>()];

    internal static ProjectRecord? Find(IReadOnlyList<ProjectRecord> records, string project) =>
        records.FirstOrDefault(record => string.Equals(record.Name, project, StringComparison.Ordinal));

    internal static ProjectRecord? FindById(IReadOnlyList<ProjectRecord> records, string projectId) =>
        records.FirstOrDefault(record => string.Equals(record.Id, projectId, StringComparison.Ordinal)) is { } named ? Find(records, named.Name) : null;

    /// <summary>The stage an ID names among one project's records.</summary>
    internal static ProjectStageId? FindStageById(IReadOnlyList<ProjectRecord> project, string stageId) =>
        project.SelectMany(record => record.Stages).FirstOrDefault(stage => string.Equals(stage.Id, stageId, StringComparison.Ordinal)) is { } named ? FindStageByName(project, named.Name) : null;

    /// <summary>The stage of a name among one project's records, the primary's first.</summary>
    internal static ProjectStageId? FindStageByName(IReadOnlyList<ProjectRecord> project, string stage) =>
        project.SelectMany(record => record.Stages).FirstOrDefault(held => string.Equals(held.Name, stage, StringComparison.Ordinal));

    /// <summary>Every record of one project, its primary first.</summary>
    internal static IReadOnlyList<ProjectRecord> Group(IReadOnlyList<ProjectRecord> records, string project) =>
        [.. records.Where(record => string.Equals(record.Name, project, StringComparison.Ordinal))];

    private static ProjectRecord Renamed(ProjectRecord record, string renamed) => record with
    {
        Name = renamed,
        Formerly = [.. record.Formerly.Append(record.Name).Where(name => !string.Equals(name, renamed, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
    };

    /// <summary>The live items outside keypaste's own groups, by UUID, the first of any UUID two hold.</summary>
    private static Dictionary<string, EnvEntry> Live(IReadOnlyList<EnvEntry> entries)
    {
        var live = new Dictionary<string, EnvEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries.Where(entry => entry.Uuid is not null && !entry.IsInReservedGroup))
        {
            live.TryAdd(entry.Uuid!, entry);
        }

        return live;
    }

    /// <summary>A project's stages and the variables on its items, by item UUID and field, in the vault's order.</summary>
    private static (IReadOnlyList<string> Stages, IReadOnlyList<(string Item, string Field)> Variables) Members(IReadOnlyList<EnvEntry> entries, string project)
    {
        SortedSet<string> stages = new(StringComparer.Ordinal);
        List<(string Item, string Field)> variables = [];

        foreach (var entry in entries.Where(entry => entry.Uuid is not null && !entry.IsInReservedGroup))
        {
            var memberOf = entry.Memberships
                .Where(membership => string.Equals(membership.Project, project, StringComparison.Ordinal))
                .Select(membership => membership.Environment)
                .ToList();

            if (memberOf.Count == 0)
            {
                continue;
            }

            stages.UnionWith(memberOf);
            variables.AddRange(entry.FieldNames
                .Where(field => EnvConvention.IsVariableField(field, entry.Name.Title))
                .Select(field => (entry.Uuid!, field)));
        }

        return ([.. stages], variables);
    }

    private static IEnumerable<string> IdsOf(ProjectRecord record) =>
        record.Stages.Select(stage => stage.Id).Concat(record.Variables.Select(variable => variable.Id)).Prepend(record.Id);

    private static ProjectRecord? Decode(StoredProjectRecord stored)
    {
        if (!stored.Fields.TryGetValue(IdField, out var id) || !ProjectIds.IsValid(id)
            || !stored.Fields.TryGetValue(NameField, out var name) || name.Length == 0)
        {
            return null;
        }

        List<ProjectStageId> stages = [];
        List<ProjectVariableId> variables = [];

        foreach (var item in Objects(stored.Fields.GetValueOrDefault(StagesField)))
        {
            if (Text(item, "id") is { } stageId && ProjectIds.IsValid(stageId) && Text(item, "name") is { Length: > 0 } stage)
            {
                stages.Add(new ProjectStageId(stageId, stage));
            }
        }

        foreach (var item in Objects(stored.Fields.GetValueOrDefault(VariablesField)))
        {
            if (Text(item, "id") is { } variableId && ProjectIds.IsValid(variableId)
                && Text(item, "item") is { Length: > 0 } uuid && Text(item, "field") is { Length: > 0 } field)
            {
                variables.Add(new ProjectVariableId(variableId, uuid, field));
            }
        }

        return new ProjectRecord(id, name, stages, variables)
        {
            Entry = stored.Entry,
            Created = stored.Created,
            Retired = [.. Objects(stored.Fields.GetValueOrDefault(RetiredField))
                .Where(item => Text(item, "id") is { } deletion && ProjectIds.IsValid(deletion))
                .Select(item => new RetiredItem(item["id"], Text(item, "stage") ?? string.Empty, Text(item, "item") ?? string.Empty))],
            Removed = [.. Strings(stored.Fields.GetValueOrDefault(RemovedField)).Where(ProjectIds.IsValid).Distinct(StringComparer.Ordinal)],
            Formerly = [.. Strings(stored.Fields.GetValueOrDefault(FormerlyField)).Where(former => former.Length > 0 && !string.Equals(former, name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
            Picks = [.. Objects(stored.Fields.GetValueOrDefault(PicksField))
                .Where(item => Text(item, "stage") is { } stage && ProjectIds.IsValid(stage) && Text(item, "variable") is { } variable && ProjectIds.IsValid(variable))
                .Select(item => new ProjectPick(item["stage"], item["variable"]))
                .Distinct()],
        };
    }

    /// <summary>Each object of a JSON list, as a dictionary of its string members; nothing for text that is not one.</summary>
    private static List<Dictionary<string, string>> Objects(string? json) =>
        Elements(json, JsonValueKind.Object, element => element.EnumerateObject()
            .Where(member => member.Value.ValueKind == JsonValueKind.String)
            .DistinctBy(member => member.Name, StringComparer.Ordinal)
            .ToDictionary(member => member.Name, member => member.Value.GetString()!, StringComparer.Ordinal));

    /// <summary>Each string of a JSON list; nothing for text that is not one.</summary>
    private static List<string> Strings(string? json) => Elements(json, JsonValueKind.String, element => element.GetString()!);

    /// <summary>Each element of one kind in a JSON list, read; nothing for text that is not a list.</summary>
    private static List<T> Elements<T>(string? json, JsonValueKind kind, Func<JsonElement, T> read)
    {
        List<T> found = [];

        if (json is null)
        {
            return found;
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                found.AddRange(document.RootElement.EnumerateArray().Where(element => element.ValueKind == kind).Select(read));
            }
        }
        catch (JsonException)
        {
            found.Clear();
        }

        return found;
    }

    private static string? Text(Dictionary<string, string> item, string name) => item.GetValueOrDefault(name);

    private static Dictionary<string, string> Encode(ProjectRecord record)
    {
        var fields = Fields(record);

        // Written only once there is a pick, so a record keypaste 1.0.1 never picked in reads as it did.
        if (record.Picks.Count > 0)
        {
            fields[PicksField] = Json(writer =>
            {
                foreach (var pick in record.Picks)
                {
                    writer.WriteStartObject();
                    writer.WriteString("stage", pick.Stage);
                    writer.WriteString("variable", pick.Variable);
                    writer.WriteEndObject();
                }
            });
        }

        if (record.Retired.Count > 0)
        {
            fields[RetiredField] = Json(writer =>
            {
                foreach (var row in record.Retired)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", row.Deletion);
                    writer.WriteString("stage", row.Stage);
                    writer.WriteString("item", row.Item);
                    writer.WriteEndObject();
                }
            });
        }

        return fields;
    }

    private static Dictionary<string, string> Fields(ProjectRecord record) => new(StringComparer.Ordinal)
    {
        [IdField] = record.Id,
        [NameField] = record.Name,
        [StagesField] = Json(writer =>
        {
            foreach (var stage in record.Stages)
            {
                writer.WriteStartObject();
                writer.WriteString("id", stage.Id);
                writer.WriteString("name", stage.Name);
                writer.WriteEndObject();
            }
        }),
        [VariablesField] = Json(writer =>
        {
            foreach (var variable in record.Variables)
            {
                writer.WriteStartObject();
                writer.WriteString("id", variable.Id);
                writer.WriteString("item", variable.Item);
                writer.WriteString("field", variable.Field);
                writer.WriteEndObject();
            }
        }),
        [RemovedField] = Json(writer => Each(writer, record.Removed)),
        [FormerlyField] = Json(writer => Each(writer, record.Formerly)),
    };

    private static void Each(Utf8JsonWriter writer, IReadOnlyList<string> texts)
    {
        foreach (var text in texts)
        {
            writer.WriteStringValue(text);
        }
    }

    private static string Json(Action<Utf8JsonWriter> items)
    {
        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();
            items(writer);
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
