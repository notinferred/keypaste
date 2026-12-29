using System.Globalization;

namespace Keypaste.Core;

/// <summary>One environment variable read out of a vault.</summary>
/// <remarks>Its constructor is written out so it has no <c>Deconstruct</c>, which would hand its value out under a name no ban sees.</remarks>
public sealed record EnvVariable
{
    /// <summary>One variable.</summary>
    /// <param name="key">Its name.</param>
    /// <param name="value">Its value.</param>
    public EnvVariable(string key, string value) => (Key, Value) = (key, value);

    /// <summary>The variable's name, which is its field's.</summary>
    public string Key { get; init; }

    /// <summary>The variable's value; a File variable's content as base64, until it is served (<see cref="Launch.ServedFiles"/>).</summary>
    public string Value { get; init; }

    /// <summary>Whether it is a File variable: an item's attachment, which reaches a run as the path it is served at, never as its value.</summary>
    public bool IsFile { get; init; }

    /// <summary>Its name.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => Key;
}

/// <summary>One profile of a project, as a listing shows it.</summary>
/// <param name="Name">The profile's name.</param>
/// <param name="IsProtected">Whether every release through a session is asked about live (<see cref="EnvProfileNames.IsProtected"/>).</param>
public sealed record EnvProfileInfo(string Name, bool IsProtected);

/// <summary>
/// Writes and removes a project's variables: a new variable with a value of its own becomes its own item in the project's
/// <c>env/&lt;project&gt;</c> folder, and an existing one is written where it lives.
/// </summary>
/// <remarks>
/// <para>
/// The writes live here rather than in a front end because the CLI and the desktop write projects
/// in exactly the same shape, and the one-core rule in docs/ARCHITECTURE.md does not allow that rule to be written
/// down twice. Reading a project is <see cref="EnvResolution"/>'s and <see cref="ProjectCatalog"/>'s.
/// </para>
/// <para>
/// A variable's own item is an ordinary item: titled with the variable's name, its value in a field of the same name, typed, and
/// tagged <c>env:&lt;project&gt;[:&lt;stage&gt;]</c>. The tag alone puts it in the project; the folder only places it.
/// </para>
/// <para>
/// Deliberately not <see cref="IDisposable"/>: it borrows a vault rather than owning one, so it
/// adds no lifetime of its own to manage.
/// </para>
/// </remarks>
/// <param name="vault">The open vault to work in. The caller retains ownership of it.</param>
public sealed class EnvStore(Vault vault)
{
    private readonly Vault _vault = vault ?? throw new ArgumentNullException(nameof(vault));

    /// <summary>Where a new variable's own item goes when no item of that name is there yet: <c>env/&lt;project&gt;/&lt;KEY&gt;</c>.</summary>
    /// <param name="project">The project name.</param>
    /// <param name="key">The variable's name, which titles the item.</param>
    /// <returns>The item's name, whether or not it exists.</returns>
    public static EntryName VariableItem(string project, string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return new EntryName(EnvConvention.GroupPath(project), key);
    }

    /// <summary>
    /// The item a new variable would be created as: <see cref="VariableItem"/>, or that title followed by <c> (2)</c>, <c> (3)</c> and
    /// so on when another item, such as the same variable's item for another stage, holds the title already.
    /// </summary>
    /// <param name="project">The project name.</param>
    /// <param name="key">The variable's name.</param>
    /// <returns>A name no item has.</returns>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public EntryName NewItemFor(string project, string key)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);

