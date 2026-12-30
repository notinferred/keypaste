namespace Keypaste.Core.Audit;

/// <summary>What the items, projects and stages that lines hold by ID are called now, so a list of activity shows today's names.</summary>
/// <remarks>The lines keep the names they were written with; what is gone from the vault, or in a vault that is locked, is shown by those.</remarks>
public sealed class AuditNames
{
    private readonly string _vaultKey;
    private readonly string? _vaultId;
    private readonly IReadOnlyDictionary<string, string> _items;
    private readonly IReadOnlyDictionary<(string Project, string? Stage), AuditPlace> _places;

    private AuditNames(string vaultKey, string? vaultId, IReadOnlyDictionary<string, string> items, IReadOnlyDictionary<(string Project, string? Stage), AuditPlace> places) =>
        (_vaultKey, _vaultId, _items, _places) = (vaultKey, vaultId, items, places);

    /// <summary>No name but those the lines hold.</summary>
    public static AuditNames None { get; } = new(string.Empty, null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), new Dictionary<(string Project, string? Stage), AuditPlace>());

    /// <summary>Reads the names of everything one vault's lines hold by ID.</summary>
    /// <param name="lines">The lines.</param>
    /// <param name="vaultKey">The vault, by its identity key; other vaults' lines keep their names.</param>
    /// <param name="itemNow">What an item is called now, by its UUID as a line spells it, or null when it is gone.</param>
    /// <param name="placeNow">What a project and stage are called now, or null when they are gone.</param>
    /// <param name="vaultId">The ID kept for this vault in the agent rules, or null while there is none.</param>
    /// <returns>The names.</returns>
    public static AuditNames Read(IEnumerable<AuditEntry> lines, string vaultKey, Func<string, string?> itemNow, Func<AuditPlace, AuditPlace?> placeNow, string? vaultId = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(vaultKey);
        ArgumentNullException.ThrowIfNull(itemNow);
        ArgumentNullException.ThrowIfNull(placeNow);

        var its = lines.Where(line => line.BelongsTo(vaultKey, vaultId)).ToList();
        Dictionary<string, string> items = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<(string Project, string? Stage), AuditPlace> places = [];

        foreach (var item in its.SelectMany(line => line.Items.Append(line.Item)).Where(item => item.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (itemNow(item) is { } name)
            {
                items[item] = name;
            }
        }

        foreach (var place in its.Select(line => line.Place).OfType<AuditPlace>().Distinct())
        {
            if (placeNow(place) is { } named)
            {
                places[(place.ProjectId!, place.StageId)] = named;
            }
        }

        return new AuditNames(vaultKey, vaultId, items, places);
    }

    /// <summary>Whether another reading found the same names.</summary>
    /// <param name="other">The other.</param>
    /// <returns>Whether a list made with it needs no new one.</returns>
    public bool IsSameAs(AuditNames other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return string.Equals(_vaultKey, other._vaultKey, StringComparison.Ordinal)
            && string.Equals(_vaultId, other._vaultId, StringComparison.Ordinal)
            && _items.Count == other._items.Count && !_items.Except(other._items).Any()
            && _places.Count == other._places.Count && !_places.Except(other._places).Any();
    }

    /// <summary>Whether the vault no longer has the one item a line is about, so another item of the name is not what it was about.</summary>
    /// <param name="line">The line.</param>
    /// <returns>False for a line that holds no ID, or that another vault answered.</returns>
    public bool IsGone(AuditEntry line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return line.Item.Length > 0 && line.BelongsTo(_vaultKey, _vaultId) && !_items.ContainsKey(line.Item);
    }

    /// <summary>A line with today's names in place of the ones it was written with.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The line to show.</returns>
    public AuditEntry Now(AuditEntry line)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (!line.BelongsTo(_vaultKey, _vaultId))
        {
            return line;
        }

        var entry = line.Place is { } place ? _places.TryGetValue((place.ProjectId!, place.StageId), out var now) ? Spelled(line.Entry, now) : line.Entry
            : line.Item.Length > 0 && line.Entry.Length > 0 ? _items.GetValueOrDefault(line.Item, line.Entry)
            : line.Entry;

        // Two items of one name are one entry with two IDs, and then nothing pairs them.
        var entries = line.Entries.Count == line.Items.Count ? [.. line.Entries.Select((name, at) => _items.GetValueOrDefault(line.Items[at], name))]
            : line is { Item.Length: > 0, Entries.Count: 1 } ? [_items.GetValueOrDefault(line.Item, line.Entries[0])]
            : line.Entries;

        return line with { Entry = entry, Entries = entries };
    }

    /// <summary>A project's place as a line of its kind writes it: a run's as its set's name, any other as project and stage.</summary>
    private static string Spelled(string written, AuditPlace now) =>
        written.Length == 0 ? written
        : EntryNameSanitizer.SanitizePath(
            !written.StartsWith($"{EnvConvention.RootGroup}/", StringComparison.Ordinal) ? $"{now.Project}/{now.Stage ?? EnvProfileNames.Default}"
            : written.EndsWith($"/{EnvProfileNames.Default}", StringComparison.Ordinal) ? $"{EnvConvention.GroupPath(now.Project)}/{now.Stage ?? EnvProfileNames.Default}"
            : EnvProfileNames.SetName(now.Project, now.Stage ?? EnvProfileNames.Default),
            maximumLength: AuditArgs.EntryLength).Text;
}
