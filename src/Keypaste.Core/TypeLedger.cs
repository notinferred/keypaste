namespace Keypaste.Core;

/// <summary>
/// The field types this computer knows an open vault's fields by: those its agent rules record, under their seal, and those seen in this
/// unlock but not yet written there. A field is decided by the stricter of the type stored and the type recorded, so a looser type another
/// program or a synced copy writes keeps the stricter one until the person confirms the new type in this computer's app.
/// </summary>
/// <remarks>
/// A type seen is held here, in memory, and written with the next sealed change to the rules, so seeing one forces no save of the vault.
/// One seen but never written, because the app quit or failed first, is seen again at the next unlock as whatever the vault then stores.
/// A type is known by its item and its field's name, so it follows a rename; the old name keeps its own, for whatever is next called that.
/// </remarks>
internal sealed class TypeLedger
{
    /// <summary>What a field was known by at one moment.</summary>
    /// <param name="IsRead">Whether this computer's records had been read.</param>
    /// <param name="Type">The type, or null for none.</param>
    internal readonly record struct KnownType(bool IsRead, FieldType? Type);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, FieldType> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FieldType> _decided = new(StringComparer.Ordinal);
    private readonly List<(string From, string To)> _renamed = [];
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

            foreach (var key in _decided.Where(decided => !records.TryGetValue(decided.Key, out var held) || held == decided.Value).Select(decided => decided.Key).ToList())
            {
                _decided.Remove(key);
            }

            // A field renamed before the records were read is known by its old name until now.
            foreach (var (from, to) in _renamed)
            {
                Follow(from, to);
            }

            _renamed.Clear();
        }
    }

    /// <summary>Takes the records a sealed change just wrote, which hold every type seen or decided so far, or the one the person confirmed in its place.</summary>
    /// <param name="records">The records written.</param>
    /// <param name="full">Whether some could not be kept.</param>
    internal void Written(IReadOnlyDictionary<string, FieldType> records, bool full)
    {
        ArgumentNullException.ThrowIfNull(records);

        lock (_gate)
        {
            // A full file already holds unrecorded fields to at least a Secret.
            foreach (var key in _seen.Keys.Where(key => records.ContainsKey(key) || (full && _seen[key] == FieldType.Secret)).ToList())
            {
                _seen.Remove(key);
            }

            _decided.Clear();
            Load(records, full);
        }
    }

    /// <summary>Whether something seen or decided in this unlock is still to be written to the rules.</summary>
    internal bool HoldsNews
    {
        get
        {
            lock (_gate)
            {
                return _seen.Count + _decided.Count > 0;
            }
        }
    }

    /// <summary>The types this computer's keypaste decided anew for a value it wrote, in place of the stricter ones the rules record.</summary>
    internal IReadOnlyDictionary<string, FieldType> Decided
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, FieldType>(_decided, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>Carries what a field is known by to the name it was given, unless that name is known by something stricter.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="renames">Each field's old and new name, all given at once, so two can trade names.</param>
    internal void Renamed(string item, IReadOnlyList<(string From, string To)> renames)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(renames);

        List<(string From, string To)> keys = [.. renames.Select(rename => (Agents.AgentRules.RecordKey(item, rename.From), Agents.AgentRules.RecordKey(item, rename.To)))];

        lock (_gate)
        {
            List<(string To, FieldType Type)> known = [.. keys.Select(key => (key.To, Held(key.From))).Where(held => held.Item2 is not null).Select(held => (held.To, held.Item2!.Value))];

            foreach (var (to, type) in known)
            {
                Know(to, type);
            }

            if (!Loaded)
            {
                _renamed.AddRange(keys);
            }
        }
    }

    /// <summary>Takes the type keypaste decided on this computer for a value it just wrote to a field whose type the person never picked.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="type">The type decided.</param>
    internal void Redecided(string item, string field, FieldType type)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        var key = Agents.AgentRules.RecordKey(item, field);

        lock (_gate)
        {
            _seen.Remove(key);

            if (Loaded && (!_recorded.TryGetValue(key, out var recorded) || recorded == type))
            {
                _decided.Remove(key);
                return;
            }

            _decided[key] = type;
        }
    }

    /// <summary>What a field is known by now, for <see cref="PutBack"/> once a change of its value is undone.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field's name.</param>
    internal KnownType KnownOf(string item, string field)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        lock (_gate)
        {
            return new KnownType(Loaded, Held(Agents.AgentRules.RecordKey(item, field)));
        }
    }

    /// <summary>Makes a field known again as it was before a change that is undone, whatever was decided or written to the rules since.</summary>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="was">What it was known by then.</param>
    /// <param name="stored">The type the vault stores for it again, which decides alone where nothing was known.</param>
    internal void PutBack(string item, string field, KnownType was, FieldType stored)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(field);

        var key = Agents.AgentRules.RecordKey(item, field);

        lock (_gate)
        {
            _seen.Remove(key);
            _decided.Remove(key);

            if (!was.IsRead)
            {
                // The records may have known it as something stricter, so what they say holds.
                Know(key, was.Type is { } seen ? FieldTypes.Stricter(stored, seen) : stored);
                return;
            }

            var type = was.Type ?? stored;

            if (!_recorded.TryGetValue(key, out var recorded))
            {
                Know(key, type);
            }
            else if (FieldTypes.Strictness(type) > FieldTypes.Strictness(recorded))
            {
                _seen[key] = type;
            }
            else if (type != FieldTypes.OfText(recorded))
            {
                _decided[key] = type;
            }
        }
    }

    private FieldType? Held(string key) =>
        _seen.TryGetValue(key, out var seen) ? seen
            : _decided.TryGetValue(key, out var decided) ? decided
            : _recorded.TryGetValue(key, out var recorded) ? FieldTypes.OfText(recorded)
            : null;

    private void Follow(string from, string to)
    {
        if (Held(from) is { } type)
        {
            Know(to, type);
        }
    }

    private void Know(string key, FieldType type)
    {
        if (FieldTypes.Strictness(type) > 0 && (Held(key) is not { } held || FieldTypes.Strictness(type) > FieldTypes.Strictness(held)))
        {
            _seen[key] = type;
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

        if (item is null)
        {
            return type;
        }

        var key = Agents.AgentRules.RecordKey(item, field);

        lock (_gate)
        {
            var held = Held(key);
            Know(key, type);
            return held is { } known ? FieldTypes.Stricter(type, known) : _full ? FieldTypes.Stricter(type, FieldType.Secret) : type;
        }
    }
}
