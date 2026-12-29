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

    /// <summary>What it is about, never the value.</summary>
    /// <returns>The change in words.</returns>
    public override string ToString() => $"{Kind} {Key} {Environment}";
}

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
    /// <exception cref="VaultException">A name or value is refused, or an item is gone.</exception>
    public static void Apply(Vault vault, string project, IReadOnlyList<ProjectTableChange> changes)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(changes);

        HashSet<string> environments = [.. EnvironmentsOf(vault.ReadEnvSnapshot(), project)];
        HashSet<string> removed = new(StringComparer.Ordinal);
        HashSet<string> named = new(StringComparer.Ordinal);
        HashSet<string> leaving = new(StringComparer.Ordinal);
        List<ProjectTableChange> returning = [];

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
                    Set(vault, project, change.Key, change.Environment!, change.Value!, change.Login);
                    break;

                case ProjectTableChangeKind.UseLogin:
                    Use(vault, project, change.Key, change.Environment!, change.Login!);
                    break;

                case ProjectTableChangeKind.RemoveValue:
                    named.Add(change.Key);
                    Release(vault, project, change.Key, change.Environment!);
                    break;

                case ProjectTableChangeKind.RemoveKey:
                    removed.Add(change.Key);
                    named.Remove(change.Key);

                    foreach (var held in EnvironmentsOf(vault.ReadEnvSnapshot(), project))
                    {
                        Release(vault, project, change.Key, held);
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
            }
        }

        // Last, since a value taken out after a login is back would take the login out again.
        foreach (var change in returning)
        {
            removed.Add(change.Key);
            removed.UnionWith(Return(vault, project, change, returning));
        }

        // First, since a name that only an item of theirs kept is then kept elsewhere.
        RemoveEnvironments(vault, project, leaving, [.. named, .. removed], environments);
        KeepNames(vault, project, named, environments);
        KeepEnvironments(vault, project, removed, environments);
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

    /// <summary>What puts back the logins that give a key here by their own tag, once a change has taken them out.</summary>
    /// <param name="vault">The open vault, before the change.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    /// <param name="environment">The environment.</param>
    /// <returns>One change for each login; none where the value is the project's own or read through a reference.</returns>
    public static IReadOnlyList<ProjectTableChange> Returning(Vault vault, string project, string key, string environment)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(environment);

        return
        [
            .. HoldersOf(vault.ReadEnvSnapshot(), project, key, environment)
                .Where(member => !member.IsFile && !EnvConvention.IsHomeGroup(member.Entry.GroupNames, project))
                .Select(member => new ProjectTableChange(ProjectTableChangeKind.ReturnLogin, key, environment, Login: new ProjectLogin(member.Source.HeldBy, member.Field))
                {
                    Tag = TagLeft(vault, member, project, environment),
                }),
        ];
    }

    private static List<string> EnvironmentsOf(EnvSnapshot snapshot, string project) => [.. ProjectCatalog.Read(snapshot).Find(project)?.Environments.Select(environment => environment.Name) ?? []];

    private static string TagOf(string project, string environment) => ProjectTag.TryFor(project, environment, out var tag, out var refusal) ? tag : throw new VaultException(refusal);

    // Every item that holds it, not only the one that answers, or another would answer with its old value once that one changed.
    private static List<EnvMember> HoldersOf(EnvSnapshot snapshot, string project, string key, string environment) =>
        [.. EnvResolution.Members(snapshot, project, environment, out _, files: true)
            .Where(member => string.Equals(member.Key, key, StringComparison.Ordinal))];

    private static bool IsOwn(EnvEntry entry, string project, string environment) =>
        EnvConvention.IsHomeGroup(entry.GroupNames, project) && entry.AlsoIn(project, environment).Count == 0;

    private static void Set(Vault vault, string project, string key, string environment, string value, ProjectLogin? login)
    {
        if (login is not null)
        {
            WriteLogin(vault, login, value);
            return;
        }

        var snapshot = vault.ReadEnvSnapshot();
        if (OwnHolder(snapshot, project, key, environment) is not { } own)
        {
            Release(vault, project, key, environment);
            Create(vault, project, key, environment, value, type: null);
            return;
        }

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

    private static void Use(Vault vault, string project, string key, string environment, ProjectLogin login)
    {
        var reference = FieldReferences.To(login.Item, login.Field);

        if (OwnHolder(vault.ReadEnvSnapshot(), project, key, environment) is { } own)
        {
            Rewrite(vault, own, reference, FieldType.Reference, notSecret: false);
            return;
        }

        Release(vault, project, key, environment);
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

    private static void Release(Vault vault, string project, string key, string environment)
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
                Detach(vault, member, project, environment);
            }
            else if (new EnvStore(vault).LeavesNothing(snapshot, member.Entry, item, member.Field))
            {
                vault.RemoveEntry(item);
            }
            else
            {
                vault.RemoveField(item, member.Field);
            }
        }
    }

    // The item stays whole and leaves the environment; the other values it gave there are given by reference, so nothing else changes.
    private static void Detach(Vault vault, EnvMember member, string project, string environment)
    {
        var item = member.Source.HeldBy;
        vault.RemoveTags(item, [TagLeft(vault, member, project, environment)]);

        foreach (var (other, _) in member.Entry.VariableFields(project).Where(field => !string.Equals(field.Key, member.Field, StringComparison.Ordinal)))
        {
            Create(vault, project, other, environment, FieldReferences.To(item, other), FieldType.Reference);
        }
    }

    // Undoes a detach: the tag comes back and the references that stood in for the login's other values go, whose keys it answers.
    private static IEnumerable<string> Return(Vault vault, string project, ProjectTableChange change, List<ProjectTableChange> returning)
    {
        var (key, environment, login) = (change.Key, change.Environment!, change.Login!);
        var snapshot = vault.ReadEnvSnapshot();

        if (snapshot.Entries.FirstOrDefault(entry => string.Equals(entry.Uuid, login.Item.Uuid, StringComparison.OrdinalIgnoreCase)) is not { } entry)
        {
            throw new VaultException("The item that holds this value is gone.");
        }

        if (entry.IsTaggedInto(project, environment))
        {
            return [];
        }

        List<EnvMember> standIns = [];

        // From the vault, since the snapshot reads no fields of an item in no project.
        foreach (var other in (vault.Fields(login.Item) ?? []).Select(field => field.Name).Where(name => EnvConvention.IsVariableField(name, entry.Name.Title)))
        {
            if (returning.Exists(each => string.Equals(each.Environment, environment, StringComparison.Ordinal) && new ProjectLogin(login.Item, other).IsSameField(each.Login)))
            {
                continue;
            }

            if (OwnHolder(snapshot, project, other, environment) is not { } own || !string.Equals(own.Value, FieldReferences.To(login.Item, other), StringComparison.Ordinal))
            {
                // Its tag would bring back a value that was changed here since, so the key alone reads from it again.
                Use(vault, project, key, environment, login);
                return [];
            }

            standIns.Add(own);
        }

        foreach (var own in standIns)
        {
            Release(vault, project, own.Key, environment);
        }

        vault.AddTag(login.Item, change.Tag!);
        return standIns.Select(own => own.Key);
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
