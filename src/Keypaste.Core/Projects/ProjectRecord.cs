using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Keypaste.Core.Projects;

/// <summary>
/// The IDs keypaste gives a project, its stages and its variables, so a reference and an agent's rule keep finding them after a rename:
/// random, but for those the upgrade from an earlier format calculates, so two copies upgraded apart give one project one ID.
/// </summary>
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

    /// <summary>The ID the upgrade gives a project, from what every copy of the vault holds alike. Its inputs never change, or copies upgraded apart would disagree.</summary>
    /// <param name="root">The root group's UUID, as hex.</param>
    /// <param name="oldest">The UUID, as hex, of the oldest item tagged into the project.</param>
    /// <param name="project">The project's name.</param>
    /// <returns>The ID.</returns>
    internal static string Calculated(string root, string oldest, string project) =>
        Calculated($"{root.ToLowerInvariant()}\n{oldest.ToLowerInvariant()}\n{project}");

    /// <summary>The ID the upgrade gives a stage.</summary>
    /// <param name="project">The project's calculated ID.</param>
    /// <param name="stage">The stage's name.</param>
    /// <returns>The ID.</returns>
    internal static string CalculatedStage(string project, string stage) => Calculated($"{project}\n{stage}");

    /// <summary>The ID a merge takes a key's mark off with when the two copies share no version to compare, the same whichever copy merges the other.</summary>
    /// <param name="key">The key.</param>
    /// <param name="seen">The IDs the mark was made after.</param>
    /// <returns>The ID.</returns>
    internal static string CalculatedMark(string key, IEnumerable<string> seen) => Calculated($"mark\n{key}\n{string.Join(',', seen)}");

    // The first 40 bits of the hash, 5 to a character, most significant first.
    private static string Calculated(string of)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"keypaste id 1\n{of}"));
        var bits = (((ulong)hash[0]) << 32) | (((ulong)hash[1]) << 24) | (((ulong)hash[2]) << 16) | (((ulong)hash[3]) << 8) | hash[4];
        return string.Create(Length, bits, static (id, value) =>
        {
            for (var at = id.Length - 1; at >= 0; at--)
            {
                id[at] = _alphabet[(int)(value & 31)];
                value >>= 5;
            }
        });
    }
}

/// <summary>Another ID of a project or stage, as its record keeps it.</summary>
/// <param name="Id">The other ID.</param>
/// <param name="Is">The ID it stands for now, or empty for a project or stage that was deleted.</param>
internal sealed record ProjectAlias(string Id, string Is);

/// <summary>One stage of a project as its record names it.</summary>
/// <param name="Id">The stage's ID.</param>
/// <param name="Name">The stage's name, as its tags spell it.</param>
public sealed record ProjectStageId(string Id, string Name)
{
    /// <summary>Its names before a rename, so a merge that keeps the copy without the rename still finds it.</summary>
    public IReadOnlyList<string> Formerly { get; init; } = [];

