namespace Keypaste.Core.Projects;

/// <summary>The login a project's value comes from.</summary>
/// <param name="Item">The login.</param>
/// <param name="Field">Its field, as a request names it.</param>
public sealed record ProjectLogin(EntryName Item, string Field)
{
    /// <summary>Whether another names the same field of the same item.</summary>
    /// <param name="other">The other login.</param>
    /// <returns><see langword="true"/> for the same field.</returns>
    public bool IsSameField(ProjectLogin? other) =>
        other is not null && string.Equals(Item.Uuid, other.Item.Uuid, StringComparison.OrdinalIgnoreCase) && string.Equals(Field, other.Field, StringComparison.Ordinal);
}

/// <summary>What one environment holds of a key.</summary>
/// <param name="Environment">The environment.</param>
public sealed record ProjectTableCell(string Environment)
{
    /// <summary>Where the value is kept, or null when the environment has none.</summary>
    public EnvSource? Source { get; init; }

    /// <summary>Whether the environment has a value.</summary>
    public bool HasValue => Source is not null;

    /// <summary>Whether the value is hidden: always, but where the person marked its key "not secret" and it is the environment's own.</summary>
    public bool IsHidden { get; init; }

    /// <summary>Whether marking the key "not secret" shows this value: it is the environment's own, and no private key, one-time code or other kind a mark never shows.</summary>
    public bool TakesMark { get; init; }

    /// <summary>The value of a key marked "not secret", whole; null for a hidden one.</summary>
    public string? Plain { get; init; }

    /// <summary>How many lines the value has after its first.</summary>
    public int MoreLines { get; init; }

    /// <summary>Whether the value has nothing in it, as <c>NAME=</c> in a .env leaves it, which an app can treat apart from no value.</summary>
    public bool IsEmpty { get; init; }

    /// <summary>The value's <see cref="ValueMarks"/> mark, or null with no readable value.</summary>
    public string? Mark { get; init; }

    /// <summary>The login the value comes from, or null when it is the environment's own.</summary>
    public ProjectLogin? Login { get; init; }

    /// <summary>The value's type, its login's field's where it comes from one, which decides what leaves of it.</summary>
    public FieldType Type { get; init; } = FieldType.Secret;

    /// <summary>What a copy of it in another environment is, or null where it gives none.</summary>
    public ProjectCopy? Copy { get; init; }

    /// <summary>What the environment holds of the key, for a change made over it to tell whether it still does.</summary>
    public ProjectCellVersion Version { get; init; } = new();

    /// <summary>Whether a value typed over it replaces it on its own item, keeping its type, rather than on a new one.</summary>
    public bool IsReplacedInPlace { get; init; }

    /// <summary>Whether the value is a file, which is changed on its item.</summary>
    public bool IsFile { get; init; }

    /// <summary>Why nothing is given this value, or empty.</summary>
    public IReadOnlyList<EnvProblem> Problems { get; init; } = [];

    /// <summary>Whether several items hold the key here with different values and none was picked, so nothing is given and the cell reads as no value.</summary>
    public bool IsOnSeveralItems => Problems.Any(problem => problem.Kind == EnvProblemKind.OnSeveralItems);

    /// <summary>The items that hold the key here, when several do.</summary>
    public IReadOnlyList<EnvHolder> Holders { get; init; } = [];

    /// <summary>The environment and whether it has a value, never the value.</summary>
    /// <returns>The cell in words.</returns>
    public override string ToString() => $"{Environment}: {(HasValue ? "a value" : "missing")}";
}

/// <summary>One key of a project, with a cell for each environment in the table's order.</summary>
/// <param name="Name">The key.</param>
/// <param name="IsNotSecret">Whether the person marked it "not secret" (<see cref="NotSecretKeys"/>).</param>
/// <param name="Cells">What each environment holds.</param>
public sealed record ProjectTableKey(string Name, bool IsNotSecret, IReadOnlyList<ProjectTableCell> Cells);

/// <summary>A project as one table: its keys down and its environments across.</summary>
/// <param name="Project">The project.</param>
/// <param name="Environments">Its environments, <c>dev</c> first and protected ones last.</param>
/// <param name="Keys">Its keys by name, among them any kept without a value.</param>
public sealed record ProjectTable(string Project, IReadOnlyList<string> Environments, IReadOnlyList<ProjectTableKey> Keys)
{
    /// <summary>What each environment holds of a key the project doesn't have.</summary>
    public IReadOnlyDictionary<string, ProjectTableCell> Missing { get; init; } = new Dictionary<string, ProjectTableCell>(StringComparer.Ordinal);

