
namespace Keypaste.Core;

/// <summary>A value with its own item's placeholders filled in, or why it cannot leave keypaste.</summary>
/// <remarks><see cref="ToString"/> never shows the value or anything filled into it.</remarks>
public sealed class PlaceholderFill
{
    private PlaceholderFill(string? value, string? refusal, IReadOnlyList<string> parts)
    {
        Value = value;
        Refusal = refusal;
        Parts = parts;
    }

    /// <summary>The value with every placeholder filled in, or null when it was refused.</summary>
    public string? Value { get; }

    /// <summary>
    /// Why the value was refused, completing a sentence about it, such as <c>holds the KeePass placeholder
    /// {REF:…}, which keypaste does not fill in</c>; null when it was filled. It names a placeholder, never a value.
    /// </summary>
    public string? Refusal { get; }

    /// <summary>Whether what refused the value is a placeholder in it, rather than a reason of the value's own.</summary>
    internal bool IsPlaceholder { get; private init; }

    /// <summary>Each distinct non-empty secret text filled in at any depth, so a run's output can be scrubbed of it; a known plain field's own value, such as a port, is not one.</summary>
    internal IReadOnlyList<string> Parts { get; }

    internal static PlaceholderFill Filled(string value, IReadOnlyList<string> parts) => new(value, null, parts);

    internal static PlaceholderFill Refused(PlaceholderRefusal refusal) => new(null, refusal.Reason, []) { IsPlaceholder = true };

    /// <summary>A value that cannot leave for a reason of its own, completing a sentence about the value.</summary>
    internal static PlaceholderFill Refused(string reason) => new(null, reason, []);

    /// <summary>The refusal, or <c>filled</c>.</summary>
    /// <returns>Never the value.</returns>
    public override string ToString() => Refusal ?? "filled";
}

/// <summary>A placeholder that refuses its value wherever it would leave, and why.</summary>
/// <param name="Placeholder">How it is shown: its keyword, or a <c>{S:…}</c> field's name only when its item has that field.</param>
/// <param name="Ending">Why, completing <c>which …</c>, such as <c>keypaste does not fill in</c>.</param>
internal sealed record PlaceholderRefusal(string Placeholder, string Ending)
{
    /// <summary>The refusal as it completes a sentence about the value.</summary>
    internal string Reason => $"holds the KeePass placeholder {Placeholder}, which {Ending}";
}

/// <summary>The placeholders a value an edit writes plants, as a terminal edit's prompt names them.</summary>
/// <param name="Fills">Each placeholder that fills in from the item when the value leaves, as shown, in the order first written.</param>
/// <param name="Refused">The first one that refuses the value wherever it would leave, or null when none does.</param>
internal sealed record PlantedPlaceholders(IReadOnlyList<string> Fills, PlaceholderRefusal? Refused);

/// <summary>A Database item's DATABASE_URL while its fields are the connection: the text KeePass apps fill in, which keypaste writes from the fields instead.</summary>
/// <param name="Text">DATABASE_URL as stored.</param>
/// <param name="Options">Its Options field, or null where it has none.</param>
internal sealed record DatabaseTemplate(string Text, string? Options)
{
    /// <summary>Its type only, since the options can hold a secret.</summary>
    /// <returns>The type's name.</returns>
    public override string ToString() => nameof(DatabaseTemplate);
}

/// <summary>What a placeholder in one item's value may fill in from: its standard fields, its custom fields keypaste releases by name, and its known plain fields.</summary>
/// <remarks>Every custom field's name is kept, so a refusal can tell a field keypaste never releases from one the item lacks.</remarks>
internal sealed class PlaceholderFields
{
    private readonly Func<string, string> _stored;
    private readonly HashSet<string> _readable;
    private readonly HashSet<string> _given;
    private readonly HashSet<string> _names;
    private readonly HashSet<string> _plain;
    private readonly IReadOnlyDictionary<string, FollowedReference>? _references;
    private readonly string? _address;
    private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

    private PlaceholderFields(Func<string, string> stored, HashSet<string> readable, HashSet<string> given, HashSet<string> names, HashSet<string> plain, IReadOnlyDictionary<string, FollowedReference>? references, string? address)
    {
        _stored = stored;
        _readable = readable;
        _given = given;
        _names = names;
        _plain = plain;
        _references = references;
        _address = address;
    }

