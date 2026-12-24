namespace Keypaste.Core;

/// <summary>
/// The field types this computer knows an open vault's fields by: those its agent rules record, under their seal, and those seen in this
/// unlock but not yet written there. A field is decided by the stricter of the type stored and the type recorded, so a looser type another
/// program or a synced copy writes keeps the stricter one until the person confirms the new type in this computer's app.
/// </summary>
/// <remarks>
/// A type seen is held here, in memory, and written with the next sealed change to the rules, so seeing one forces no save of the vault.
/// One seen but never written, because the app quit or failed first, is seen again at the next unlock as whatever the vault then stores.
/// </remarks>
internal sealed class TypeLedger
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FieldType> _seen = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, FieldType> _recorded = new Dictionary<string, FieldType>(StringComparer.Ordinal);
    private bool _full;

    /// <summary>Whether the records have been read since the vault opened, so every field has been looked at once.</summary>
    internal bool Loaded { get; private set; }

    /// <summary>Takes the records the rules hold now.</summary>
    /// <param name="records">The records, by <see cref="Agents.AgentRules.RecordKey"/>.</param>
    /// <param name="full">Whether some could not be kept, so every unrecorded field counts as at least a Secret.</param>
    internal void Load(IReadOnlyDictionary<string, FieldType> records, bool full)
    {
        ArgumentNullException.ThrowIfNull(records);

        lock (_gate)
        {
            _recorded = records;
            _full = full;
            Loaded = true;

            foreach (var key in _seen.Where(seen => records.TryGetValue(seen.Key, out var held) && FieldTypes.Strictness(held) >= FieldTypes.Strictness(seen.Value)).Select(seen => seen.Key).ToList())
            {
                _seen.Remove(key);
            }
        }
    }

    /// <summary>The types seen in this unlock that the rules do not yet record.</summary>
    internal IReadOnlyDictionary<string, FieldType> Seen
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, FieldType>(_seen, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>The type that decides a custom field on a path no agent rule decides, seeing it as it goes.</summary>
    /// <param name="item">The item's UUID as hex, or null when it has none, which is decided as stored.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="type">The type its name, kind and stored type give it (<see cref="FieldTypes.OfCustom"/>).</param>
    /// <returns>The stricter of it and the type recorded; with none recorded and no room left for records, at least a Secret.</returns>
    internal FieldType Effective(string? item, string field, FieldType type)
    {
        ArgumentNullException.ThrowIfNull(field);

        // A record is kept by name, so one of a custom field called username would decide the item's own username.
        if (item is null || CredentialFields.IsStandard(field))
        {
            return type;
        }

        var key = Agents.AgentRules.RecordKey(item, field);

        lock (_gate)
        {
            FieldType? held = _seen.TryGetValue(key, out var seen) ? seen : _recorded.TryGetValue(key, out var recorded) ? recorded : null;

            if (FieldTypes.Strictness(type) > 0 && (held is null || FieldTypes.Strictness(type) > FieldTypes.Strictness(held.Value)))
            {
                _seen[key] = type;
            }

            return held is { } known ? FieldTypes.Stricter(type, known) : _full ? FieldTypes.Stricter(type, FieldType.Secret) : type;
        }
    }
}