    /// <summary>The stage's parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    /// <summary>The stage under another name, its own kept as a former one.</summary>
    internal ProjectStageId RenamedTo(string name) => string.Equals(Name, name, StringComparison.Ordinal) ? this : this with
    {
        Name = name,
        Formerly = [.. Formerly.Append(Name).Where(former => !string.Equals(former, name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
    };

    /// <summary>Whether <paramref name="other"/>, of the same stage, was renamed from this one's name, and this one not from its.</summary>
    internal bool WasReplacedBy(ProjectStageId other) =>
        other.Formerly.Contains(Name, StringComparer.Ordinal) && !Formerly.Contains(other.Name, StringComparer.Ordinal);
}

/// <summary>One variable as its record names it: the item and the field that hold its value.</summary>
/// <param name="Id">The variable's ID, which a reference's <c>?id=</c> carries.</param>
/// <param name="Item">The item's UUID, as <see cref="VaultEntry.Uuid"/> spells it.</param>
/// <param name="Field">The field holding the value, which is the variable's name.</param>
public sealed record ProjectVariableId(string Id, string Item, string Field)
{
    /// <summary>The variable's parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }

    /// <summary>Whether this names one item's field.</summary>
    internal bool Names(string item, string field) =>
        string.Equals(Item, item, StringComparison.OrdinalIgnoreCase) && string.Equals(Field, field, StringComparison.Ordinal);
}

/// <summary>The person's pick of which item answers for a variable in one stage, where two items hold it with different values.</summary>
/// <param name="Stage">The stage's ID.</param>
/// <param name="Variable">The ID of the variable that wins: one item's field.</param>
public sealed record ProjectPick(string Stage, string Variable)
{
    /// <summary>When it was picked, or null for one an earlier keypaste kept, which is older than any with a time.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>The pick's parts a later keypaste added (<see cref="LaterParts"/>).</summary>
    internal string? Later { get; init; }
}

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

    /// <summary>When the record entry last changed, which settles two names of one project.</summary>
    internal DateTime Modified { get; init; }

    /// <summary>The IDs of variables removed from the project, kept so a reference carrying one is refused rather than resolved by its name.</summary>
    public IReadOnlyList<string> Removed { get; init; } = [];

    /// <summary>The names the project had before a rename, so a reference spelling one still follows its IDs here.</summary>
    public IReadOnlyList<string> Formerly { get; init; } = [];

    /// <summary>Each stage's picks between two items holding one variable with different values.</summary>
    public IReadOnlyList<ProjectPick> Picks { get; init; } = [];

    /// <summary>What the person said of the project's keys: which are not secret, and which no longer are.</summary>
    internal IReadOnlyList<ProjectKeyMark> Marks { get; init; } = [];

    /// <summary>Other IDs of the same project or of one of its stages, as another copy of the vault gave them; everything follows them.</summary>
    internal IReadOnlyList<ProjectAlias> Same { get; init; } = [];

    /// <summary>IDs the project or a stage no longer goes by; only references and refusals follow them.</summary>
    internal IReadOnlyList<ProjectAlias> Earlier { get; init; } = [];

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
    /// <summary>When the entry last changed.</summary>
    public DateTime Modified { get; init; }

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

    /// <summary>The stages as JSON, <c>[{"id":"…","name":"dev","formerly":["…"]}]</c>, the former names only where there are some.</summary>
    internal const string StagesField = "keypaste.stages";

    /// <summary>The variables as JSON, <c>[{"id":"…","item":"&lt;UUID&gt;","field":"KEY"}]</c>.</summary>
    internal const string VariablesField = "keypaste.variables";

    /// <summary>The IDs of variables removed from the project, as a JSON list of strings.</summary>
    internal const string RemovedField = "keypaste.removed";

    /// <summary>The project's former names, as a JSON list of strings.</summary>
    internal const string FormerlyField = "keypaste.formerly";

    /// <summary>Other IDs of the project and its stages as JSON, <c>[{"id":"…","is":"…"}]</c>.</summary>
    internal const string SameField = "keypaste.same";

    /// <summary>IDs the project and its stages no longer go by as JSON, <c>[{"id":"…","is":"…"}]</c>, an empty <c>is</c> for one deleted.</summary>
    internal const string EarlierField = "keypaste.earlier";

    /// <summary>The person's picks as JSON, <c>[{"stage":"&lt;stage ID&gt;","variable":"&lt;variable ID&gt;","at":"…"}]</c>.</summary>
    internal const string PicksField = "keypaste.picks";

    /// <summary>The keys the person marked "not secret" as JSON, <c>[{"key":"PORT","seen":["…"],"off":["…"]}]</c>, <c>seen</c> only on a marked one.</summary>
    internal const string NotSecretField = "keypaste.not-secret";

    /// <summary>The key keypaste 1.0 sealed a project's <c>.env.keypaste</c> with, protected: kept as it is, never read.</summary>
    internal const string SealKeyField = "keypaste.seal-key";

    /// <summary>That key's ID, kept as it is.</summary>
    internal const string SealKeyIdField = "keypaste.seal-key-id";

    /// <summary>Whether a record's field is one a later keypaste wrote, which this one keeps without reading.</summary>
    internal static bool IsUnread(string field) => field.StartsWith(FieldPrefix, StringComparison.Ordinal)
        && field is not (IdField or NameField or StagesField or VariablesField or RemovedField or FormerlyField or SameField or EarlierField or PicksField or NotSecretField
            or SealKeyField or SealKeyIdField);

    private static readonly string[] _stageParts = ["id", "name", "formerly"];
    private static readonly string[] _variableParts = ["id", "item", "field"];
    private static readonly string[] _pickParts = ["stage", "variable", "at"];

    private const string _time = "yyyy-MM-dd'T'HH:mm:ss'Z'";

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

        var records = Read(vault);
        ProjectPlaces places = new(records);
        var project = places.Find(places.KeyOf(projectId)) ?? places.Followed(places.KeyOf(projectId), null).Select(to => places.Find(to.Project)).FirstOrDefault(found => found is not null);
        return project is { IsLive: true } ? Find(records, project.Names[0]) : null;
    }

    /// <summary>
    /// Gives the project, each of its stages and each of its variables an ID where none of its records has one, making the record the
    /// first time; IDs already given stay. The caller saves. A vault whose file can't be written gives none.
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

        // An ID nobody can save would name nothing once the vault closes, so a reference made here goes without one.
        if (vault.WriteBlock is not null)
        {
            return new ProjectRecordUpdate(current, false);
        }

        var (stages, variables) = Members(snapshot.Entries, project);

        if (current is null && stages.Count == 0 && !evenEmpty)
        {
            return new ProjectRecordUpdate(null, false);
        }

        var taken = Taken(records);
        var places = new ProjectPlaces(records).LiveNamed(project);
        var record = current ?? new ProjectRecord(ProjectIds.New(taken), project, [], []);
        var updated = record with
        {
            Stages =
            [
                .. record.Stages,
                .. stages.Concat(namedStage is null ? [] : [namedStage]).Distinct(StringComparer.Ordinal)
                    .Where(stage => !places.Any(place => place.LiveStages(stage).Count > 0))
                    .Select(stage => new ProjectStageId(ProjectIds.New(taken), stage)),
            ],
            Variables =
            [
                .. record.Variables,
                .. variables.Where(variable => !group.Any(held => held.Variables.Any(named => named.Names(variable.Item, variable.Field))))
                    .Select(variable => new ProjectVariableId(ProjectIds.New(taken), variable.Item, variable.Field)),
            ],
        };

        updated = FollowingLost(updated, record.Stages.Count, new ProjectPlaces(records), () => vault.ReadMemberships().Items);

        if (current is not null && updated.Stages.Count == current.Stages.Count && updated.Variables.Count == current.Variables.Count)
        {
            return new ProjectRecordUpdate(current, false);
        }

        vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));

        if (current is null)
        {
            vault.SettleMemberships(new HashSet<string>(StringComparer.Ordinal) { updated.Id });
        }

        return new ProjectRecordUpdate(updated, true);
    }

    /// <summary>
    /// Writes that a project, or one of its stages, is being deleted, which ends its ID: a yes for it ends, a never stays on the items it
    /// had, those in Trash included, and one made again under its name gets an ID of its own. Called before its items change. The caller saves.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage, or null for the whole project.</param>
    /// <returns>Whether it had an ID.</returns>
    internal static bool Delete(Vault vault, string project, string? stage = null)
    {
        vault.SettleMemberships();
        HashSet<string> deleted = new(StringComparer.Ordinal);

        foreach (var place in new ProjectPlaces(Read(vault)).LiveNamed(project))
        {
            List<string> ids = stage is null ? [place.Id] : [.. place.LiveStages(stage).Select(each => each.Id)];

            if (ids.Count > 0)
            {
                var record = place.Records[0];
                vault.WriteProjectRecord(record.Entry, record.Name, Encode(record with { Earlier = [.. record.Earlier, .. ids.Select(id => new ProjectAlias(id, string.Empty))] }));
                deleted.UnionWith(ids);
            }
        }

        if (deleted.Count > 0)
        {
            vault.LeavePlaces(deleted, project, stage);
        }

        return deleted.Count > 0;
    }

    /// <summary>
    /// Brings a deleted project or stage back under a new ID as an item in it returns from Trash, unless its name is in use by another. Its
    /// old ID is kept as an earlier one, so a never made for it still holds and a yes doesn't.
    /// </summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="links">The item's links whose tags it still has.</param>
    /// <param name="write">Writes one record, as <see cref="Vault.WriteProjectRecord"/> does.</param>
    /// <returns>Each link whose place came back.</returns>
    internal static IReadOnlyList<ItemLink> Revive(
        IReadOnlyList<StoredProjectRecord> stored, IEnumerable<ItemLink> links, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        List<ItemLink> revived = [];
        var records = Parse(stored).ToList();

        foreach (var link in links)
        {
            ProjectPlaces places = new(records);
            var taken = Taken(records);
            var key = places.KeyOf(link.Project);
            var stage = places.KeyOf(link.Stage);
            var wasDeleted = places.Knows(link.Project) && places.Find(key) is not { IsLive: true };
            var live = places.LiveNamed(link.Named!.Project);

            if (!wasDeleted && (link.Stage.Length == 0 || !places.IsDeleted(stage)))
            {
                continue;
            }

            if (wasDeleted && live.Count == 0 && places.Find(key) is { } gone)
            {
                var id = ProjectIds.New(taken);
                var stages = gone.Stages.Where(each => !places.IsDeleted(each.Key)).Select(each => (Old: each.Id, New: new ProjectStageId(ProjectIds.New(taken), each.Names[0]))).ToList();
                var record = gone.Records[0];
                Put(record, record with
                {
                    Id = id,
                    Stages = [.. stages.Select(each => each.New)],
                    Variables = [.. gone.Records.SelectMany(each => each.Variables).DistinctBy(variable => variable.Id, StringComparer.Ordinal)],
                    Removed = [.. gone.Records.SelectMany(each => each.Removed).Distinct(StringComparer.Ordinal)],
                    Picks = [.. record.Picks.Select(pick => stages.Find(each => string.Equals(each.Old, pick.Stage, StringComparison.Ordinal)) is { New: { } now } ? pick with { Stage = now.Id } : pick)],
                    Earlier = [.. record.Earlier, new ProjectAlias(gone.Id, id), .. stages.SelectMany(each => new[] { new ProjectAlias(each.Old, string.Empty), new ProjectAlias(each.Old, each.New.Id) })],
                });
                places = new ProjectPlaces(records);
                live = places.LiveNamed(link.Named.Project);
            }

            // Another project that took the name since is not this one, so the item's tag asks there.
            if (live is not [var project] || (wasDeleted ? !places.Followed(key, null).Any(to => string.Equals(to.Project, project.Key, StringComparison.Ordinal)) : !string.Equals(project.Key, key, StringComparison.Ordinal)))
            {
                continue;
            }

            var isBack = places.Followed(key, link.Stage.Length == 0 ? null : stage).Any(to => to.Stage is not null && project.Stages.Any(each => each.IsLive && string.Equals(each.Key, to.Stage, StringComparison.Ordinal)));

            if (!isBack && project.LiveStages(link.Named.Environment).Count == 0)
            {
                ProjectStageId again = new(ProjectIds.New(taken), link.Named.Environment);
                var record = project.Records[0];
                Put(record, record with { Stages = [.. record.Stages, again], Earlier = link.Stage.Length == 0 ? record.Earlier : [.. record.Earlier, new ProjectAlias(link.Stage, again.Id)] });
                isBack = true;
            }

            if (isBack)
            {
                revived.Add(link);
            }
        }

        return revived;

        void Put(ProjectRecord before, ProjectRecord after)
        {
            records[records.IndexOf(before)] = after;
            write(after.Entry, after.Name, Encode(after));
        }
    }

    /// <summary>
    /// Gives each project and stage named an ID where none of its records has one. A name two live projects share is left alone, since
    /// which of them is meant is the person's to say.
    /// </summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="named">The projects and stages.</param>
    /// <param name="items">Reads the vault's items, when a stage is new.</param>
    /// <param name="write">Writes one record, as <see cref="Vault.WriteProjectRecord"/> does.</param>
    /// <returns>The ID of each project that had none.</returns>
    internal static IReadOnlySet<string> GivePlaces(
        IReadOnlyList<StoredProjectRecord> stored, IReadOnlyList<ProjectMembership> named, Func<IReadOnlyCollection<IdentifiedItem>> items, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        HashSet<string> founded = new(StringComparer.Ordinal);

        if (named.Count == 0)
        {
            return founded;
        }

        var records = Parse(stored);
        ProjectPlaces places = new(records);
        var taken = Taken(records);

        foreach (var project in named.GroupBy(place => place.Project, StringComparer.Ordinal))
        {
            var live = places.LiveNamed(project.Key);

            if (live.Count > 1)
            {
                continue;
            }

            var record = live is [var only] ? only.Records[0] : new ProjectRecord(ProjectIds.New(taken), project.Key, [], []);
            List<ProjectStageId> stages =
            [
                .. project.Select(place => place.Environment).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Where(stage => live.Count == 0 || live[0].LiveStages(stage).Count == 0)
                    .Select(stage => new ProjectStageId(ProjectIds.New(taken), stage)),
            ];

            if (stages.Count > 0)
            {
                var updated = FollowingLost(record with { Stages = [.. record.Stages, .. stages] }, record.Stages.Count, places, items);
                write(updated.Entry, updated.Name, Encode(updated));
            }

            if (live.Count == 0)
            {
                founded.Add(record.Id);
            }
        }

        return founded;
    }

    /// <summary>What each project record names that the vault no longer answers clearly, for a front end to list.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>Each finding, by project and then by variable.</returns>
    public static IReadOnlyList<ProjectRecordFinding> Findings(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var names = vault.ReadEnvNames();
        return Plan(Parse(names.Records), names.Entries).Findings;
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

        // A stage removed and made again is in the record twice, under one name.
        var stageId = new ProjectPlaces(Read(vault)).LiveNamed(project).SelectMany(place => place.LiveStages(stage)).FirstOrDefault()?.Id;
        var variableId = record.VariableId(uuid, field);

        if (stageId is null || variableId is null)
        {
            return false;
        }

        // Every other variable of the same name keeps no pick in this stage, so exactly one item answers.
        var sameName = record.Variables.Where(variable => string.Equals(variable.Field, field, StringComparison.Ordinal)).Select(variable => variable.Id).ToHashSet(StringComparer.Ordinal);
        var earlier = record.Picks.Where(pick => string.Equals(pick.Stage, stageId, StringComparison.Ordinal) && sameName.Contains(pick.Variable)).ToList();

        if (earlier is [var only] && string.Equals(only.Variable, variableId, StringComparison.Ordinal))
        {
            return true;
        }

        var updated = record with { Picks = [.. record.Picks.Except(earlier), new ProjectPick(stageId, variableId) { At = Later(vault.Clock.GetUtcNow(), earlier.Max(pick => pick.At)) }] };
        return vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));
    }

    // A second after what it replaces, whatever a clock that is behind says, since a merge keeps the later of the two.
    private static DateTimeOffset Later(DateTimeOffset now, DateTimeOffset? replaced) =>
        replaced is { } at && now < at.AddSeconds(1) ? at.AddSeconds(1) : now;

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
        ProjectPlaces places = new(records);
        var group = Group(records, project);
        var stages = places.LiveNamed(project).SelectMany(place => place.LiveStages(stage)).Select(place => place.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var pick in group.SelectMany(record => record.Picks).Where(pick => stages.Contains(places.KeyOf(pick.Stage))).OrderByDescending(pick => pick.At ?? DateTimeOffset.MinValue))
        {
            if (group.SelectMany(record => record.Variables).FirstOrDefault(variable => string.Equals(variable.Id, pick.Variable, StringComparison.Ordinal)) is { } variable
                && string.Equals(variable.Field, field, StringComparison.Ordinal))
            {
                return (variable.Item, variable.Field);
            }
        }

        return null;
    }

    /// <summary>The keys of a project the person marked "not secret": those every record of the project marks, so one made apart in another copy hides them until they are marked again.</summary>
    /// <param name="records">The vault's records, parsed.</param>
    /// <param name="project">The project.</param>
    internal static IReadOnlySet<string> NotSecret(IReadOnlyList<ProjectRecord> records, string project)
    {
        var group = Group(records, project);
        return group.Count == 0 ? new HashSet<string>(StringComparer.Ordinal) : group[0].Marks.Select(mark => mark.Key).Where(key => group.All(record => IsNotSecret(record, key))).ToHashSet(StringComparer.Ordinal);

        static bool IsNotSecret(ProjectRecord record, string key) => record.Marks.Any(mark => mark.IsNotSecret && string.Equals(mark.Key, key, StringComparison.Ordinal));
    }

    /// <summary>The keys of a project the person ever marked "not secret", the mark since taken off or not.</summary>
    internal static IEnumerable<string> EverMarked(IReadOnlyList<ProjectRecord> records, string project) =>
        Group(records, project).SelectMany(record => record.Marks).Select(mark => mark.Key);

    /// <summary>Marks a key "not secret" in every record of a project, or takes the mark off. The caller saves.</summary>
    internal static void Mark(Vault vault, string project, string key, bool notSecret)
    {
        var records = Read(vault);
        var taken = Taken(records);

        foreach (var record in Group(records, project))
        {
            var updated = Marked(record, key, notSecret, taken);
            vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));
        }
    }

    /// <summary>
    /// Carries a key's mark to the name it was given everywhere in a project, unless the person ever took a mark off that name, which hides it.
    /// The old name's mark goes, so nothing later called that shows.
    /// </summary>
    internal static void MoveMark(
        IReadOnlyList<StoredProjectRecord> stored, string project, string from, string to, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        var records = Parse(stored);

        if (!NotSecret(records, project).Contains(from))
        {
            return;
        }

        var group = Group(records, project);
        var taken = Taken(records);
        var carries = !group.SelectMany(record => record.Marks).Any(mark => string.Equals(mark.Key, to, StringComparison.Ordinal) && mark.Off.Count > 0);

        foreach (var record in group)
        {
            var updated = Marked(record, from, notSecret: false, taken);
            updated = carries ? Marked(updated, to, notSecret: true, taken) : updated;
            write(updated.Entry, updated.Name, Encode(updated));
        }
    }

    /// <summary>
    /// The marks of two changed copies of one record, as <see cref="NotSecretField"/> keeps them. When the copies share no version, a key only
    /// one of them marks is hidden, since nothing tells whether the other took its mark off. Null with no mark in either.
    /// </summary>
    internal static string? JoinedMarks(string? one, string? other, bool shareAVersion)
    {
        var first = Marks(one);
        var second = Marks(other);
        var joined = ProjectKeyMark.Join(first.Concat(second));

        // The same ID whichever copy merges the other, so two copies that merged each other agree.
        List<ProjectKeyMark> kept = [.. joined.Select(mark => !shareAVersion && mark.Seen is not null && !(IsMarked(first, mark.Key) && IsMarked(second, mark.Key))
            ? mark.TakenOff(ProjectIds.CalculatedMark(mark.Key, mark.Seen))
            : mark)];

        return kept.Count == 0 ? null : JsonOf(kept);

        static bool IsMarked(IReadOnlyList<ProjectKeyMark> marks, string key) => marks.Any(mark => mark.IsNotSecret && string.Equals(mark.Key, key, StringComparison.Ordinal));
    }

    /// <summary>The fields whose elements can hold parts a later keypaste added.</summary>
    internal static readonly string[] FieldsWithParts = [StagesField, VariablesField, PicksField];

    /// <summary>Each element of one of <see cref="FieldsWithParts"/> as a merge tells it apart, a stage and a variable by its ID and a pick by what was picked when, with its unknown parts.</summary>
    /// <param name="field">The field.</param>
    /// <param name="json">Its text, or null.</param>
    internal static List<(string Key, string? Later)> PartsIn(string field, string? json) =>
        Elements(json, JsonValueKind.Object, element => (KeyOf(field, element), LaterParts.Of(element, KnownIn(field))));

    /// <summary>One of <see cref="FieldsWithParts"/> with its elements' unknown parts replaced, or null when it stays as it is.</summary>
    /// <param name="field">The field.</param>
    /// <param name="json">Its text, or null.</param>
    /// <param name="partsOf">The parts of an element by its key, or null to leave them.</param>
    internal static string? WithParts(string field, string? json, Func<string, IReadOnlyDictionary<string, string>?> partsOf)
    {
        var known = KnownIn(field);
        var changed = false;
        var items = Elements(json, JsonValueKind.Object, element =>
        {
            var own = LaterParts.Of(element, known);
            var later = partsOf(KeyOf(field, element)) is { } parts ? LaterParts.TextOf(parts) : own;
            changed |= !string.Equals(own, later, StringComparison.Ordinal);
            return (Known: element.EnumerateObject().Where(member => known.Contains(LaterParts.NameOf(member), StringComparer.Ordinal)).Select(member => (member.Name, Text: member.Value.GetRawText())).ToList(), Later: later);
        });

        // Written only once every item was read, so one that can't be never leaves the list short.
        return !changed || items.Count == 0 ? null : Json(writer => items.ForEach(item =>
        {
            writer.WriteStartObject();

            foreach (var (name, text) in item.Known)
            {
                writer.WritePropertyName(name);
                writer.WriteRawValue(text);
            }

            LaterParts.Write(writer, item.Later);
            writer.WriteEndObject();
        }));
    }

    private static string[] KnownIn(string field) => field switch { StagesField => _stageParts, VariablesField => _variableParts, _ => _pickParts };

    private static string KeyOf(string field, JsonElement element)
    {
        return field == PicksField ? $"{Text("stage")}/{Text("variable")}/{Text("at")}" : Text("id");

        string Text(string part) => element.TryGetProperty(part, out var held) && held.ValueKind == JsonValueKind.String ? held.GetString()! : string.Empty;
    }

    private static ProjectRecord Marked(ProjectRecord record, string key, bool notSecret, HashSet<string> taken)
    {
        var held = record.Marks.FirstOrDefault(mark => string.Equals(mark.Key, key, StringComparison.Ordinal)) ?? new ProjectKeyMark(key, [], null);
        var now = notSecret ? held.Marked() : held.Seen is null ? held : held.TakenOff(ProjectIds.New(taken));
        return ReferenceEquals(now, held) ? record : record with { Marks = [.. record.Marks.Where(mark => mark != held).Append(now).OrderBy(mark => mark.Key, StringComparer.Ordinal)] };
    }

    /// <summary>Writes each record whole.</summary>
    /// <param name="records">The records.</param>
    /// <param name="write">Writes one record, as <see cref="Vault.WriteProjectRecord"/> does.</param>
    internal static void Write(IReadOnlyList<ProjectRecord> records, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        foreach (var record in records)
        {
            write(record.Entry, record.Name, Encode(record));
        }
    }

    /// <summary>Gives every record of <paramref name="project"/> its new name, keeping its IDs and the old name among its former ones.</summary>
    /// <returns>Whether a record changed.</returns>
    internal static bool Rename(Vault vault, string project, string renamed)
    {
        var changed = false;

        foreach (var record in Group(Read(vault), project))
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

        foreach (var record in Group(Read(vault), project).Where(record => record.Stages.Any(held => string.Equals(held.Name, stage, StringComparison.Ordinal))))
        {
            var updated = record with
            {
                Stages = [.. record.Stages.Select(held => string.Equals(held.Name, stage, StringComparison.Ordinal) ? held.RenamedTo(renamed) : held)],
            };
            changed |= vault.WriteProjectRecord(updated.Entry, updated.Name, Encode(updated));
        }

        return changed;
    }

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

    /// <summary>The variable each record has for what one item's field holds.</summary>
    internal static IReadOnlyList<ProjectVariableId> VariablesOf(IReadOnlyList<StoredProjectRecord> stored, string item, string field) =>
        [.. Parse(stored).Select(record => record.Variables.FirstOrDefault(variable => variable.Names(item, field))).OfType<ProjectVariableId>()];

    /// <summary>Follows a removed field put back as it was: each record that keeps one of its variables as removed has it again, with what a later keypaste added to it.</summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="item">The item's UUID.</param>
    /// <param name="field">The field.</param>
    /// <param name="variables">What the records had for it, from <see cref="VariablesOf"/>.</param>
    /// <param name="write">Writes one record, as <see cref="Vault.WriteProjectRecord"/> does.</param>
    internal static void FollowFieldBack(
        IReadOnlyList<StoredProjectRecord> stored, string item, string field, IReadOnlyList<ProjectVariableId> variables, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        foreach (var record in Parse(stored))
        {
            if (record.VariableId(item, field) is null && variables.FirstOrDefault(variable => record.Removed.Contains(variable.Id, StringComparer.Ordinal)) is { } back)
            {
                var updated = record with
                {
                    Variables = [.. record.Variables, back with { Item = item, Field = field }],
                    Removed = [.. record.Removed.Where(id => !string.Equals(id, back.Id, StringComparison.Ordinal))],
                };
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
        var restored = OneName(Restore(stored, records, live));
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
            List<ProjectRecord> versions = [];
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

                versions.Add(old);
                removed.AddRange(old.Removed.Where(id => !current.Contains(id) && !removed.Contains(id, StringComparer.Ordinal)));
                formerly.AddRange(old.Formerly.Where(name => !string.Equals(name, record.Name, StringComparison.Ordinal) && !formerly.Contains(name, StringComparer.Ordinal)));
            }

            var joined = record with
            {
                Variables = variables,
                Removed = removed,
                Formerly = formerly,
                Stages = [.. record.Stages.Concat(versions.SelectMany(old => old.Stages)).GroupBy(stage => stage.Id, StringComparer.Ordinal).Select(same => JoinedStage([.. same]))],
                Same = [.. record.Same.Concat(versions.SelectMany(old => old.Same)).Distinct()],
                Earlier = [.. record.Earlier.Concat(versions.SelectMany(old => old.Earlier)).Distinct()],
                Picks = LatestPicks([record, .. versions], variables),
                Marks = ProjectKeyMark.Join(versions.Append(record).SelectMany(old => old.Marks)),
            };

            // The rename a newer edit of the other copy replaced: its name is the project's, unless this version came after it.
            if (versions.Find(old => old.Formerly.Contains(record.Name, StringComparer.Ordinal) && !record.Formerly.Contains(old.Name, StringComparer.Ordinal)) is { } later)
            {
                joined = Renamed(joined, later.Name);
            }

            restored.Add(Encode(joined).Count == Encode(record).Count && Encode(joined).All(field => string.Equals(Encode(record).GetValueOrDefault(field.Key), field.Value, StringComparison.Ordinal)) ? record : joined);
        }

        return restored;
    }

    /// <summary>One stage from its versions, the current first: every former name of it, under the name of a rename the current one missed.</summary>
    private static ProjectStageId JoinedStage(IReadOnlyList<ProjectStageId> versions)
    {
        var current = versions[0];
        var joined = current with
        {
            Formerly = [.. versions.SelectMany(stage => stage.Formerly).Where(name => !string.Equals(name, current.Name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
        };
        return versions.FirstOrDefault(current.WasReplacedBy) is { } later ? joined.RenamedTo(later.Name) : joined;
    }

    /// <summary>The latest pick of each stage and variable name, the record's own before an older version's of the same time.</summary>
    private static IReadOnlyList<ProjectPick> LatestPicks(IReadOnlyList<ProjectRecord> versions, IReadOnlyList<ProjectVariableId> variables)
    {
        Dictionary<string, string> names = new(StringComparer.Ordinal);

        foreach (var variable in variables.Concat(versions.SelectMany(version => version.Variables)))
        {
            names.TryAdd(variable.Id, variable.Field);
        }

        return
        [
            .. versions.SelectMany(version => version.Picks)
                .GroupBy(pick => (pick.Stage, names.GetValueOrDefault(pick.Variable, pick.Variable)))
                .Select(same => same.OrderByDescending(pick => pick.At ?? DateTimeOffset.MinValue).First()),
        ];
    }

    /// <summary>Each record with the one name its project and each of its stages go by now: two copies' records of one project differ in it once one copy renamed either.</summary>
    private static IReadOnlyList<ProjectRecord> OneName(IReadOnlyList<ProjectRecord> records)
    {
        ProjectPlaces places = new(records);

        return
        [
            .. records.Select(record =>
            {
                var group = places.Find(places.KeyOf(record.Id))!.Records;
                var newest = group.OrderByDescending(held => held.Modified).ThenBy(held => held.Name, StringComparer.Ordinal).ToList();
                var name = (newest.Find(held => !group.Any(other => Replaced(held, other))) ?? newest[0]).Name;
                var stages = record.Stages.Select(stage => stage.RenamedTo(StageName(newest, places.KeyOf(stage.Id)))).ToList();
                var named = stages.Zip(record.Stages).All(pair => ReferenceEquals(pair.First, pair.Second)) ? record : record with { Stages = stages };
                return string.Equals(record.Name, name, StringComparison.Ordinal) ? named : Renamed(named, name);
            }),
        ];

        string StageName(IReadOnlyList<ProjectRecord> newest, string key)
        {
            var same = newest.SelectMany(held => held.Stages).Where(stage => string.Equals(places.KeyOf(stage.Id), key, StringComparison.Ordinal)).ToList();
            return (same.Find(stage => !same.Exists(stage.WasReplacedBy)) ?? same[0]).Name;
        }

        // A name another record of the project had before is an earlier one, unless each had the other's.
        static bool Replaced(ProjectRecord held, ProjectRecord other) =>
            other.Formerly.Contains(held.Name, StringComparer.Ordinal) && !held.Formerly.Contains(other.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// A record given new stages, with the IDs of a project or stage of the same name that only links hold, its record lost, as earlier ones:
    /// refusals made for it reach the one that takes its place, and a yes doesn't.
    /// </summary>
    /// <param name="record">The record, its new stages last.</param>
    /// <param name="held">How many of its stages it had before.</param>
    /// <param name="places">The projects before it was given them.</param>
    /// <param name="items">Reads the vault's items, when a stage is new.</param>
    private static ProjectRecord FollowingLost(ProjectRecord record, int held, ProjectPlaces places, Func<IReadOnlyCollection<IdentifiedItem>> items)
    {
        if (record.Stages.Count == held)
        {
            return record;
        }

        var given = record.Stages.Skip(held).DistinctBy(stage => stage.Name, StringComparer.Ordinal).ToDictionary(stage => stage.Name, stage => stage.Id, StringComparer.Ordinal);
        List<ProjectAlias> lost = [];

        foreach (var link in items().SelectMany(item => item.EarlierIdentities.Append(item.Identity).OfType<ItemIdentity>()).SelectMany(identity => identity.Links)
            .Where(link => link.Named?.Project == record.Name))
        {
            var isOwn = string.Equals(places.KeyOf(link.Project), places.KeyOf(record.Id), StringComparison.Ordinal);

            if (!isOwn && !places.Knows(link.Project))
            {
                lost.Add(new ProjectAlias(link.Project, record.Id));
            }

            if ((isOwn || !places.Knows(link.Project)) && link.Stage.Length > 0 && !places.Knows(link.Stage) && given.TryGetValue(link.Named!.Environment, out var stage))
            {
                lost.Add(new ProjectAlias(link.Stage, stage));
            }
        }

        return record with { Earlier = [.. record.Earlier.Concat(lost.Where(alias => alias.Id != alias.Is)).Distinct()] };
    }

    /// <summary>
    /// Makes again what the items' links show and no record holds: a project whose record was lost, and a stage a merge dropped, each under
    /// its own ID and the name most of its items' tags spell.
    /// </summary>
    /// <param name="stored">The records as the vault holds them.</param>
    /// <param name="items">The vault's items.</param>
    /// <param name="write">Writes one record.</param>
    internal static void Rebuild(
        IReadOnlyList<StoredProjectRecord> stored, IReadOnlyList<IdentifiedItem> items, Func<Guid?, string, IReadOnlyDictionary<string, string>, bool> write)
    {
        ProjectPlaces places = new(Parse(stored));
        var links = items.Where(item => !item.InTrash && !item.IsUnclear)
            .SelectMany(item => (item.Identity?.Links ?? []).Where(link => link.State == LinkState.Member && link.Stage.Length > 0 && link.Named is { } named && item.Named.Contains(named)))
            .ToList();

        // A project or stage with members of its own comes back as itself, not as an earlier ID of another of its name.
        var shown = links.SelectMany(link => new[] { places.KeyOf(link.Project), places.KeyOf(link.Stage) }).ToHashSet(StringComparer.Ordinal);

        foreach (var project in links.GroupBy(link => places.KeyOf(link.Project), StringComparer.Ordinal))
        {
            var held = places.Find(project.Key);

            if (held is null ? places.Knows(project.Key) : !held.IsLive)
            {
                continue;
            }

            List<ProjectStageId> missing =
            [
                .. project.GroupBy(link => places.KeyOf(link.Stage), StringComparer.Ordinal)
                    .Where(stage => !places.Knows(stage.Key))
                    .Select(stage => new ProjectStageId(stage.Key, Commonest(stage.Select(link => link.Named!.Environment))))
                    .OrderBy(stage => stage.Name, StringComparer.Ordinal),
            ];

            if (held is null || missing.Count > 0)
            {
                var record = held?.Records[0] ?? Named(project.Key, Commonest(project.Select(link => link.Named!.Project)));
                var rebuilt = FollowingLost(record with { Stages = [.. record.Stages, .. missing] }, record.Stages.Count, places, () => items);
                write(record.Entry, record.Name, Encode(rebuilt with { Earlier = [.. rebuilt.Earlier.Where(alias => !shown.Contains(places.KeyOf(alias.Id)))] }));
            }
        }

        // The names earlier links to it spell are what it was called before.
        ProjectRecord Named(string id, string name) => new(id, name, [], [])
        {
            Formerly =
            [
                .. items.SelectMany(item => item.EarlierIdentities).SelectMany(earlier => earlier.Links)
                    .Where(link => link.Named is not null && string.Equals(places.KeyOf(link.Project), id, StringComparison.Ordinal))
                    .Select(link => link.Named!.Project).Where(former => !string.Equals(former, name, StringComparison.Ordinal))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            ],
        };

        static string Commonest(IEnumerable<string> names) =>
            names.GroupBy(name => name, StringComparer.Ordinal).OrderByDescending(same => same.Count()).ThenBy(same => same.Key, StringComparer.Ordinal).First().Key;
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
        // A deleted project's record only keeps what its IDs were.
        ProjectPlaces places = new(records);
        records = [.. records.Where(record => places.Find(places.KeyOf(record.Id)) is { IsLive: true })];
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

    internal static ProjectRecord? Find(IReadOnlyList<ProjectRecord> records, string project) =>
        Group(records, project) is [var primary, ..] ? primary : null;

    /// <summary>Every record of the projects a name means, the primary first; none for a deleted project.</summary>
    /// <remarks>Two projects made apart under one name answer as one here, where a person's commands and references go by the name; an agent's rules go by <see cref="ProjectMemberships"/>.</remarks>
    internal static IReadOnlyList<ProjectRecord> Group(IReadOnlyList<ProjectRecord> records, string project)
    {
        if (!records.Any(record => string.Equals(record.Name, project, StringComparison.Ordinal)))
        {
            return [];
        }

        var group = new ProjectPlaces(records).LiveNamed(project).SelectMany(place => place.Records).ToHashSet(ReferenceEqualityComparer.Instance);
        return [.. records.Where(group.Contains)];
    }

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

    /// <summary>Every ID the records hold in any part, which a new one may not repeat.</summary>
    internal static HashSet<string> Taken(IReadOnlyList<ProjectRecord> records) =>
        [.. records.SelectMany(record => IdsOf(record).Concat(record.Removed).Concat(record.Same.Concat(record.Earlier).SelectMany(alias => new[] { alias.Id, alias.Is })).Concat(record.Marks.SelectMany(mark => mark.Off)))];

    private static ProjectRecord? Decode(StoredProjectRecord stored)
    {
        if (!stored.Fields.TryGetValue(IdField, out var id) || !ProjectIds.IsValid(id)
            || !stored.Fields.TryGetValue(NameField, out var name) || name.Length == 0)
        {
            return null;
        }

        List<ProjectStageId> stages = [];
        List<ProjectVariableId> variables = [];

        foreach (var (item, later) in Objects(stored.Fields.GetValueOrDefault(StagesField), _stageParts))
        {
            if (Text(item, "id") is { } stageId && ProjectIds.IsValid(stageId) && Text(item, "name") is { Length: > 0 } stage)
            {
                stages.Add(new ProjectStageId(stageId, stage) { Later = later });
            }
        }

        var formerNames = FormerStageNames(stored.Fields.GetValueOrDefault(StagesField));
        stages = stages.ConvertAll(stage => formerNames.GetValueOrDefault(stage.Id) is { Count: > 0 } former ? stage with { Formerly = [.. former.Where(name => !string.Equals(name, stage.Name, StringComparison.Ordinal))] } : stage);

        foreach (var (item, later) in Objects(stored.Fields.GetValueOrDefault(VariablesField), _variableParts))
        {
            if (Text(item, "id") is { } variableId && ProjectIds.IsValid(variableId)
                && Text(item, "item") is { Length: > 0 } uuid && Text(item, "field") is { Length: > 0 } field)
            {
                variables.Add(new ProjectVariableId(variableId, uuid, field) { Later = later });
            }
        }

        return new ProjectRecord(id, name, stages, variables)
        {
            Entry = stored.Entry,
            Created = stored.Created,
            Removed = [.. Strings(stored.Fields.GetValueOrDefault(RemovedField)).Where(ProjectIds.IsValid).Distinct(StringComparer.Ordinal)],
            Formerly = [.. Strings(stored.Fields.GetValueOrDefault(FormerlyField)).Where(former => former.Length > 0 && !string.Equals(former, name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
            Picks = [.. Objects(stored.Fields.GetValueOrDefault(PicksField), _pickParts)
                .Where(each => each.Members is var item && Text(item, "stage") is { } stage && ProjectIds.IsValid(stage) && Text(item, "variable") is { } variable && ProjectIds.IsValid(variable))
                .Select(each => new ProjectPick(each.Members["stage"], each.Members["variable"]) { At = Time(Text(each.Members, "at")), Later = each.Later })
                .Distinct()],
            Marks = Marks(stored.Fields.GetValueOrDefault(NotSecretField)),
            Modified = stored.Modified,
            Same = Aliases(SameField, deleted: false),
            Earlier = Aliases(EarlierField, deleted: true),
        };

        static DateTimeOffset? Time(string? text) =>
            DateTimeOffset.TryParseExact(text, _time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

        IReadOnlyList<ProjectAlias> Aliases(string field, bool deleted) =>
        [
            .. Objects(stored.Fields.GetValueOrDefault(field), []).Select(each => each.Members)
                .Where(item => ProjectIds.IsValid(Text(item, "id")) && (ProjectIds.IsValid(Text(item, "is")) || (deleted && Text(item, "is") is "")))
                .Select(item => new ProjectAlias(item["id"], item["is"]))
                .Distinct(),
        ];
    }

    /// <summary>Each object of a JSON list, as a dictionary of its string members and the members that are not <paramref name="known"/>; nothing for text that is not one.</summary>
    private static List<(Dictionary<string, string> Members, string? Later)> Objects(string? json, string[] known) =>
        Elements(json, JsonValueKind.Object, element => (element.EnumerateObject()
            .Where(member => member.Value.ValueKind == JsonValueKind.String)
            .DistinctBy(member => member.Name, StringComparer.Ordinal)
            .ToDictionary(member => member.Name, member => member.Value.GetString()!, StringComparer.Ordinal), LaterParts.Of(element, known)));

    /// <summary>Each string of a JSON list; nothing for text that is not one.</summary>
    /// <summary>Each stage's former names by its ID, read from the stages' JSON.</summary>
    private static Dictionary<string, List<string>> FormerStageNames(string? json) =>
        Elements(json, JsonValueKind.Object, stage => (
                Id: stage.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : string.Empty,
                Names: stage.TryGetProperty("formerly", out var names) && names.ValueKind == JsonValueKind.Array
                    ? names.EnumerateArray().Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList()
                    : []))
            .GroupBy(stage => stage.Id, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.First().Names, StringComparer.Ordinal);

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
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A text that is none, such as half a character, is the InvalidOperationException.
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
                    WriteTime(writer, pick.At);
                    LaterParts.Write(writer, pick.Later);
                    writer.WriteEndObject();
                }
            });
        }

        if (record.Marks.Count > 0)
        {
            fields[NotSecretField] = JsonOf(record.Marks);
        }

        WriteAliases(SameField, record.Same);
        WriteAliases(EarlierField, record.Earlier);
        return fields;

        static void WriteTime(Utf8JsonWriter writer, DateTimeOffset? at)
        {
            if (at is { } time)
            {
                writer.WriteString("at", time.UtcDateTime.ToString(_time, CultureInfo.InvariantCulture));
            }
        }

        void WriteAliases(string field, IReadOnlyList<ProjectAlias> aliases)
        {
            if (aliases.Count == 0)
            {
                return;
            }

            fields[field] = Json(writer =>
            {
                foreach (var alias in aliases.OrderBy(alias => alias.Id, StringComparer.Ordinal).ThenBy(alias => alias.Is, StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", alias.Id);
                    writer.WriteString("is", alias.Is);
                    writer.WriteEndObject();
                }
            });
        }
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

                if (stage.Formerly.Count > 0)
                {
                    writer.WriteStartArray("formerly");
                    Each(writer, stage.Formerly);
                    writer.WriteEndArray();
                }

                LaterParts.Write(writer, stage.Later);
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
                LaterParts.Write(writer, variable.Later);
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

    private static IReadOnlyList<ProjectKeyMark> Marks(string? json)
    {
        return ProjectKeyMark.Join(Elements(json, JsonValueKind.Object, Mark).OfType<ProjectKeyMark>());

        static ProjectKeyMark? Mark(JsonElement item) =>
            item.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } name
                ? new ProjectKeyMark(name, Ids(item, "off") ?? [], Ids(item, "seen"))
                : null;

        static IReadOnlyList<string>? Ids(JsonElement item, string member) =>
            item.TryGetProperty(member, out var ids) && ids.ValueKind == JsonValueKind.Array
                ? [.. ids.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!).Where(ProjectIds.IsValid).Distinct(StringComparer.Ordinal)]
                : null;
    }

    private static string JsonOf(IReadOnlyList<ProjectKeyMark> marks)
    {
        return Json(writer =>
        {
            foreach (var mark in marks)
            {
                writer.WriteStartObject();
                writer.WriteString("key", mark.Key);
                WriteIds(writer, "seen", mark.Seen);
                WriteIds(writer, "off", mark.Off);
                writer.WriteEndObject();
            }
        });

        static void WriteIds(Utf8JsonWriter writer, string member, IReadOnlyList<string>? ids)
        {
            if (ids is null)
            {
                return;
            }

            writer.WriteStartArray(member);

            foreach (var id in ids)
            {
                writer.WriteStringValue(id);
            }

            writer.WriteEndArray();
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