    /// <summary>One item's fields.</summary>
    /// <param name="entry">Its standard fields.</param>
    /// <param name="fields">Custom fields with their values; only those <see cref="CredentialFields.IsCustom"/> accepts are kept.</param>
    /// <param name="names">The name of each of its custom fields, whatever keypaste does with it.</param>
    /// <param name="plainFields">
    /// The custom fields <see cref="KnownPlainFields.FillsIn"/> accepts with their values, which only the caller can tell; only those
    /// <see cref="KnownPlainFields"/> names are kept, so a field whose protection is not known never fills in as a plain one.
    /// </param>
    /// <param name="types">
    /// The type that decides each custom field, a field it does not name counting as Secret; a field released as anything but its value,
    /// such as a one-time code or a private key, is named and never filled in, so a placeholder naming it is refused.
    /// </param>
    /// <param name="references">
    /// Each field whose whole value is a reference, by the name a placeholder gives it, followed to its source; a reference it does not
    /// hold fills in nothing.
    /// </param>
    /// <param name="hidden">Those of <paramref name="plainFields"/> that are hidden, whose value is a secret once filled in; null for none.</param>
    /// <param name="address">Its DATABASE_URL when the item's fields are its connection, or null.</param>
    /// <returns>The fields.</returns>
    internal static PlaceholderFields Of(
        VaultEntry entry,
        IEnumerable<KeyValuePair<string, string>> fields,
        IEnumerable<string> names,
        IReadOnlyDictionary<string, FieldType> types,
        IEnumerable<KeyValuePair<string, string>>? plainFields = null,
        IReadOnlyDictionary<string, FollowedReference>? references = null,
        IReadOnlySet<string>? hidden = null,
        DatabaseTemplate? address = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(fields);

        Dictionary<string, string> stored = new(StringComparer.Ordinal)
        {
            ["Title"] = entry.Title,
            ["UserName"] = entry.Username,
            ["Password"] = entry.Password,
            ["URL"] = entry.Url,
            ["Notes"] = entry.Notes,
        };

        List<string> custom = [];
        List<string> plain = [];

        foreach (var (held, into) in fields.Select(field => (field, custom)).Concat((plainFields ?? []).Select(field => (field, plain))))
        {
            stored[held.Key] = held.Value;
            into.Add(held.Key);
        }

        // A project's reading leaves Options out, since no project variable is named so; the address needs it.
        if (address?.Options is { } options)
        {
            stored.TryAdd(KindFieldNames.Options, options);
        }

        return Reading(entry.Kind, name => stored[name], custom, names, types, plain, references, hidden, address);
    }

    /// <summary>One item's fields, each read only once a placeholder names it, so every use is under the lock the item is read under.</summary>
    /// <param name="kind">The item's kind.</param>
    /// <param name="stored">A field's value as the item holds it, a standard one it lacks being empty.</param>
    /// <param name="fields">Its custom fields by name.</param>
    /// <param name="names">The name of each of its custom fields, whatever keypaste does with it.</param>
    /// <param name="types">The type that decides each custom field.</param>
    /// <param name="plainFields">The custom fields <see cref="KnownPlainFields.FillsIn"/> accepts.</param>
    /// <param name="references">Each field that is a reference, followed.</param>
    /// <param name="hidden">Those of <paramref name="plainFields"/> that are hidden.</param>
    /// <param name="address">Its DATABASE_URL when the item's fields are its connection, or null.</param>
    /// <returns>The fields.</returns>
    internal static PlaceholderFields Reading(
        ItemKind kind,
        Func<string, string> stored,
        IEnumerable<string> fields,
        IEnumerable<string> names,
        IReadOnlyDictionary<string, FieldType> types,
        IEnumerable<string> plainFields,
        IReadOnlyDictionary<string, FollowedReference>? references,
        IReadOnlySet<string>? hidden,
        DatabaseTemplate? address)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(types);

        bool GivesValue(string name) =>
            (types.TryGetValue(name, out var type) ? type : FieldType.Secret) is var held && FieldRelease.Reaches(held) && FieldTypes.Of(held).Release == ReleaseForm.Value;

