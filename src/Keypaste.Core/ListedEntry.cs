namespace Keypaste.Core;

/// <summary>An entry as a listing names it to an agent: where it is, which fields may be asked for with their types, and its project tags.</summary>
/// <remarks>
/// Every member is a name, so like <see cref="EntryName"/> it has nowhere to put a value.
/// </remarks>
/// <param name="Name">The entry, unsanitized.</param>
/// <param name="Fields">The fields that hold something and may be asked for: the standard ones first, in <see cref="CredentialFields.All"/> order, then <c>totp</c> when a field a TOTP is read from holds anything, then custom ones, ordinally.</param>
/// <param name="Tags">Its own project tags as written, each one <see cref="ProjectTag"/> reads as a member.</param>
public sealed record ListedEntry(EntryName Name, IReadOnlyList<string> Fields, IReadOnlyList<string> Tags)
{
    private static readonly IReadOnlyDictionary<string, FieldType> _untyped = new Dictionary<string, FieldType>(StringComparer.Ordinal);

    /// <summary>The type that decides each custom field of <see cref="Fields"/> by name; <see cref="TypeOf"/> reads it.</summary>
    public IReadOnlyDictionary<string, FieldType> Types { get; init; } = _untyped;

    /// <summary>Its custom fields that hold nothing, ordinally, which a listing names as such and never offers to ask for.</summary>
    public IReadOnlyList<string> WithoutValue { get; init; } = [];

    /// <summary>When it expires or expired, or null when it never does.</summary>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>The item's UUID as hex, for the owner's audit log alone: no message carries it, and it is off <see cref="Name"/> so nothing addresses the item by it. Null where the entry came from a message.</summary>
    internal string? Item { get; init; }

    /// <summary>Its own project tags as written, each one <see cref="ProjectTag"/> reads as a member.</summary>
    public IReadOnlyList<string> Tags
    {
        get;
        init
        {
            field = value;
            Projects = ProjectsOf(value);
            Stages = StagesOf(value);
        }
    } = Tags;

    /// <summary>The projects its own tags make it a member of, ordinally and each once.</summary>
    /// <remarks>Read once from <see cref="Tags"/> and again whenever they are set, since a search reads it for every pair of entries.</remarks>
    internal IReadOnlyList<string> Projects { get; private init; } = ProjectsOf(Tags);

    /// <summary>The stages its own project tags name, such as <c>prod</c> in <c>env:web:prod</c>, ordinally and each once; a tag naming none adds none.</summary>
    internal IReadOnlyList<string> Stages { get; private init; } = StagesOf(Tags);

    /// <summary>This entry as a reach shows it: the fields the reach covers.</summary>
    /// <param name="reach">How much of the entry an exposure reaches.</param>
    /// <returns>The entry with only those fields.</returns>
    public ListedEntry Within(ExposureReach reach) =>
        this with
        {
            Fields = [.. Fields.Where(field => EntryExposure.Permits(reach, field))],
            WithoutValue = [.. WithoutValue.Where(field => EntryExposure.Permits(reach, field))],
        };

    /// <summary>The type that decides one of <see cref="Fields"/>.</summary>
    /// <param name="field">The field as a request names it.</param>
    /// <returns>A standard field's, <c>totp</c>'s or a listed custom field's type; <see cref="FieldType.Secret"/> for a custom field <see cref="Types"/> does not name.</returns>
    public FieldType TypeOf(string field) =>
        FieldTypes.OfRequest(field, ItemKind.None, Types.TryGetValue(field, out var type) ? type : null, isProtected: false);

    /// <summary>Whether another names the same entry, fields with their types and tags, in the same order.</summary>
    /// <param name="other">The other entry.</param>
    /// <returns><see langword="true"/> when every name matches ordinally and every field's type is the same.</returns>
    public bool Equals(ListedEntry? other) =>
        other is not null
        && Name == other.Name
        && Fields.SequenceEqual(other.Fields, StringComparer.Ordinal)
        && Fields.All(field => TypeOf(field) == other.TypeOf(field))
        && WithoutValue.SequenceEqual(other.WithoutValue, StringComparer.Ordinal)
        && Expires == other.Expires
        && Tags.SequenceEqual(other.Tags, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => Name.GetHashCode();

    private static IReadOnlyList<string> ProjectsOf(IReadOnlyList<string> tags) =>
        [.. tags.Select(ProjectTag.Read).Select(tag => tag.Project).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static IReadOnlyList<string> StagesOf(IReadOnlyList<string> tags) =>
        [
            .. tags.Select(ProjectTag.Read)
                .Where(tag => tag.Kind == ProjectTagKind.Member && tag.Tag.AsSpan(ProjectTag.Prefix.Length).Contains(':'))
                .Select(tag => tag.Environment)
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
}