    /// <summary>Reads a project's table.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="marks">What marks each value, so two can be told the same.</param>
    /// <param name="clock">What an expiry is judged by.</param>
    /// <returns>The table, empty for a project the vault doesn't have.</returns>
    public static ProjectTable Read(Vault vault, string project, ValueMarks marks, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(clock);

        var snapshot = vault.ReadEnvSnapshot(project);
        var matrix = EnvMatrix.Build(snapshot, project, clock.GetUtcNow());
        List<string> environments = [.. matrix.Profiles.Select(profile => profile.Name)];
        var records = ProjectRecordText.Parse(snapshot.Records);
        var notSecret = ProjectRecords.NotSecret(records, project);
        ProjectPlaces places = new(records);
        List<string?> placed = [.. environments.Select(environment => ProjectCellVersion.PlaceOf(places, project, environment))];
        List<List<EnvMember>> members = [.. environments.Select(environment => EnvResolution.Members(snapshot, project, environment, out _, files: true))];
        List<ILookup<string, EnvMember>> holders = [.. members.Select(all => all.ToLookup(member => member.Key, StringComparer.Ordinal))];
        var judged = matrix.Rows.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var held = environments
            .SelectMany((environment, at) => EnvResolution.Settle(snapshot, project, environment, [.. members[at]], [], [])
                .Select(member => (At: at, Member: member)))
            .ToLookup(found => found.Member.Key, StringComparer.Ordinal);
        var kept = snapshot.Entries.Where(entry => entry.IsTaggedInto(project)).Select(entry => KeptName(entry, project)).OfType<string>();

        return new ProjectTable(
            project,
            environments,
            [.. held.Select(key => key.Key).Concat(kept).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(Key)])
        {
            Missing = environments.Select((environment, at) => new ProjectTableCell(environment) { Version = ProjectCellVersion.Of(placed[at], []) }).ToDictionary(cell => cell.Environment, StringComparer.Ordinal),
        };

        ProjectTableKey Key(string name)
        {
            var given = new EnvMember?[environments.Count];

            foreach (var (at, member) in held[name])
            {
                given[at] ??= member;
            }

            var row = judged.GetValueOrDefault(name);
            return new ProjectTableKey(name, notSecret.Contains(name), [.. environments.Select((environment, at) => Cell(name, environment, at, given[at], row?.Cells[at]))]);
        }

        ProjectTableCell Cell(string name, string environment, int at, EnvMember? member, EnvCell? judgement)
        {
            List<EnvMember> holding = [.. holders[at][name]];
            var version = ProjectCellVersion.Of(placed[at], holding);

            if (member is null)
            {
                return new ProjectTableCell(environment) { Version = version };
            }

            var isSplit = judgement?.Problems.Any(problem => problem.Kind == EnvProblemKind.OnSeveralItems) == true;
            var value = member.IsFile || isSplit ? null : ValueOf(member);
            var hidden = isSplit || member.IsFile || !member.Entry.IsNotSecret(member.Field);
            return new ProjectTableCell(environment)
            {
                Version = version,
                IsReplacedInPlace = ProjectTableEdit.OwnHolder(holding, project, environment) is not null,
                IsHidden = hidden,
                TakesMark = value is not null && LoginOf(member, project) is null && !NotSecretKeys.IsNeverShown(member.Entry.TypeOf(member.Field)) && !NotSecretKeys.IsNeverShown(NotSecretKeys.TypeOf(member.Key, value)),
                Source = member.Source,
                Plain = hidden ? null : value,
                MoreLines = value is null ? 0 : value.AsSpan().TrimEnd("\r\n").Count('\n'),
                IsEmpty = value is { Length: 0 },
                Mark = value is null ? null : marks.Of(value),
                Login = isSplit ? null : LoginOf(member, project),
                IsFile = member.IsFile,
                Type = TypeOf(member),
                Copy = ProjectCopy.Of(name, notSecret.Contains(name), value, TypeOf(member), LoginOf(member, project), judgement?.Problems ?? []),
                Problems = judgement?.Problems ?? [],
                Holders = judgement?.Holders ?? [],
            };
        }
    }

    /// <summary>The value one environment holds of a key, as it is typed and shown, followed to its login.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    /// <param name="environment">The environment.</param>
    /// <returns>The value, or null when there is none to read as text.</returns>
    public static string? ReadValue(Vault vault, string project, string key, string environment)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(environment);

