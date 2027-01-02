namespace Keypaste.Core;

/// <summary>One live entry as project resolution reads it.</summary>
/// <param name="Name">The entry's name.</param>
/// <param name="Tags">Its own tags, never its group's.</param>
/// <param name="Held">Each value it holds, by its KeePass name, made text only where it is used.</param>
internal sealed record EnvEntry(EntryName Name, IReadOnlyList<string> Tags, IReadOnlyDictionary<string, HeldValue> Held)
{
    private IReadOnlyList<string> Tags { get; } = Tags;

    private IReadOnlyDictionary<string, HeldValue> Held { get; } = Held;

    /// <summary>The item's UUID as hex, or null when it could not be read.</summary>
    public string? Uuid { get; init; }

    /// <summary>The kind of item it is.</summary>
    public ItemKind Kind { get; init; }

    /// <summary>When it expires, or null for never.</summary>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>Its own tags, each as a project tag reads it.</summary>
    public IReadOnlyList<ProjectTag> ProjectTags => field ??= [.. Tags.Select(ProjectTag.Read)];

    /// <summary>Each environment its own tags put it in.</summary>
    public IEnumerable<ProjectMembership> Memberships =>
        ProjectTags.Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new ProjectMembership(tag.Project!, tag.Environment!));

    /// <summary>The projects its own tags put it in, each once.</summary>
    public IEnumerable<string> Projects => Memberships.Select(membership => membership.Project).Distinct(StringComparer.Ordinal);

    /// <summary>Whether releasing one of its values must be asked about live, by any of its own tags.</summary>
    public bool RequiresLiveApproval => EnvProfileNames.RequiresLiveApproval(Tags);

    /// <summary>One field's value, or an empty one where the item has no such field.</summary>
    /// <param name="field">The field as a request names it: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name.</param>
    public HeldValue ValueOf(string field) => Held.GetValueOrDefault(field switch { "username" => "UserName", "password" => "Password", "url" => "URL", "notes" => "Notes", _ => field }, HeldValue.Empty);

    /// <summary>Each of its groups' own names from the top of the vault down, which <see cref="EnvConvention.IsHomeGroup"/> matches.</summary>
    public IReadOnlyList<string> GroupNames { get; init; } = [];

    /// <summary>
    /// The names of its custom fields that may be variables (<see cref="EnvConvention.IsVariableField"/>), in ordinal order, read only when a project tag names the entry.
    /// </summary>
    public IReadOnlyList<string> Variables { get; init; } = [];

    /// <summary>The name of each of its custom fields in ordinal order, read only when a project tag names the entry; no value.</summary>
    public IReadOnlyList<string> FieldNames { get; init; } = [];

    /// <summary>Each field keypaste's stored field layout (<c>keypaste.fields</c>) names, held or not, read only when a project tag names the entry.</summary>
    /// <remarks>A field renamed in another app keeps its old name here, which tells a renamed field from one that was already there.</remarks>
    public IReadOnlyList<string> LaidOutFields { get; init; } = [];

    /// <summary>
    /// Its attachments that may be File variables, named as <see cref="Variables"/> are, in ordinal order of name, read only when a project tag
    /// names the entry: each one's content as base64 only for a release, and otherwise, or over <see cref="EntryAttachment.MaximumSize"/>, its size alone.
    /// </summary>
    public IReadOnlyList<EnvAttachment> Files { get; init; } = [];

    /// <summary>Its fields <see cref="KnownPlainFields.FillsIn"/> accepts, read only when a project tag names the entry: no variable, only what a placeholder may fill in from.</summary>
    public IReadOnlyList<string> PlainFields { get; init; } = [];

    /// <summary>The names of <see cref="PlainFields"/> that are hidden, as a project's value is, so a run's output is scrubbed of them.</summary>
    internal IReadOnlySet<string> HiddenPlainFields { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>What a placeholder in one of its values may fill in from.</summary>
    /// <remarks>A placeholder never fills in a reference's source here: a run is decided by the items its variables name, so a value reaching another item through a placeholder is refused.</remarks>
    internal PlaceholderFields Placeholders => PlaceholderFields.Reading(Kind, Held, Variables, FieldNames, FieldTypes, PlainFields, references: null, HiddenPlainFields, Address);

    /// <summary>The DATABASE_URL text its fields stand for, when they do; read only when a project tag names the entry.</summary>
    internal DatabaseTemplate? Address { get; init; }

    /// <summary>Each of its fields whose whole value is a reference, by name, followed to its source; read only when a project tag names the entry.</summary>
    internal IReadOnlyDictionary<string, FollowedReference> References { get; init; } = new Dictionary<string, FollowedReference>(StringComparer.Ordinal);

    /// <summary>The type that decides each of its custom fields (<see cref="Keypaste.Model.FieldTypes.OfCustom"/>), read without reading a value.</summary>
    public IReadOnlyDictionary<string, FieldType> FieldTypes { get; init; } = new Dictionary<string, FieldType>(StringComparer.Ordinal);

    /// <summary>The names of its values that show: their keys are marked "not secret" and the file doesn't protect them. Read only when a project tag names the entry.</summary>
    internal IReadOnlySet<string> NotSecret { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Whether one of its values shows, because the person marked its key "not secret".</summary>
    /// <param name="field">The field's name.</param>
    internal bool IsNotSecret(string field) => NotSecret.Contains(field) && EnvConvention.IsVariableField(field, Name.Title);

    /// <summary>The type that decides one of its custom fields: <see cref="FieldType.Secret"/> for one with none known.</summary>
    /// <param name="field">The field's name.</param>
    /// <returns>The type.</returns>
    public FieldType TypeOf(string field) => FieldTypes.TryGetValue(field, out var type) ? type : FieldType.Secret;

    /// <summary>Whether one of its own tags puts it in a project's environment.</summary>
    /// <param name="project">The project.</param>
    /// <param name="environment">The environment.</param>
    /// <returns><see langword="true"/> for a member tag naming both.</returns>
    public bool IsTaggedInto(string project, string environment) =>
        ProjectTags.Any(tag => tag.Kind == ProjectTagKind.Member
            && string.Equals(tag.Project, project, StringComparison.Ordinal)
            && string.Equals(tag.Environment, environment, StringComparison.Ordinal));

    /// <summary>Whether one of its own tags puts it in any environment of a project.</summary>
    /// <param name="project">The project.</param>
    /// <returns><see langword="true"/> for a member tag naming it.</returns>
    public bool IsTaggedInto(string project) =>
        ProjectTags.Any(tag => tag.Kind == ProjectTagKind.Member && string.Equals(tag.Project, project, StringComparison.Ordinal));

    /// <summary>Whether any of its own tags puts it in any project.</summary>
    public bool IsTagged => ProjectTags.Any(tag => tag.Kind == ProjectTagKind.Member);

    /// <summary>Whether it sits in one of keypaste's own groups (<see cref="ReservedGroups"/>), which no project reads.</summary>
    public bool IsInReservedGroup => ReservedGroups.IsReserved(Name.GroupPath);

    /// <summary>Its fields that are variables of a project, as <see cref="EnvConvention.IsVariableField"/> reads them, in <see cref="Variables"/> order.</summary>
    /// <param name="project">The project.</param>
    /// <returns>Each such field with its value.</returns>
    public IEnumerable<KeyValuePair<string, HeldValue>> VariableFields(string project) =>
        Variables.Where(field => EnvConvention.IsVariableField(field, Name.Title)).Select(field => KeyValuePair.Create(field, Held[field]));

    /// <summary>Its attachments that are File variables of a project, named as <see cref="VariableFields"/> are, in <see cref="Files"/> order.</summary>
    /// <param name="project">The project.</param>
    /// <returns>Each such attachment with its content.</returns>
    public IEnumerable<EnvAttachment> VariableFiles(string project) =>
        Files.Where(file => EnvConvention.IsVariableField(file.Name, Name.Title));

    /// <summary>When it expired, or null when it has not by <paramref name="now"/>.</summary>
    /// <param name="now">What expiry is judged against.</param>
    /// <returns>Its expiry time, when that is at or before now.</returns>
    public DateTimeOffset? ExpiredAt(DateTimeOffset now) =>
        Expires is { } expires && expires <= now ? expires : null;

    /// <summary>The other environments its own tags put it in, besides <paramref name="project"/>/<paramref name="environment"/>, in ordinal order.</summary>
    /// <param name="project">The project left out.</param>
    /// <param name="environment">The environment left out.</param>
    /// <returns>Each other membership once.</returns>
    public IReadOnlyList<ProjectMembership> AlsoIn(string project, string environment) =>
    [
        .. ProjectTags
            .Where(tag => tag.Kind == ProjectTagKind.Member)
            .Select(tag => new ProjectMembership(tag.Project!, tag.Environment!))
            .Where(membership => !(string.Equals(membership.Project, project, StringComparison.Ordinal)
                && string.Equals(membership.Environment, environment, StringComparison.Ordinal)))
            .Distinct()
            .OrderBy(membership => membership.Project, StringComparer.Ordinal)
            .ThenBy(membership => membership.Environment, StringComparer.Ordinal),
    ];
}

/// <summary>One attachment of a project's item as project resolution reads it.</summary>
/// <param name="Name">The attachment's name, which is its variable's.</param>
/// <param name="Size">Its length in bytes.</param>
/// <param name="Base64">Its content as base64; empty when it is empty, over <see cref="EntryAttachment.MaximumSize"/>, or read for no release.</param>
internal sealed record EnvAttachment(string Name, long Size, HeldValue Base64)
{
    /// <summary>Its name only, so a log line or a debugger never shows its content.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
}

/// <summary>Every live entry and group path of a vault, read together, for resolving projects.</summary>
/// <param name="Entries">Every entry outside the recycle bin, depth-first.</param>
/// <param name="GroupPaths">Every group path outside the recycle bin.</param>
internal sealed record EnvSnapshot(IReadOnlyList<EnvEntry> Entries, IReadOnlyList<string> GroupPaths)
{
    /// <summary>Each project record, read under the same lock, so an ID resolves against the entries read with it.</summary>
    public IReadOnlyList<StoredProjectRecord> Records { get; init; } = [];
}
