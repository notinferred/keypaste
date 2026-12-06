namespace Keypaste.Core;

/// <summary>One live entry as project resolution reads it.</summary>
/// <param name="Entry">Its standard fields and place.</param>
/// <param name="Tags">Its own tags, never its group's.</param>
/// <param name="Fields">
/// Its custom fields that may be variables (<see cref="EnvConvention.IsEnvNamedField"/>, or <see cref="EnvConvention.IsHomeVariableName"/> on a project's own item), with their values, in
/// ordinal order of name, read only when a project tag names the entry.
/// </param>
internal sealed record EnvEntry(VaultEntry Entry, IReadOnlyList<string> Tags, IReadOnlyList<KeyValuePair<string, string>> Fields)
{
    /// <summary>The entry's name.</summary>
    public EntryName Name => EntryName.Of(Entry);

    /// <summary>Each of its groups' own names from the top of the vault down, which <see cref="EnvConvention.IsHomeGroup"/> matches.</summary>
    public IReadOnlyList<string> GroupNames { get; init; } = [];

    /// <summary>The name of each of its custom fields in ordinal order, read only when a project tag names the entry; no value.</summary>
    public IReadOnlyList<string> FieldNames { get; init; } = [];

    /// <summary>Each field keypaste's stored field layout (<c>keypaste.fields</c>) names, held or not, read only when a project tag names the entry.</summary>
    /// <remarks>A field renamed in another app keeps its old name here, which tells a renamed field from one that was already there.</remarks>
    public IReadOnlyList<string> LaidOutFields { get; init; } = [];

    /// <summary>Its unprotected <see cref="KnownPlainFields"/> with their values, read only when a project tag names the entry: no variable, only what a placeholder may fill in from.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> PlainFields { get; init; } = [];

    /// <summary>What a placeholder in one of its values may fill in from.</summary>
    internal PlaceholderFields Placeholders => PlaceholderFields.Of(Entry, Fields, FieldNames, PlainFields);

    /// <summary>Whether one of its own tags puts it in a project's environment.</summary>
    /// <param name="project">The project.</param>
    /// <param name="environment">The environment.</param>
    /// <returns><see langword="true"/> for a member tag naming both.</returns>
    public bool IsTaggedInto(string project, string environment) =>
        Tags.Select(ProjectTag.Read).Any(tag => tag.Kind == ProjectTagKind.Member
            && string.Equals(tag.Project, project, StringComparison.Ordinal)
            && string.Equals(tag.Environment, environment, StringComparison.Ordinal));

    /// <summary>Whether any of its own tags puts it in any project.</summary>
    public bool IsTagged => Tags.Any(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member);
}

/// <summary>Every live entry and group path of a vault, read together, for resolving projects.</summary>
/// <param name="Entries">Every entry outside the recycle bin, depth-first.</param>
/// <param name="GroupPaths">Every group path outside the recycle bin.</param>
internal sealed record EnvSnapshot(IReadOnlyList<EnvEntry> Entries, IReadOnlyList<string> GroupPaths)
{
    /// <summary>Each project record, read under the same lock, so an ID resolves against the entries read with it.</summary>
    public IReadOnlyList<Projects.StoredProjectRecord> Records { get; init; } = [];
}