        return MemberOf(vault, project, key, environment) is { IsFile: false } only ? ValueOf(only) : null;
    }

    /// <summary>The values one environment holds of several keys, as <see cref="ReadValue"/> gives each, from one reading of the vault.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="environment">The environment.</param>
    /// <returns>Each key with a value that reads as text.</returns>
    public static IReadOnlyDictionary<string, string> ReadValues(Vault vault, string project, string environment)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);

        return MembersOf(vault.ReadEnvSnapshot(project), project, environment).GroupBy(member => member.Key, StringComparer.Ordinal)
            .Where(key => key.Count() == 1 && !key.First().IsFile && ValueOf(key.First()) is not null)
            .ToDictionary(key => key.Key, key => ValueOf(key.First())!, StringComparer.Ordinal);
    }

    /// <summary>What a key gives a person who copies or shows it: as its type is released anywhere no agent rule decides (<see cref="FieldRelease"/>), so a one-time code its current code.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <returns>The value, or why nothing; null where the environment has no one value for the key.</returns>
    public static PlaceholderFill? Give(Vault vault, string project, string key, string environment, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(environment);

        return MemberOf(vault, project, key, environment) switch
        {
            null => null,
            { IsFile: true } => PlaceholderFill.Refused(FieldRelease.Refusal(FieldType.File)),
            // A KeePass placeholder that is no link says what every other copy of one says.
            var member when member.Entry.References.GetValueOrDefault(member.Field) is { } followed =>
                followed.Problem == ReferenceProblem.NotFollowed && KeePassPlaceholders.Fill(member.Value, () => member.Entry.Placeholders, field: member.Field) is { Refusal: not null } unfilled
                    ? unfilled
                    : EnvResolution.Through(followed, now),
            var member => EnvResolution.Own(member.Entry.TypeOf(member.Field), member.Field, member.Value, () => member.Entry.Placeholders, now, forEnvironment: false),
        };
    }

    /// <summary>What a value that is not saved yet gives a person who copies or shows it, as <see cref="Give"/> gives a saved one.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="value">The value.</param>
    /// <param name="type">Its type.</param>
    /// <param name="field">The field it is or will be in.</param>
    /// <param name="login">The login it comes from, whose fields its placeholders fill in from; null for one typed here, which has none.</param>
    /// <param name="now">The moment a current code is computed for.</param>
    /// <returns>The value, or why nothing; null when the login is gone.</returns>
    public static PlaceholderFill? GiveUnsaved(Vault vault, string value, FieldType type, string field, EntryName? login, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(field);

        if (!FieldRelease.TryGive(type, field, value, now, out var given, out var refusal))
        {
            return PlaceholderFill.Refused(refusal);
        }

        return login is null || !FieldRelease.GivesStored(type) ? PlaceholderFill.Filled(given, [given]) : vault.FillPlaceholders(login, given);
    }

    private static EnvMember? MemberOf(Vault vault, string project, string key, string environment) =>
        MembersOf(vault.ReadEnvSnapshotOf(project, [key]), project, environment).FindAll(found => string.Equals(found.Key, key, StringComparison.Ordinal)) is [var only] ? only : null;

    private static List<EnvMember> MembersOf(EnvSnapshot snapshot, string project, string environment) =>
        EnvResolution.Settle(snapshot, project, environment, EnvResolution.Members(snapshot, project, environment, out _, files: true), [], []);

    private static FieldType TypeOf(EnvMember member) =>
        member.IsFile ? FieldType.File : member.Entry.References.GetValueOrDefault(member.Field)?.Type ?? member.Entry.TypeOf(member.Field);

    /// <summary>What each item says of a key where several hold it in one environment.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="key">The key.</param>
    /// <param name="environment">The environment.</param>
    /// <returns>Each item whose value reads as text, in the vault's order.</returns>
    public static IReadOnlyList<ProjectHolding> ReadHoldings(Vault vault, string project, string key, string environment)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(environment);

        return
        [
            .. from member in EnvResolution.Members(vault.ReadEnvSnapshotOf(project, [key]), project, environment, out _)
               where string.Equals(member.Key, key, StringComparison.Ordinal)
               let value = ValueOf(member)
               where value is not null
               select new ProjectHolding(member.Source.HeldBy, value, LoginOf(member, project)) { Type = TypeOf(member) },
        ];
    }

    /// <summary>Whether a value typed under a key is hidden once it is saved.</summary>
    /// <param name="isNotSecret">Whether the person marked the key "not secret".</param>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="false"/> only for a marked key's value of a kind that can show.</returns>
    public static bool Hides(bool isNotSecret, string key, string value) => NotSecretKeys.Protects(isNotSecret, NotSecretKeys.TypeFor(isNotSecret, key, value));

    /// <summary>The key an item of the project's own keeps with no value, or null when the item holds anything.</summary>
    internal static string? KeptName(EnvEntry entry, string project) => IsEmptyOwn(entry, project) ? EnvConvention.TitledVariable(entry.Name.Title) : null;

    internal static bool IsEmptyOwn(EnvEntry entry, string project) =>
        EnvConvention.IsHomeGroup(entry.GroupNames, project) && entry.FieldNames.Count == 0 && entry.Files.Count == 0
        && entry.StandardValue("username").Length + entry.StandardValue("password").Length + entry.StandardValue("url").Length + entry.StandardValue("notes").Length == 0;

    internal static ProjectLogin? LoginOf(EnvMember member, string project) =>
        member.Entry.References.GetValueOrDefault(member.Field) is { } followed
            ? followed.Source is { } source ? new ProjectLogin(source, followed.Field) : null
            : EnvConvention.IsHomeGroup(member.Entry.GroupNames, project) ? null
            : new ProjectLogin(member.Source.HeldBy, member.Field);

    private static string? ValueOf(EnvMember member) =>
        member.Entry.References.GetValueOrDefault(member.Field) is not { } followed ? member.Value
        : followed.Refusal is null ? followed.Value
        : null;
}