        List<string> custom = [.. fields.Where(CredentialFields.IsCustom)];
        List<string> plain = [.. plainFields.Where(name => KnownPlainFields.IsPlain(name, isProtected: false, kind) && GivesValue(name))];
        HashSet<string> given = new(["Title", "UserName", "Password", "URL", "Notes", .. custom.Where(GivesValue), .. plain], StringComparer.Ordinal);

        if (address?.Options is not null)
        {
            given.Add(KindFieldNames.Options);
        }

        return new PlaceholderFields(
            stored,
            new(given.Concat(custom), StringComparer.Ordinal),
            given,
            new(given.Concat(names), StringComparer.Ordinal),
            new(plain.Where(name => hidden?.Contains(name) != true), StringComparer.Ordinal),
            references,
            address?.Text);
    }

    /// <summary>An item's fields known by name only, each read as empty, for judging a value before it is written by the rule <see cref="Of"/> fills it by.</summary>
    /// <param name="fields">Each custom field the item will have, with whether it is protected.</param>
    /// <returns>The fields.</returns>
    internal static PlaceholderFields Named(IEnumerable<EntryField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        List<EntryField> known = [.. fields];

        return Of(
            new VaultEntry { Title = string.Empty },
            known.Select(field => KeyValuePair.Create(field.Name, string.Empty)),
            known.Select(field => field.Name),
            known.DistinctBy(field => field.Name, StringComparer.Ordinal).ToDictionary(field => field.Name, field => field.Type ?? FieldType.Secret, StringComparer.Ordinal),
            known.Where(field => KnownPlainFields.FillsIn(field.Name, field.IsProtected, field.FillsThoughHidden, ItemKind.None)).Select(field => KeyValuePair.Create(field.Name, string.Empty)));
    }

    /// <summary>Whether a placeholder fills in from this field as a known plain field, whose value is no secret.</summary>
    /// <param name="field">The field's name.</param>
    /// <returns><see langword="true"/> for a field <see cref="KnownPlainFields"/> names that is not hidden; once its <see cref="Value"/> is read, for no reference either.</returns>
    internal bool IsPlain(string field) => _plain.Contains(field);

    /// <summary>Whether a value is the item's DATABASE_URL while its fields are the connection, so it is written from them.</summary>
    /// <param name="value">The value as stored.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal bool IsAddress(string value) => _address is not null && string.Equals(value, _address, StringComparison.Ordinal);

    /// <summary>Whether the item has a field of this name, a standard one or any custom one, matched exactly.</summary>
    /// <param name="field">The field's name.</param>
    /// <returns><see langword="true"/> when it has.</returns>
    internal bool Has(string field) => _names.Contains(field);

    /// <summary>The value a placeholder fills in from a field, matched exactly.</summary>
    /// <param name="field">The field's name.</param>
    /// <returns>The value, or null when the item has no such field or keypaste never releases it.</returns>
    internal string? Value(string field) => _values.TryGetValue(field, out var value) ? value : _values[field] = Read(field);

    /// <summary>Reads every field now, for fields used once the lock their item is read under is gone.</summary>
    /// <returns>These fields.</returns>
    internal PlaceholderFields ReadNow()
    {
        foreach (var field in _readable)
        {
            _ = Value(field);
        }

        return this;
    }

    // A field whose whole value is a reference fills in its source's value, only where the source's type gives it as stored and it holds
    // no placeholder of the source's own; otherwise it fills in nothing, so its text never stands in for a value.
    private string? Read(string field)
    {
        if (!_readable.Contains(field))
        {
            return null;
        }

        var stored = _stored(field);

        if (!FieldReferences.IsReference(stored))
        {
            return _given.Contains(field) ? stored : null;
        }

        if (_references?.GetValueOrDefault(field) is { Source: not null } followed
            && FieldRelease.Reaches(followed.Type)
            && FieldTypes.Of(followed.Type).Release == ReleaseForm.Value
            && !KeePassPlaceholders.Holds(followed.Value))
        {
            _plain.Remove(field);
            return followed.Value;
        }

        return null;
    }
}