        return FreeName(Taken(_vault.ReadEnvSnapshot()), project, key);
    }

    /// <summary>Plans writing variables to one stage of a project, checking everything before anything is written.</summary>
    /// <param name="project">The project name.</param>
    /// <param name="environment">The stage's name.</param>
    /// <param name="variables">The variables and their values, each name once.</param>
    /// <param name="entry">The item a new variable goes on, which must be tagged into the stage, and the one written when several hold a variable; null to give each new variable its own item.</param>
    /// <param name="types">The type to store for a variable, by name; a new variable not named here gets <see cref="FieldTypeGuesser"/>'s guess, and an existing one keeps its type.</param>
    /// <returns>What writing would do, or why it cannot, naming each variable and item concerned.</returns>
    /// <remarks>
    /// An existing variable is written where it lives, on the tagged item holding it. A new one must be a field a project releases
    /// (<see cref="EnvConvention.IsVariableField"/> for the item it goes on, and no standard name). A variable several items hold,
    /// unless <paramref name="entry"/> is one of them, and one differing from another only in case, are refused.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public EnvWritePlan Plan(
        string project,
        string environment,
        IReadOnlyList<KeyValuePair<string, string>> variables,
        EntryName? entry = null,
        IReadOnlyDictionary<string, FieldType>? types = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(variables);

        if (!ProjectTag.TryFor(project, environment, out var tag, out var invalid))
        {
            return EnvWritePlan.Refused(project, environment, invalid);
        }

        var judged = Judge(_vault.ReadEnvSnapshot(), project, environment, variables, entry, types);
        var distinct = judged with { Refusals = [.. judged.Refusals.DistinctBy(refusal => refusal.Value, StringComparer.Ordinal)] };
        return distinct.ToPlan(project, environment, tag);
    }

    /// <summary>
    /// Judges each variable on its own, as <see cref="Plan"/> does with no item named, and plans writing only those nothing refuses:
    /// what a preview shows row by row.
    /// </summary>
    /// <param name="project">The project name, which must be valid with <paramref name="environment"/>.</param>
    /// <param name="environment">The stage's name.</param>
    /// <param name="variables">The variables and their values, each name once.</param>
    /// <param name="types">The type to store for a variable, by name, as <see cref="Plan"/> takes them.</param>
    /// <param name="refused">Each refused variable with why, naming items and never a value, in the order given.</param>
    /// <returns>The plan of every variable not refused, with no refusal of its own.</returns>
    internal EnvWritePlan PlanEach(
        string project,
        string environment,
        IReadOnlyList<KeyValuePair<string, string>> variables,
        IReadOnlyDictionary<string, FieldType>? types,
        out IReadOnlyList<KeyValuePair<string, string>> refused)
    {
        if (!ProjectTag.TryFor(project, environment, out var tag, out var invalid))
        {
            refused = [];
            return EnvWritePlan.Refused(project, environment, invalid);
        }

        var judged = Judge(_vault.ReadEnvSnapshot(), project, environment, variables, entry: null, types);
        refused = judged.Refusals;
        return (judged with { Refusals = [] }).ToPlan(project, environment, tag);
    }

    /// <summary>
    /// The field each variable could be linked to rather than copied: the one field, released as its value, of an item neither in the project's own
    /// folder nor tagged into the project that holds the same value, for a value <see cref="FieldTypeGuesser"/> would not show in the clear.
    /// </summary>
    /// <param name="project">The project name.</param>
    /// <param name="variables">The variables and their values.</param>
    /// <returns>Each variable with an offer, by name; one whose value no field or several fields hold has none.</returns>
    /// <remarks>Every candidate item is read whatever matches, and only names leave: a value is compared here and never returned.</remarks>
    internal IReadOnlyDictionary<string, EntryReference> LinkOffers(string project, IReadOnlyList<KeyValuePair<string, string>> variables)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(variables);

        var wanted = variables
            .Where(variable => variable.Value.Length > 0
                && !variable.Value.StartsWith(KpReferences.Scheme, StringComparison.Ordinal)
                && FieldTypes.Of(FieldTypeGuesser.Guess(variable.Key, variable.Value, isProtected: false)).Group != FieldMenuGroup.CanBeShown)
            .ToList();
        Dictionary<string, List<EntryReference>> found = new(StringComparer.Ordinal);

        if (wanted.Count == 0)
        {
            return new Dictionary<string, EntryReference>(StringComparer.Ordinal);
        }

        var own = EnvConvention.GroupPath(project);

        // An item already in the project holds its variables, so linking to one could make a variable name itself.
        var inProject = _vault.ReadEnvSnapshot().Entries.Where(entry => entry.IsTaggedInto(project)).Select(entry => entry.Name).ToHashSet();

        foreach (var entry in _vault.ReadEntries())
        {
            var name = EntryName.Of(entry) with { Uuid = entry.Uuid };

            if (string.Equals(entry.GroupPath, own, StringComparison.Ordinal) || inProject.Contains(name) || entry.Title.Length == 0 || entry.Uuid is null)
            {
                continue;
            }

            IReadOnlyList<EntryField> fields;

            try
            {
                fields = _vault.Fields(name) ?? [];
            }
            catch (VaultException)
            {
                // Two items under one path: no reference names either.
                continue;
            }

            List<(string Field, string Value)> held = entry.Password.Length > 0 ? [("password", entry.Password)] : [];

            foreach (var field in fields)
            {
                var type = _vault.TypeOfCustom(name, field.Name);

                if (FieldRelease.Reaches(type) && FieldTypes.Of(type).Release == ReleaseForm.Value && _vault.ReadField(name, field.Name) is { Length: > 0 } value)
                {
                    held.Add((field.Name, value));
                }
            }

            foreach (var (key, value) in wanted)
            {
                foreach (var (field, stored) in held)
                {
                    if (CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(value), System.Text.Encoding.UTF8.GetBytes(stored)))
                    {
                        (found.TryGetValue(key, out var list) ? list : found[key] = []).Add(new EntryReference(name, field));
                    }
                }
            }
        }

        return found.Where(pair => pair.Value.Count == 1).ToDictionary(pair => pair.Key, pair => pair.Value[0], StringComparer.Ordinal);
    }

    /// <summary>Whether a variable's value may be stored as this type by a person naming it, such as <c>project set --type</c>, and if not, why.</summary>
    /// <param name="type">The type named.</param>
    /// <param name="error">Why not, otherwise empty.</param>
    /// <returns>False for a File, a Passkey and a Reference, which hold no value typed in.</returns>
    public static bool IsSettableType(FieldType type, out string error)
    {
        error = type switch
        {
            FieldType.File => "a variable typed file is not written this way yet",
            FieldType.Passkey => "a passkey holds no value a variable can be given",
            FieldType.Reference => "a reference is made by linking to the item that holds the value, not typed in",
            _ => string.Empty,
        };

        return error.Length == 0;
    }

    /// <summary>Each variable's write, and each refusal with its variable.</summary>
    private sealed record Judgement(
        List<EnvKeyWrite> Keys,
        Dictionary<string, string> Values,
        IReadOnlyList<KeyValuePair<string, string>> Refusals)
    {
        public EnvWritePlan ToPlan(string project, string environment, string tag) =>
            Refusals.Count > 0
                ? EnvWritePlan.Refused(project, environment, string.Join("; ", Refusals.Select(refusal => refusal.Value)))
                : new EnvWritePlan(project, environment, [.. Keys.OrderBy(key => key.Key, StringComparer.Ordinal)], Values, tag, null);
    }

    /// <summary>Judges every variable against the vault: where it lives or goes, as what type, or why not.</summary>
    private static Judgement Judge(
        EnvSnapshot snapshot,
        string project,
        string environment,
        IReadOnlyList<KeyValuePair<string, string>> variables,
        EntryName? entry,
        IReadOnlyDictionary<string, FieldType>? types)
    {
        var members = EnvResolution.Members(snapshot, project, environment, out _);
        var notSecret = Projects.ProjectRecords.NotSecret(Projects.ProjectRecords.Parse(snapshot.Records), project);
        var where = $"'{project}/{environment}'";
        var taken = Taken(snapshot);
        List<KeyValuePair<string, string>> refusals = [];
        List<EnvKeyWrite> keys = [];
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        string? entryProblem = entry is null ? null : JudgeEntry(snapshot, entry, project, environment);
        var entryAlso = entry is null ? [] : AlsoIn(snapshot, entry, project, environment);

        foreach (var (key, value) in variables)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);

            values[key] = value;
            var holding = members.Where(member => string.Equals(member.Key, key, StringComparison.Ordinal)).ToList();
            FieldType? given = types is not null && types.TryGetValue(key, out var named) ? named : null;

            if (members.FirstOrDefault(member => string.Equals(member.Key, key, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(member.Key, key, StringComparison.Ordinal)) is { } alike)
            {
                refusals.Add(new(key, $"{where} already has '{alike.Key}', which differs from '{key}' only in case ({Where([alike])})"));
                continue;
            }

            if (FieldReferences.Unkept(value) is { } unkept)
            {
                refusals.Add(new(key, $"{key} {unkept}"));
                continue;
            }

            if (given is { } typed && !FitsType(key, value, typed, out var misfit))
            {
                refusals.Add(new(key, misfit));
                continue;
            }

            if (entry is not null && holding.Count > 1 && holding.Where(member => member.Entry.Name == entry).ToList() is { Count: > 0 } chosen)
            {
                holding = chosen;
            }

            if (holding.Count > 1)
            {
                refusals.Add(new(key, $"{key} is on more than one item ({Where(holding)}); name the one to write"));
                continue;
            }

            if (holding.Count == 1)
            {
                var member = holding[0];

                if (!FieldNameRules.IsWritable(key, out var unwritable))
                {
                    refusals.Add(new(key, $"{unwritable} ({Where([member])})"));
                    continue;
                }

                var shows = member.Entry.IsNotSecret(member.Field);
                FieldType? becomes = given is null ? null : Projects.NotSecretKeys.TypeFor(shows, key, value, given);
                var retyped = becomes is { } retype && retype != member.Entry.TypeOf(member.Field);
                keys.Add(new EnvKeyWrite(
                    key,
                    string.Equals(member.Value, value, StringComparison.Ordinal) && !retyped ? EnvWriteChange.Unchanged : EnvWriteChange.Replaces,
                    member.Entry.Name,
                    member.Field)
                {
                    AlsoIn = member.Entry.AlsoIn(project, environment),
                    IsOwnItem = EnvConvention.IsHomeGroup(member.Entry.GroupNames, project),
                    Type = retyped ? becomes : null,
                    IsProtected = !shows || (retyped && Projects.NotSecretKeys.Protects(shows, becomes!.Value)),
                    HeldType = member.Entry.TypeOf(member.Field),
                });
                continue;
            }

            var kept = entry is not null ? null : snapshot.Entries.FirstOrDefault(own =>
                own.IsTaggedInto(project, environment) && string.Equals(Projects.ProjectTable.KeptName(own, project), key, StringComparison.Ordinal)
                && own.AlsoIn(project, environment).Count == 0)?.Name;
            var target = entry ?? kept ?? FreeName(taken, project, key);
            var onOwnItem = entry is null;

            if (!IsNewFieldName(key, target.Title, out var badName))
            {
                refusals.Add(new(key, badName));
                continue;
            }

            if (entryProblem is not null)
            {
                refusals.Add(new(key, entryProblem));
                continue;
            }

            if (entry is null)
            {
                taken.Add(target);
            }

            // Only an item of the project's own shows a marked key's value.
            var isNotSecret = notSecret.Contains(key) && entry is null;
            var type = Projects.NotSecretKeys.TypeFor(isNotSecret, key, value, given);

            keys.Add(new EnvKeyWrite(key, EnvWriteChange.New, target, key)
            {
                AlsoIn = entry is null ? [] : entryAlso,
                IsOwnItem = onOwnItem,
                CreatesItem = entry is null && kept is null,
                Type = type,
                TypeGuessed = given is null && Projects.NotSecretKeys.IsNeverShown(type),
                IsProtected = Projects.NotSecretKeys.Protects(isNotSecret, type),
            });
        }

        return new Judgement(keys, values, refusals);
    }

    /// <summary>Whether a value reads as the type a person named for it, and if not, why, naming no value.</summary>
    private static bool FitsType(string key, string value, FieldType type, out string error)
    {
        if (type != FieldType.Reference && !IsSettableType(type, out error))
        {
            error = $"{key}: {error}";
            return false;
        }

        error = type switch
        {
            FieldType.Reference when !FieldReferences.TryTarget(value, out _) =>
                $"{key} is typed reference, so its value names the field that holds it",
            FieldType.Date when value.Length > 0 && !FieldTypes.TryReadDate(value, out _) =>
                $"{key} is typed date, so its value is written {FieldTypes.DateFormat}",
            FieldType.Checkbox when !string.Equals(value, "true", StringComparison.Ordinal) && !string.Equals(value, "false", StringComparison.Ordinal) =>
                $"{key} is typed checkbox, so its value is true or false",
            _ => string.Empty,
        };

        return error.Length == 0;
    }

    /// <summary>Every item's name, live or not, so a created item never takes one.</summary>
    private static HashSet<EntryName> Taken(EnvSnapshot snapshot) => [.. snapshot.Entries.Select(entry => entry.Name)];

    /// <summary><see cref="VariableItem"/>, or the first of its titles followed by <c> (n)</c> that no item has.</summary>
    private static EntryName FreeName(HashSet<EntryName> taken, string project, string key)
    {
        var name = VariableItem(project, key);
        var free = name;

        for (var n = 2; taken.Contains(free); n++)
        {
            free = new EntryName(name.GroupPath, string.Create(CultureInfo.InvariantCulture, $"{name.Title} ({n})"));
        }

        return free;
    }

    /// <summary>The other environments the entry named <paramref name="name"/> serves; none when no single live entry has that name.</summary>
    private static IReadOnlyList<ProjectMembership> AlsoIn(EnvSnapshot snapshot, EntryName name, string project, string environment) =>
        snapshot.Entries.Where(entry => !entry.IsInReservedGroup && entry.Name == name).ToList() is [var only]
            ? only.AlsoIn(project, environment)
            : [];

    /// <summary>Writes every new and replaced variable of a plan: one created item for each new variable of its own, and one revision per other item. The caller must <see cref="Vault.Save"/> to persist it.</summary>
    /// <param name="plan">A plan made against this vault, with no refusal.</param>
    /// <param name="rejection">What could not be written, when this returns false.</param>
    /// <returns>Whether every variable was written. When false, the caller must not save.</returns>
    /// <remarks>
    /// Every value is written protected but a marked key's (<see cref="Projects.NotSecretKeys"/>); one replaced without a type keeps the type it has. A created item gains no history.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public bool TryApply(EnvWritePlan plan, out string rejection)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Refusal is { } refusal)
        {
            rejection = refusal;
            return false;
        }

        foreach (var writes in plan.ToWrite)
        {
            List<EnvKeyWrite> keys = [.. writes];

            if (keys is [{ CreatesItem: true, Type: { } type } created])
            {
                _vault.CreateVariableItem(created.Entry, plan.Tag, new FieldWrite(created.Key, plan.Value(created.Key), created.IsProtected, type, created.TypeGuessed));
                continue;
            }

            var written = keys.Any(key => key.Type is not null)
                ? _vault.EditItem(writes.Key, new ItemEdit
                {
                    Fields = [.. keys.Select(key => new FieldEdit(
                        key.Change == EnvWriteChange.New ? null : key.Field,
                        key.Field,
                        plan.Value(key.Key),
                        key.IsProtected ? true : null,
                        key.Type,
                        key.TypeGuessed))],
                }).Outcome != ItemEditOutcome.NothingMatched
                : _vault.SetFields(writes.Key, [.. keys.Select(key => new FieldWrite(key.Field, plan.Value(key.Key), key.IsProtected ? true : null))]);

            if (!written)
            {
                rejection = $"{EntryName.Shown(writes.Key)} could not be found to write";
                return false;
            }
        }

        rejection = string.Empty;
        return true;
    }

    /// <summary>Sets one variable of a stage where it lives, or gives it its own item. The caller must <see cref="Vault.Save"/> to persist it.</summary>
    /// <param name="project">The project name.</param>
    /// <param name="environment">The stage's name.</param>
    /// <param name="key">The variable's name.</param>
    /// <param name="value">The value. An empty value is allowed, matching <c>KEY=</c> in a .env file.</param>
    /// <param name="entry">The item a new variable goes on, and the one written when several hold it; null for its own item.</param>
    /// <param name="type">The type to store, or null to guess a new variable's and keep an existing one's.</param>
    /// <returns>The plan as written: its one key says what changed and where, and <see cref="EnvWritePlan.Refusal"/> why nothing did.</returns>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    /// <exception cref="VaultException">The vault refused the write, and nothing was changed.</exception>
    public EnvWritePlan Set(string project, string environment, string key, string value, EntryName? entry = null, FieldType? type = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        var plan = Plan(project, environment, [new(key, value)], entry, type is { } typed ? new Dictionary<string, FieldType>(StringComparer.Ordinal) { [key] = typed } : null);

        return plan.WritesAnything && !TryApply(plan, out var rejection)
            ? EnvWritePlan.Refused(project, environment, rejection)
            : plan;
    }

    /// <summary>Removes one key of an environment from where it lives. The caller must <see cref="Vault.Save"/> to persist it.</summary>
    /// <param name="project">The project name.</param>
    /// <param name="environment">The environment's name.</param>
    /// <param name="key">The variable's name, matched exactly.</param>
    /// <param name="entry">The entry to remove it from, when several hold it; null for the one that does.</param>
    /// <returns>What happened and where.</returns>
    /// <remarks>
    /// A field leaves its entry as an edit, so the entry's history keeps the value. An item left holding nothing else moves to Trash, where it
    /// can be restored, unless it is the last item of a stage it is in, which stays listed until the stage itself is removed, or the vault has no Trash.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The vault has been disposed.</exception>
    public EnvRemoval Remove(string project, string environment, string key, EntryName? entry = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(key);

        if (!EnvProfileNames.IsValid(environment, out _))
        {
            return new EnvRemoval(EnvRemoveOutcome.NothingMatched, null, string.Empty);
        }

        var snapshot = _vault.ReadEnvSnapshot();
        var holding = EnvResolution.Members(snapshot, project, environment, out _)
            .Where(member => string.Equals(member.Key, key, StringComparison.Ordinal) && (entry is null || member.Entry.Name == entry))
            .ToList();

        if (holding.Count == 0)
        {
            return new EnvRemoval(EnvRemoveOutcome.NothingMatched, null, string.Empty);
        }

        if (holding.Count > 1)
        {
            return new EnvRemoval(EnvRemoveOutcome.Ambiguous, null, $"{key} is on more than one item ({Where(holding)}); name the one to remove from");
        }

        var source = holding[0].Source;

        if (!FieldNameRules.IsWritable(key, out var unwritable))
        {
            return new EnvRemoval(EnvRemoveOutcome.Refused, source, $"{unwritable} ({EntryName.Shown(source.Entry)})");
        }

        if (LeavesNothing(snapshot, holding[0].Entry, source.HeldBy, key))
        {
            return _vault.RemoveEntry(source.Entry) == DeletionOutcome.Recycled
                ? new EnvRemoval(EnvRemoveOutcome.ItemTrashed, source, string.Empty)
                : new EnvRemoval(EnvRemoveOutcome.NothingMatched, null, string.Empty);
        }

        return _vault.RemoveField(source.Entry, key)
            ? new EnvRemoval(EnvRemoveOutcome.FieldRemoved, source, string.Empty)
            : new EnvRemoval(EnvRemoveOutcome.NothingMatched, null, string.Empty);
    }

    /// <summary>Whether an item goes to Trash with its one variable: it holds nothing else, and no stage is lost with it.</summary>
    internal bool LeavesNothing(EnvSnapshot snapshot, EnvEntry holder, EntryName item, string key) =>
        _vault.RecyclesItems && HoldsOnly(item, key) && KeepsEveryStage(snapshot, holder);

    /// <summary>Whether an item holds nothing but the one field: no standard value, no other custom field and no attachment.</summary>
    private bool HoldsOnly(EntryName item, string key) =>
        _vault.Find(item) is { } held
        && held.Username.Length == 0 && held.Password.Length == 0 && held.Url.Length == 0 && held.Notes.Length == 0
        && _vault.Fields(item) is [var only] && string.Equals(only.Name, key, StringComparison.Ordinal)
        && _vault.Attachments(item) is null or { Count: 0 };

    /// <summary>Whether every stage the item is tagged into has another live item, so trashing it lists no stage the fewer.</summary>
    private static bool KeepsEveryStage(EnvSnapshot snapshot, EnvEntry holder) =>
        holder.Memberships.All(stage => snapshot.Entries.Any(other =>
            other.Name != holder.Name && !other.IsInReservedGroup && other.IsTaggedInto(stage.Project, stage.Environment)));

    /// <summary>Whether a key may become a new field of a project, and if not, why.</summary>
    /// <param name="key">The variable's name.</param>
    /// <param name="title">The title of the item it goes on, which, when it names the field, lets a lower-case name be a variable too.</param>
    /// <param name="error">Why not, otherwise empty.</param>
    /// <returns>Whether a project would release a field of that name.</returns>
    public static bool IsNewFieldName(string key, string title, out string error)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (FieldNameRules.IsStandard(key))
        {
            error = $"'{key}' is named like one of an item's standard fields, which no project releases as a variable";
            return false;
        }

        ArgumentNullException.ThrowIfNull(title);

        if (!EnvConvention.IsVariableField(key, title))
        {
            error = EnvConvention.IsAnyVariableName(key) && !EnvConvention.IsEnvNamedField(key)
                ? $"'{key}' cannot be a variable on this item: a lower-case variable is the field of the item titled with its name, and elsewhere a variable is named with capital letters, digits and '_', starting with a letter and not with KPEX_, KPXC_ or KP2A_"
                : $"'{key}' cannot be a project's variable: a variable is named with letters, digits and '_', starting with a letter or '_' and not with KPEX_, KPXC_ or KP2A_";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Why a new variable cannot go on the item named, or null.</summary>
    private static string? JudgeEntry(EnvSnapshot snapshot, EntryName target, string project, string environment)
    {
        var shown = EntryName.Shown(target);
        var found = snapshot.Entries
            .Where(entry => !entry.IsInReservedGroup && entry.Name == target)
            .ToList();

        return found.Count switch
        {
            > 1 => $"{shown} names more than one item; rename one",
            0 => $"there is no item {shown}",
            _ when found[0].IsTaggedInto(project, environment) => null,
            _ => $"{shown} is not in '{project}/{environment}'; tag it into the stage first",
        };
    }

    /// <summary>The entries holding some members, as a prompt shows them, in ordinal order.</summary>
    private static string Where(IEnumerable<EnvMember> members) =>
        string.Join(", ", members.Select(member => EntryName.Shown(member.Entry.Name)).Order(StringComparer.Ordinal));
}
