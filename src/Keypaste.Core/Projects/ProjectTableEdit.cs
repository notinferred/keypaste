using System.Globalization;

namespace Keypaste.Core.Projects;

/// <summary>What one change does to a project's table.</summary>
public enum ProjectTableChangeKind
{
    /// <summary>Gives a key a value in one environment: its own, or with a login named, that login's, which changes everywhere it is used.</summary>
    SetValue = 0,

    /// <summary>Has a key take its value in one environment from a login's field.</summary>
    UseLogin = 1,

    /// <summary>Takes a key's value out of one environment.</summary>
    RemoveValue = 2,

    /// <summary>Takes a key out of every environment.</summary>
    RemoveKey = 3,

    /// <summary>Keeps a key's name while no environment has a value for it.</summary>
    KeepName = 4,

    /// <summary>Adds an environment with nothing in it.</summary>
    AddEnvironment = 5,

    /// <summary>Marks a key "not secret", so its values show, as only a person does.</summary>
    MarkNotSecret = 6,

    /// <summary>Takes that mark off, which hides them.</summary>
    MakeSecret = 7,

    /// <summary>Takes out an environment these changes leave empty; one with anything else in it stays.</summary>
    RemoveEnvironment = 8,

    /// <summary>Puts a login back in an environment it was taken out of, by the tag it had there.</summary>
    ReturnLogin = 9,

    /// <summary>Brings back a removed value in its own item, from the recycle bin or with its field, so its type and what is set for agents on it come too.</summary>
    ReturnItem = 10,
}

/// <summary>One change to a project's table.</summary>
/// <param name="Kind">What it does.</param>
/// <param name="Key">The key, empty for a new environment.</param>
/// <param name="Environment">The environment, or null when it is about the whole key.</param>
/// <param name="Value">The new value, for <see cref="ProjectTableChangeKind.SetValue"/>.</param>
/// <param name="Login">The login's field to take the value from, or to write the value to.</param>
public sealed record ProjectTableChange(ProjectTableChangeKind Kind, string Key, string? Environment = null, string? Value = null, ProjectLogin? Login = null)
{
    /// <summary>The tag a <see cref="ProjectTableChangeKind.ReturnLogin"/> puts back, spelled as the login had it.</summary>
    public string? Tag { get; init; }

    /// <summary>What a <see cref="ProjectTableChangeKind.ReturnItem"/> takes back.</summary>
    internal ProjectRemoval? Removal { get; init; }

    /// <summary>What it is about, never the value.</summary>
    /// <returns>The change in words.</returns>
    public override string ToString() => $"{Kind} {Key} {Environment}";
}

/// <summary>An item a save took a key's value from in one environment.</summary>
/// <param name="Key">The key.</param>
/// <param name="Environment">The environment.</param>
/// <param name="From">The item and its field.</param>
/// <param name="Tag">The tag that put the item there, spelled as it had it, when the item left by it; null when its value was removed there.</param>
public sealed record ProjectTaken(string Key, string Environment, ProjectLogin From, string? Tag)
{
    /// <summary>What brings a removed value back in its own item, or null when it left by its tag or nothing kept it.</summary>
    internal ProjectRemoval? Removal { get; init; }

    /// <summary>Whether the item itself can come back, with its field's type and what is set for agents on it.</summary>
    public bool CanReturn => Tag is not null || Removal is not null;

    /// <summary>What puts the item back, by its tag or with its removed value.</summary>
    /// <returns>The change.</returns>
    public ProjectTableChange Return() => new(Tag is null ? ProjectTableChangeKind.ReturnItem : ProjectTableChangeKind.ReturnLogin, Key, Environment, Login: From) { Tag = Tag, Removal = Removal };
}

/// <summary>How a value left the vault: its item is in the recycle bin, or stayed without the field.</summary>
/// <param name="Recycled">The item in the bin, or null when it stayed.</param>
/// <param name="Found">The field before it was removed, or null for an item in the bin.</param>
/// <param name="Left">The item once it was, or null for an item in the bin.</param>
internal sealed record ProjectRemoval(RecycledEntryId? Recycled, FieldState? Found = null, FieldState? Left = null);

