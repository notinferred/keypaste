namespace Keypaste.Core;

/// <summary>One live entry as project resolution reads it.</summary>
/// <param name="Entry">Its standard fields and place.</param>
/// <param name="Tags">Its own tags, never its group's.</param>
/// <param name="Fields">
/// Its custom fields that may be variables (<see cref="EnvConvention.IsEnvNamedField"/>, or a lower-case name on the item titled with it (<see cref="EnvConvention.IsVariableField"/>)), with their values, in
/// ordinal order of name, read only when a project tag names the entry.
/// </param>
internal sealed record EnvEntry(VaultEntry Entry, IReadOnlyList<string> Tags, IReadOnlyList<KeyValuePair<string, string>> Fields)
{
    private VaultEntry Entry { get; } = Entry;

    private IReadOnlyList<string> Tags { get; } = Tags;

    private IReadOnlyList<KeyValuePair<string, string>> Fields { get; } = Fields;

    /// <summary>The item's UUID as hex, or null when it could not be read.</summary>
    public string? Uuid => Entry.Uuid;

    /// <summary>Its own tags, each as a project tag reads it.</summary>
    public IEnumerable<ProjectTag> ProjectTags => Tags.Select(ProjectTag.Read);

    /// <summary>Each environment its own tags put it in.</summary>
    public IEnumerable<ProjectMembership> Memberships =>
        ProjectTags.Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new ProjectMembership(tag.Project!, tag.Environment!));

    /// <summary>The projects its own tags put it in, each once.</summary>
    public IEnumerable<string> Projects => Memberships.Select(membership => membership.Project).Distinct(StringComparer.Ordinal);

    /// <summary>Whether releasing one of its values must be asked about live, by any of its own tags.</summary>
    public bool RequiresLiveApproval => EnvProfileNames.RequiresLiveApproval(Tags);

    /// <summary>The value of one of its standard fields: <c>username</c>, <c>url</c>, <c>notes</c>, or its password for any other name.</summary>
    /// <param name="field">The standard field's name.</param>
    /// <returns>The field's value.</returns>
    public string StandardValue(string field) => field switch
    {
        "username" => Entry.Username,
        "url" => Entry.Url,
        "notes" => Entry.Notes,
        _ => Entry.Password,
    };

    /// <summary>The entry's name.</summary>
    public EntryName Name => EntryName.Of(Entry);

    /// <summary>Each of its groups' own names from the top of the vault down, which <see cref="EnvConvention.IsHomeGroup"/> matches.</summary>
    public IReadOnlyList<string> GroupNames { get; init; } = [];

    /// <summary>The name of each of its custom fields in ordinal order, read only when a project tag names the entry; no value.</summary>
    public IReadOnlyList<string> FieldNames { get; init; } = [];

    /// <summary>Each field keypaste's stored field layout (<c>keypaste.fields</c>) names, held or not, read only when a project tag names the entry.</summary>
    /// <remarks>A field renamed in another app keeps its old name here, which tells a renamed field from one that was already there.</remarks>
    public IReadOnlyList<string> LaidOutFields { get; init; } = [];

    /// <summary>
    /// Its attachments that may be File variables, named as <see cref="Fields"/> are, in ordinal order of name, read only when a project tag
    /// names the entry: each one's content as base64 only for a release, and otherwise, or over <see cref="EntryAttachment.MaximumSize"/>, its size alone.
    /// </summary>
    public IReadOnlyList<EnvAttachment> Files { get; init; } = [];

    /// <summary>Its fields <see cref="KnownPlainFields.FillsIn"/> accepts with their values, read only when a project tag names the entry: no variable, only what a placeholder may fill in from.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> PlainFields { get; init; } = [];

    /// <summary>The names of <see cref="PlainFields"/> that are hidden, as a project's value is, so a run's output is scrubbed of them.</summary>
    internal IReadOnlySet<string> HiddenPlainFields { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>What a placeholder in one of its values may fill in from.</summary>
    /// <remarks>A placeholder never fills in a reference's source here: a run is decided by the items its variables name, so a value reaching another item through a placeholder is refused.</remarks>
    internal PlaceholderFields Placeholders => PlaceholderFields.Of(Entry, Fields, FieldNames, FieldTypes, PlainFields, hidden: HiddenPlainFields, address: Address);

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
        Tags.Select(ProjectTag.Read).Any(tag => tag.Kind == ProjectTagKind.Member
            && string.Equals(tag.Project, project, StringComparison.Ordinal)
            && string.Equals(tag.Environment, environment, StringComparison.Ordinal));

    /// <summary>Whether one of its own tags puts it in any environment of a project.</summary>
    /// <param name="project">The project.</param>
    /// <returns><see langword="true"/> for a member tag naming it.</returns>
    public bool IsTaggedInto(string project) =>
        Tags.Select(ProjectTag.Read).Any(tag => tag.Kind == ProjectTagKind.Member && string.Equals(tag.Project, project, StringComparison.Ordinal));

    /// <summary>Whether any of its own tags puts it in any project.</summary>
    public bool IsTagged => Tags.Any(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member);

    /// <summary>Whether it sits in one of keypaste's own groups (<see cref="ReservedGroups"/>), which no project reads.</summary>
    public bool IsInReservedGroup => ReservedGroups.IsReserved(Entry.GroupPath);

    /// <summary>Its fields that are variables of a project, as <see cref="EnvConvention.IsVariableField"/> reads them, in <see cref="Fields"/> order.</summary>
    /// <param name="project">The project.</param>
    /// <returns>Each such field with its value.</returns>
    public IEnumerable<KeyValuePair<string, string>> VariableFields(string project) =>
        Fields.Where(field => EnvConvention.IsVariableField(field.Key, Name.Title));

    /// <summary>Its attachments that are File variables of a project, named as <see cref="VariableFields"/> are, in <see cref="Files"/> order.</summary>
    /// <param name="project">The project.</param>
    /// <returns>Each such attachment with its content.</returns>
    public IEnumerable<EnvAttachment> VariableFiles(string project) =>
        Files.Where(file => EnvConvention.IsVariableField(file.Name, Name.Title));

    /// <summary>When it expired, or null when it has not by <paramref name="now"/>.</summary>
    /// <param name="now">What expiry is judged against.</param>
    /// <returns>Its expiry time, when that is at or before now.</returns>
    public DateTimeOffset? ExpiredAt(DateTimeOffset now) =>
        Entry.Expires is { } expires && expires <= now ? expires : null;

    /// <summary>The other environments its own tags put it in, besides <paramref name="project"/>/<paramref name="environment"/>, in ordinal order.</summary>
    /// <param name="project">The project left out.</param>
    /// <param name="environment">The environment left out.</param>
    /// <returns>Each other membership once.</returns>
    public IReadOnlyList<ProjectMembership> AlsoIn(string project, string environment) =>
    [
        .. Tags
            .Select(ProjectTag.Read)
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
/// <param name="Base64">Its content as base64; null when it is empty, over <see cref="EntryAttachment.MaximumSize"/>, or read for no release.</param>
internal sealed record EnvAttachment(string Name, long Size, string? Base64)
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
    public IReadOnlyList<Projects.StoredProjectRecord> Records { get; init; } = [];
}