/// <summary>Writes the changes made in a project's table, all in one edit of the vault.</summary>
/// <remarks>
/// A change reaches its own environment only. An item of the project's own that is in several is split, so the others keep their value, and
/// a login leaves the environment without losing anything it holds. The one value in several places is a login's, which is one value.
/// </remarks>
public static class ProjectTableEdit
{
    /// <summary>Applies changes in order.</summary>
    /// <param name="vault">The open vault. A refusal leaves it part changed, so the caller takes the edit back.</param>
    /// <param name="project">The project.</param>
    /// <param name="changes">The changes.</param>
    /// <returns>Every item it took a value from, which is what undoing it has to put back.</returns>
    /// <exception cref="VaultException">A name or value is refused, or an item is gone.</exception>
    public static IReadOnlyList<ProjectTaken> Apply(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);

        HashSet<string> environments = [.. EnvironmentsOf(vault.ReadEnvSnapshot(), project)];
        HashSet<string> removed = new(StringComparer.Ordinal);
        HashSet<string> named = new(StringComparer.Ordinal);
        HashSet<string> leaving = new(StringComparer.Ordinal);
        List<ProjectTableChange> returning = [];
        var taking = new Taking();

        foreach (var change in changes)
        {
            if (change.Environment is { } environment)
            {
                _ = TagOf(project, environment);
                environments.Add(environment);
            }

            switch (change.Kind)
            {
                case ProjectTableChangeKind.SetValue:
                    Set(vault, project, change.Key, change.Environment!, change.Value!, change.Login, taking);
                    break;

                case ProjectTableChangeKind.UseLogin:
                    Use(vault, project, change.Key, change.Environment!, change.Login!, taking);
                    break;

                case ProjectTableChangeKind.RemoveValue:
                    named.Add(change.Key);
                    Release(vault, project, change.Key, change.Environment!, taking);
                    break;

                case ProjectTableChangeKind.RemoveKey:
                    removed.Add(change.Key);
                    named.Remove(change.Key);

                    foreach (var held in EnvironmentsOf(vault.ReadEnvSnapshot(), project))
                    {
                        Release(vault, project, change.Key, held, taking);
                    }

                    // A key made again under the name is another one, which nobody marked.
                    NotSecretKeys.MakeSecret(vault, project, change.Key);
                    break;

                case ProjectTableChangeKind.MarkNotSecret:
                    NotSecretKeys.Mark(vault, project, change.Key);
                    break;

                case ProjectTableChangeKind.MakeSecret:
                    NotSecretKeys.MakeSecret(vault, project, change.Key);
                    break;

                case ProjectTableChangeKind.KeepName:
                    named.Add(change.Key);
                    break;

                case ProjectTableChangeKind.RemoveEnvironment:
                    environments.Remove(change.Environment!);
                    leaving.Add(change.Environment!);
                    break;

                case ProjectTableChangeKind.ReturnLogin:
                    returning.Add(change);
                    break;

                case ProjectTableChangeKind.ReturnItem:
                    removed.Add(change.Key);
                    PutBack(vault, change);
                    break;
            }
        }

        // Last, since a value taken out after a login is back would take the login out again.
        foreach (var change in returning)
        {
            removed.Add(change.Key);
            removed.UnionWith(Return(vault, project, change, returning, taking));
        }

        // First, since a name that only an item of theirs kept is then kept elsewhere.
        RemoveEnvironments(vault, project, leaving, [.. named, .. removed], environments);
        KeepNames(vault, project, named, environments);
        KeepEnvironments(vault, project, removed, environments);
        return taking.Taken;
    }

    /// <summary>The items that changes would take out of an environment, where what agents may do with them can differ.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="changes">The changes; their values aren't read.</param>
    /// <returns>Each item once, with the tags it loses.</returns>
    public static IReadOnlyList<ProjectTagged> Leaving(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);

        var snapshot = vault.ReadEnvSnapshot();
        var leaving = changes.SelectMany(change => Left(change).SelectMany(environment => HoldersOf(snapshot, project, change.Key, environment)
            .Where(member => !IsOwn(member.Entry, project, environment))
            .Select(member => (Item: member.Source.HeldBy, Tag: TagLeft(vault, member, project, environment)))));

        return [.. leaving.GroupBy(left => left.Item, left => left.Tag).Select(item => new ProjectTagged(item.Key, [.. item.Distinct(StringComparer.Ordinal)]))];

        IEnumerable<string> Left(ProjectTableChange change) => change switch
        {
            { Kind: ProjectTableChangeKind.SetValue, Login: null } or { Kind: ProjectTableChangeKind.UseLogin or ProjectTableChangeKind.RemoveValue } => [change.Environment!],
            { Kind: ProjectTableChangeKind.RemoveKey } => EnvironmentsOf(snapshot, project),
            _ => [],
        };
    }

    /// <summary>Whether an item can come back by its tag with nothing else changing: its other values here are still read from it, or come back with it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="change">The change that puts it back.</param>
    /// <param name="returning">Every such change of the same edit.</param>
    /// <returns><see langword="false"/> when the item or the field is gone, or its tag would bring back a value that was changed here since.</returns>
    public static bool CanReturn(Vault vault, string project, ProjectTableChange change, IReadOnlyList<ProjectTableChange> returning)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(returning);

        return change.Kind == ProjectTableChangeKind.ReturnItem ? CanPutBack(vault, change) : StandIns(vault, project, change, returning) is not null;
    }

    private static List<string> EnvironmentsOf(EnvSnapshot snapshot, string project) => [.. ProjectCatalog.Read(snapshot).Find(project)?.Environments.Select(environment => environment.Name) ?? []];

    private static string TagOf(string project, string environment) => ProjectTag.TryFor(project, environment, out var tag, out var refusal) ? tag : throw new VaultException(refusal);

    // Every item that holds it, not only the one that answers, or another would answer with its old value once that one changed.
    private static List<EnvMember> HoldersOf(EnvSnapshot snapshot, string project, string key, string environment) =>
        [.. EnvResolution.Members(snapshot, project, environment, out _, files: true)
            .Where(member => string.Equals(member.Key, key, StringComparison.Ordinal))];

    private static bool IsOwn(EnvEntry entry, string project, string environment) =>
        EnvConvention.IsHomeGroup(entry.GroupNames, project) && entry.AlsoIn(project, environment).Count == 0;

    private static void Set(Vault vault, string project, string key, string environment, string value, ProjectLogin? login, Taking taking)
    {
        if (login is not null)
        {
            WriteLogin(vault, login, value);
            return;
        }

        var snapshot = vault.ReadEnvSnapshot();
        if (OwnHolder(snapshot, project, key, environment) is not { } own)
        {
            Release(vault, project, key, environment, taking);
            Create(vault, project, key, environment, value, type: null);
            return;
        }

        taking.Replace(key, environment);
        var held = own.Entry.TypeOf(own.Field);
        var notSecret = own.Entry.IsNotSecret(own.Field);

        // A value the file protects under a marked key stays hidden, since another app or the person hid it there.
        if (held == FieldType.Reference || own.Entry.References.ContainsKey(own.Field))
        {
            notSecret = NotSecretKeys.Has(vault, project, key);
            held = FieldType.Reference;
        }

        Rewrite(vault, own, value, notSecret || held == FieldType.Reference ? NotSecretKeys.TypeFor(notSecret, key, value) : FieldTypes.KeepingLines(held, value), notSecret, picksType: false);
    }

    private static void Use(Vault vault, string project, string key, string environment, ProjectLogin login, Taking taking)
    {
        var reference = FieldReferences.To(login.Item, login.Field);

        if (OwnHolder(vault.ReadEnvSnapshot(), project, key, environment) is { } own)
        {
            taking.Replace(key, environment);
            Rewrite(vault, own, reference, FieldType.Reference, notSecret: false);
            return;
        }

        Release(vault, project, key, environment, taking);
        Create(vault, project, key, environment, reference, FieldType.Reference);
    }

    /// <summary>The one item of the project's own, in this environment alone, that holds the key here: its value is replaced in place, so its history stays with it.</summary>
    private static EnvMember? OwnHolder(EnvSnapshot snapshot, string project, string key, string environment) =>
        HoldersOf(snapshot, project, key, environment) is [{ IsFile: false } only] && IsOwn(only.Entry, project, environment) ? only : null;

    private static void Rewrite(Vault vault, EnvMember own, string value, FieldType type, bool notSecret, bool picksType = true)
    {
        if (FieldReferences.Unkept(value) is { } unkept)
        {
            throw new VaultException($"{own.Key} {unkept}");
        }

        Edited(vault.EditItem(own.Source.HeldBy, new ItemEdit { Fields = [new FieldEdit(own.Field, own.Field, value, NotSecretKeys.Protects(notSecret, type), type) { KeepsUnknownType = !picksType }] }));
    }

    private static void WriteLogin(Vault vault, ProjectLogin login, string value) => Edited(vault.EditItem(login.Item, login.Field switch
    {
        "title" => new ItemEdit { Title = value },
        "username" => new ItemEdit { Username = value },
        "password" => new ItemEdit { Password = value },
        "url" => new ItemEdit { Url = value },
        "notes" => new ItemEdit { Notes = value },
        _ => new ItemEdit { Fields = [new FieldEdit(login.Field, login.Field, value)] },
    }));

    private static void Edited(ItemEditResult result)
    {
        if (result.Outcome == ItemEditOutcome.NothingMatched)
        {
            throw new VaultException("The item that holds this value is gone.");
        }
    }

    private static void Create(Vault vault, string project, string key, string environment, string value, FieldType? type)
    {
        var store = new EnvStore(vault);
        var plan = store.Plan(project, environment, [new(key, value)], types: type is { } given ? new Dictionary<string, FieldType>(StringComparer.Ordinal) { [key] = given } : null);

        if (plan.Refusal is { } refusal || !store.TryApply(plan, out refusal))
        {
            throw new VaultException(refusal);
        }
    }

    private static void Release(Vault vault, string project, string key, string environment, Taking taking)
    {
        foreach (var member in HoldersOf(vault.ReadEnvSnapshot(), project, key, environment))
        {
            // Read again, as each one that went may have been another's company in its environment.
            var snapshot = vault.ReadEnvSnapshot();

            if (member.IsFile)
            {
                throw new VaultException($"{key} in {environment} is a file. Remove it from its item.");
            }

            var item = member.Source.HeldBy;

            if (!IsOwn(member.Entry, project, environment))
            {
                Detach(vault, member, project, environment, taking);
                continue;
            }

            if (new EnvStore(vault).LeavesNothing(snapshot, member.Entry, item, member.Field))
            {
                vault.RemoveEntry(item, out var recycled);
                taking.Remove(member, environment, new ProjectRemoval(recycled));
            }
            else
            {
                var isKept = vault.KeepsNextRevision(item);
                var found = vault.ReadFieldState(item, member.Field);
                vault.RemoveField(item, member.Field);
                taking.Remove(member, environment, isKept ? new ProjectRemoval(null, found, vault.ReadFieldState(item, member.Field)) : null);
            }
        }
    }

    private static bool CanPutBack(Vault vault, ProjectTableChange change) => change.Removal switch
    {
        { Recycled: { } recycled } => vault.FindRecycled(recycled) is not null,
        _ => vault.Fields(change.Login!.Item) is { } fields && !fields.Any(field => string.Equals(field.Name, change.Login.Field, StringComparison.Ordinal)),
    };

    private static void PutBack(Vault vault, ProjectTableChange change)
    {
        if (!(change.Removal switch
        {
            { Recycled: { } recycled } => vault.RestoreRecycled(recycled) is RestoreOutcome.Restored or RestoreOutcome.RestoredToRoot,
            { Found: { } found, Left: { } left } => vault.PutBackField(change.Login!.Item, found, left),
            _ => false,
        }))
        {
            throw new VaultException(_itemChanged);
        }
    }

    private const string _itemChanged = "The item that holds this value was changed or is gone.";

    // The item stays whole and leaves the environment; the other values it gave there are given by reference, so nothing else changes.
    private static void Detach(Vault vault, EnvMember member, string project, string environment, Taking taking)
    {
        var item = member.Source.HeldBy;
        var tag = TagLeft(vault, member, project, environment);
        vault.RemoveTags(item, [tag]);
        taking.Detach(member.Key, environment, new ProjectLogin(item, member.Field), tag);

        foreach (var (other, _) in member.Entry.VariableFields(project).Where(field => !string.Equals(field.Key, member.Field, StringComparison.Ordinal)))
        {
            Create(vault, project, other, environment, FieldReferences.To(item, other), FieldType.Reference);
            taking.StandIn(other, environment, new ProjectLogin(item, other), tag);
        }
    }

    // Undoes a detach: the tag comes back and the references that stood in for the item's other values go, whose keys it answers.
    private static IEnumerable<string> Return(Vault vault, string project, ProjectTableChange change, List<ProjectTableChange> returning, Taking taking)
    {
        var standIns = StandIns(vault, project, change, returning) ?? throw new VaultException(_itemChanged);

        foreach (var own in standIns)
        {
            Release(vault, project, own.Key, change.Environment!, taking);
        }

        vault.AddTag(change.Login!.Item, change.Tag!);
        return standIns.Select(own => own.Key);
    }

    /// <summary>The references standing in for an item's other values, none once it is back, or null where <see cref="CanReturn"/> is false.</summary>
    private static List<EnvMember>? StandIns(Vault vault, string project, ProjectTableChange change, IReadOnlyList<ProjectTableChange> returning)
    {
        var (environment, login) = (change.Environment!, change.Login!);
        var snapshot = vault.ReadEnvSnapshot();
        // A value the same edit brings back in its item is there by the time the tag is.
        var isComing = returning.Any(each => each.Kind == ProjectTableChangeKind.ReturnItem && login.IsSameField(each.Login) && CanPutBack(vault, each));

        if (snapshot.Entries.FirstOrDefault(entry => string.Equals(entry.Uuid, login.Item.Uuid, StringComparison.OrdinalIgnoreCase)) is not { } entry)
        {
            // An item goes to the bin only with its one value, so nothing stands in for another.
            return isComing ? [] : null;
        }

        // From the vault, since the snapshot reads no fields of an item in no project.
        List<string> fields = [.. (vault.Fields(login.Item) ?? []).Select(field => field.Name)];

        if (!isComing && !fields.Contains(login.Field, StringComparer.Ordinal))
        {
            return null;
        }

        List<EnvMember> standIns = [];

        if (entry.IsTaggedInto(project, environment))
        {
            return standIns;
        }

        foreach (var other in fields.Where(name => EnvConvention.IsVariableField(name, entry.Name.Title)))
        {
            if (returning.Any(each => string.Equals(each.Environment, environment, StringComparison.Ordinal) && new ProjectLogin(login.Item, other).IsSameField(each.Login)))
            {
                continue;
            }

            if (OwnHolder(snapshot, project, other, environment) is not { } own || !string.Equals(own.Value, FieldReferences.To(login.Item, other), StringComparison.Ordinal))
            {
                return null;
            }

            standIns.Add(own);
        }

        return standIns;
    }

    /// <summary>Collects what an edit takes out, as it takes it.</summary>
    private sealed class Taking
    {
        private readonly List<ProjectTaken> _taken = [];
        private readonly List<ProjectTaken> _standIns = [];

        internal IReadOnlyList<ProjectTaken> Taken => _taken;

        internal void Detach(string key, string environment, ProjectLogin from, string tag) => _taken.Add(new ProjectTaken(key, environment, from, tag));

        internal void StandIn(string key, string environment, ProjectLogin from, string tag) => _standIns.Add(new ProjectTaken(key, environment, from, tag));

        /// <summary>Counts a removed value. A key its item had in another environment too left by its tag there, which comes back after the value.</summary>
        internal void Remove(EnvMember own, string environment, ProjectRemoval? removal)
        {
            if (!Replace(own.Key, environment))
            {
                _taken.Add(new ProjectTaken(own.Key, environment, new ProjectLogin(own.Source.HeldBy, own.Field), Tag: null) { Removal = removal });
            }
        }

        /// <summary>Counts a stand-in that loses its value here as the item it stood in for.</summary>
        internal bool Replace(string key, string environment)
        {
            if (_standIns.Find(made => string.Equals(made.Key, key, StringComparison.Ordinal) && string.Equals(made.Environment, environment, StringComparison.Ordinal)) is not { } standIn)
            {
                return false;
            }

            _standIns.Remove(standIn);
            _taken.Add(standIn);
            return true;
        }
    }

    private static string TagLeft(Vault vault, EnvMember member, string project, string environment) =>
        member.Entry.Uuid is null ? TagOf(project, environment) : TagHeld(vault, member.Source.HeldBy, project, environment);

    private static string TagHeld(Vault vault, EntryName item, string project, string environment) =>
        vault.Tags(item)?.FirstOrDefault(tag => ProjectTag.Read(tag) is { Kind: ProjectTagKind.Member } read
            && string.Equals(read.Project, project, StringComparison.Ordinal) && string.Equals(read.Environment, environment, StringComparison.Ordinal))
        ?? TagOf(project, environment);

    private static void KeepNames(Vault vault, string project, HashSet<string> named, HashSet<string> environments)
    {
        foreach (var name in named)
        {
            var snapshot = vault.ReadEnvSnapshot();

            if (!EnvConvention.IsValidKey(name, out var refusal))
            {
                throw new VaultException(refusal);
            }

            if (!environments.Any(environment => HoldersOf(snapshot, project, name, environment).Count > 0)
                && !snapshot.Entries.Any(entry => entry.IsTaggedInto(project) && string.Equals(ProjectTable.KeptName(entry, project), name, StringComparison.Ordinal)))
            {
                vault.CreateVariableItem(new EnvStore(vault).NewItemFor(project, name), TagOf(project, ProjectCatalog.InStageOrder(environments, each => each).First()));
            }
        }
    }

    /// <summary>Takes out environments that hold only what was emptied here. One with anything else in it stays, and so does the project's last.</summary>
    private static void RemoveEnvironments(Vault vault, string project, HashSet<string> leaving, HashSet<string> emptied, HashSet<string> staying)
    {
        foreach (var environment in leaving)
        {
            var inside = vault.ReadEnvSnapshot().Entries.Where(entry => entry.IsTaggedInto(project, environment)).ToList();

            if (staying.Count == 0 || !inside.TrueForAll(entry => IsHolder(entry) || (ProjectTable.KeptName(entry, project) is { } name && emptied.Contains(name) && IsOwn(entry, project, environment))))
            {
                staying.Add(environment);
                continue;
            }

            foreach (var entry in inside)
            {
                var item = entry.Name with { Uuid = entry.Uuid };

                if (IsHolder(entry))
                {
                    vault.DeleteForGood(item);
                }
                else
                {
                    vault.RemoveEntry(item);
                }
            }
        }

        bool IsHolder(EnvEntry entry) => ProjectTable.IsEmptyOwn(entry, project) && EnvConvention.IsEnvironmentHolder(entry.Name.Title);
    }

    /// <summary>Leaves each environment with an item, the empty one that holds it open when it has no other, and takes away what a removed key left.</summary>
    private static void KeepEnvironments(Vault vault, string project, HashSet<string> removed, HashSet<string> environments)
    {
        foreach (var entry in vault.ReadEnvSnapshot().Entries.Where(entry => entry.IsTaggedInto(project)
            && ProjectTable.KeptName(entry, project) is { } name && removed.Contains(name)).ToList())
        {
            vault.DeleteForGood(entry.Name with { Uuid = entry.Uuid });
        }

        var snapshot = vault.ReadEnvSnapshot();

        foreach (var environment in environments)
        {
            var inside = snapshot.Entries.Where(entry => entry.IsTaggedInto(project, environment)).ToList();
            var holders = inside.Where(entry => ProjectTable.IsEmptyOwn(entry, project) && EnvConvention.IsEnvironmentHolder(entry.Name.Title)).ToList();

            if (inside.Count == 0)
            {
                vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath(project), Free(snapshot, project, environment)), TagOf(project, environment));
            }
            else if (inside.Count > holders.Count)
            {
                holders.ForEach(holder => vault.DeleteForGood(holder.Name with { Uuid = holder.Uuid }));
            }
        }
    }

    private static string Free(EnvSnapshot snapshot, string project, string environment)
    {
        var title = EnvConvention.EnvironmentHolder(environment);
        var free = title;

        for (var n = 2; snapshot.Entries.Any(entry => entry.Name == new EntryName(EnvConvention.GroupPath(project), free)); n++)
        {
            free = string.Create(CultureInfo.InvariantCulture, $"{n} {title}");
        }

        return free;
    }
}
