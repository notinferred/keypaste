extern alias KeePass;

using System.Buffers;
using System.Text.Json;
using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An entry's custom data listing its custom fields in order with their types, as [{"name":"Region","type":"text","fingerprint":"…","guessed":true}], which KeePassXC keeps and ignores.
    private const string _fieldLayout = "keypaste.fields";

    /// <summary>
    /// One field as the stored layout names it, read as written. <c>Guessed</c> is true for a guess, false for a type shown in the clear that
    /// the person picked, and null for any other and for one keypaste 1.0.2 wrote, which drops the word.
    /// </summary>
    private readonly record struct StoredField(string Name, string? Type, string? Fingerprint, bool? Guessed)
    {
        /// <summary>Whether <see cref="Type"/> is a type a later keypaste wrote as something other than a text, kept as its JSON, which names no type here.</summary>
        internal bool IsTypeJson { get; init; }

        /// <summary>The parts of its record a later keypaste added (<see cref="LaterParts"/>).</summary>
        internal string? Later { get; init; }
    }

    /// <summary>One field's place in a layout: its name, the type it keeps or null, and whether that type is a guess.</summary>
    private readonly record struct LayoutField(string Name, FieldType? Type, bool Guessed);

    /// <summary>An entry's or a revision's custom fields by name, flag and stored type: those its stored layout names first, in that order, then the rest in ordinal order of name.</summary>
    private static List<EntryField> FieldsOf(PwEntry entry)
    {
        List<LayoutField> stored = StoredLayout(entry);
        HashSet<string> named = new(stored.Select(field => field.Name), StringComparer.Ordinal);
        HiddenNotes hidden = HiddenNotesOf(entry);

        return
        [
            .. stored.Select(field => FieldOf(entry, field, hidden)),
            .. entry.Strings
                .Select(field => field.Key)
                .Where(key => !PwDefs.IsStandardField(key) && !named.Contains(key))
                .Order(StringComparer.Ordinal)
                .Select(key => FieldOf(entry, new LayoutField(key, null, false), hidden)),
        ];
    }

    /// <summary>One custom field with everything <see cref="FieldDisplay.StartsHidden"/> reads of it, so the item's page and search are given the same; <see cref="NotesFieldOf"/> is the item's own notes.</summary>
    private static EntryField FieldOf(PwEntry entry, LayoutField field, HiddenNotes hidden) =>
        new(field.Name, entry.Strings.Get(field.Name)!.IsProtected, !FieldNameRules.IsWritable(field.Name, out _)) { Type = field.Type, IsTypeGuessed = field.Guessed, IsMarkedHidden = hidden.Hides(field.Name), IsHideKeptByNewer = hidden.Unread is not null };

    /// <summary>
    /// The stored layout's fields the entry holds, each once, in stored order. A type shown in the clear holds only while the
    /// field keeps the value keypaste typed, since another program may since have put a secret there; a Reference holds only while
    /// the value is still a whole reference, and otherwise the value is guessed again, safe-first; any other type holds
    /// whatever the value becomes. A token keypaste does not know counts as a guessed Secret; anything malformed is skipped.
    /// </summary>
    private static List<LayoutField> StoredLayout(PwEntry entry) =>
    [
        .. (ReadStored(entry) ?? [])
            .Where(field => IsHeld(entry, field.Name))
            .Select(field => field.Type is { } token && FieldTypes.Read(token) is var (type, unknown)
                && (!FieldTypes.Of(type).IsFingerprinted || string.Equals(field.Fingerprint, FingerprintOf(entry, field.Name), StringComparison.Ordinal))
                    ? type == FieldType.Reference ? Referring(entry, field.Name, unknown || field.Guessed == true) : new LayoutField(field.Name, type, unknown || field.Guessed == true)
                    : new LayoutField(field.Name, null, false)),
    ];

    /// <summary>A field stored as a Reference: still one while its whole value is a reference, otherwise its value guessed again, safe-first.</summary>
    private static LayoutField Referring(PwEntry entry, string name, bool guessed)
    {
        var held = entry.Strings.Get(name)!;
        var value = Uncached(held);

        return FieldReferences.IsReference(value)
            ? new LayoutField(name, FieldType.Reference, guessed)
            : new LayoutField(name, FieldTypeGuesser.Guess(name, value, held.IsProtected), true);
    }

    /// <summary>The stored layout's fields as written, each name once, or null when there is none or it is not a list.</summary>
    private static List<StoredField>? ReadStored(PwEntry entry)
    {
        if (entry.CustomData.Get(_fieldLayout) is not { } stored)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(stored);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            HashSet<string> seen = new(StringComparer.Ordinal);
            List<StoredField> fields = [];

            foreach (JsonElement field in document.RootElement.EnumerateArray())
            {
                if (field.ValueKind == JsonValueKind.Object && Text(field, "name") is { } name && seen.Add(name))
                {
                    var isTypeJson = field.TryGetProperty("type", out JsonElement type) && type.ValueKind != JsonValueKind.String;
                    fields.Add(new StoredField(name, isTypeJson ? type.GetRawText() : Text(field, "type"), Text(field, "fingerprint"), Flag(field, "guessed"))
                    {
                        IsTypeJson = isTypeJson,
                        Later = LaterParts.Of(field, "name", "type", "fingerprint", "guessed"),
                    });
                }
            }

            return fields;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A name that is no text, such as half a character, is the InvalidOperationException.
            return null;
        }

        static string? Text(JsonElement field, string property) =>
            field.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static bool? Flag(JsonElement field, string property) =>
            field.TryGetProperty(property, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.ValueKind == JsonValueKind.True : null;
    }

    private static bool IsHeld(PwEntry entry, string name) => !PwDefs.IsStandardField(name) && entry.Strings.Exists(name);

    /// <summary>
    /// Stores the layout of the entry's custom fields, those it holds, each once, with a fingerprint of each value typed as one
    /// shown in the clear as it is now; with no type and the fields in ordinal order there is nothing to keep, so the entry
    /// keeps no layout. A type this version doesn't know, which the layout gives as the guessed Secret it reads as, stays as written, and
    /// so do the parts of a field's record it doesn't know, until the person picks a type.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="layout">Its fields' order and types.</param>
    /// <param name="recordOf">A field's record before the change, by the name it has now; null reads the entry's own of that name.</param>
    private static void StoreLayout(PwEntry entry, IEnumerable<LayoutField> layout, Func<string, StoredField?>? recordOf = null)
    {
        List<StoredField> before = ReadStored(entry) ?? [];
        recordOf ??= name => RecordOf(before, name);
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<LayoutField> held = [.. layout.Where(field => IsHeld(entry, field.Name) && seen.Add(field.Name))];
        held.AddRange(entry.Strings
            .Select(field => field.Key)
            .Where(key => !PwDefs.IsStandardField(key) && !seen.Contains(key))
            .Order(StringComparer.Ordinal)
            .Select(key => new LayoutField(key, null, false)));

        List<StoredField> records = held.ConvertAll(field => RecordFor(entry, field, recordOf(field.Name)));

        if (records.TrueForAll(field => field is { Type: null, Later: null }) && held.Select(field => field.Name).SequenceEqual(held.Select(field => field.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            entry.CustomData.Remove(_fieldLayout);
            return;
        }

        WriteStored(entry, records);
    }

    /// <summary>What to store for a field given this type, <paramref name="before"/> being its record until now.</summary>
    private static StoredField RecordFor(PwEntry entry, LayoutField field, StoredField? before)
    {
        if (before is { } unknown && IsUnknownType(unknown) && field is { Type: FieldType.Secret, Guessed: true })
        {
            return unknown with { Name = field.Name };
        }

        StoredField record = field.Type is { } type
            ? new StoredField(field.Name, FieldTypes.Token(type), FieldTypes.Of(type).IsFingerprinted ? FingerprintOf(entry, field.Name) : null, field.Guessed ? true : FieldTypes.Of(type).IsFingerprinted ? false : null)
            : new StoredField(field.Name, null, null, null);
        var isPicked = before?.Type is not null && record.Type is not null && !field.Guessed && (before.Value.Type != record.Type || before.Value.Guessed == true);

        return isPicked ? record : record with { Later = before?.Later };
    }

    private static StoredField? RecordOf(List<StoredField>? fields, string name) =>
        fields?.FindIndex(field => string.Equals(field.Name, name, StringComparison.Ordinal)) is { } at and >= 0 ? fields[at] : null;

    /// <summary>Whether a later keypaste gave the field a type this version doesn't know, which counts as a guessed Secret here.</summary>
    private static bool IsUnknownType(StoredField field) => field.Type is { } token && !FieldTypes.TryParse(token, out _);

    /// <summary>
    /// Whether a type this version doesn't know stays where a value written would have this one: unless it is given out less than the Secret
    /// the unknown one counts as, such as a private key's, which a rule for secrets would else give out.
    /// </summary>
    private static bool StaysUnder(StoredField? record, FieldType given) => record is { } stored && IsUnknownType(stored) && !IsStricterThanSecret(given);

    private static bool IsStricterThanSecret(FieldType type) => FieldTypes.Strictness(type) > FieldTypes.Strictness(FieldType.Secret);

    /// <summary>
    /// The one rule for which type goes with a value when a merge, an undo or a restore brings the two together: a type given elsewhere takes
    /// the place of the value's own unless it is looser, and a looser one only where a person picked it for this very value.
    /// </summary>
    /// <param name="given">The type given elsewhere. One this version doesn't know is no pick, as nothing tells how it was given.</param>
    /// <param name="own">The type the value had where it comes from, or null for none.</param>
    /// <param name="isForThisValue">Whether the field held the same value when the other type was given.</param>
    /// <param name="holder">The entry or version that holds the value under the field's name.</param>
    private static bool TakesThePlaceOf(StoredField given, StoredField? own, bool isForThisValue, PwEntry holder) =>
        !IsStricter(own, given, holder) || (isForThisValue && given.Guessed != true && !IsUnknownType(given) && ReadAs(given, holder) is { Guessed: false });

    /// <summary>Whether one type is stricter than the other for the value an entry holds.</summary>
    private static bool IsStricter(StoredField? one, StoredField? other, PwEntry holder) =>
        one is { Type: not null } first && FieldTypes.Strictness(ReadAs(first, holder).Type!.Value) > (other is { Type: not null } second ? FieldTypes.Strictness(ReadAs(second, holder).Type!.Value) : -1);

    /// <summary>What a stored type is for the value an entry holds: for a Reference whose value is none, what that value reads as.</summary>
    private static LayoutField ReadAs(StoredField field, PwEntry holder)
    {
        var (type, unknown) = FieldTypes.Read(field.Type!);
        return type == FieldType.Reference && holder.Strings.Exists(field.Name) ? Referring(holder, field.Name, field.Guessed == true) : new LayoutField(field.Name, type, unknown || field.Guessed == true);
    }

    /// <summary>Drops the fields the entry no longer holds from its stored layout, keeping every other one as written, so a fingerprint is never refreshed here.</summary>
    private static void PruneLayout(PwEntry entry)
    {
        if (ReadStored(entry) is not { } stored || stored.TrueForAll(field => IsHeld(entry, field.Name)))
        {
            return;
        }

        List<StoredField> kept = stored.FindAll(field => IsHeld(entry, field.Name));

        if (kept.Count == 0)
        {
            entry.CustomData.Remove(_fieldLayout);
            return;
        }

        WriteStored(entry, kept);
    }

    /// <summary>Which of these fields still hold the value their stored fingerprint was taken of.</summary>
    private static List<string> MatchingFingerprints(PwEntry entry, IReadOnlyList<string> names) =>
    [
        .. (ReadStored(entry) ?? [])
            .Where(field => names.Contains(field.Name, StringComparer.Ordinal) && IsHeld(entry, field.Name) && string.Equals(field.Fingerprint, FingerprintOf(entry, field.Name), StringComparison.Ordinal))
            .Select(field => field.Name),
    ];

    /// <summary>Takes these fields' fingerprints again of the values they hold now, keeping the rest of the stored layout as written.</summary>
    private static void RenewFingerprints(PwEntry entry, List<string> names)
    {
        if (names.Count > 0)
        {
            WriteStored(entry, ReadStored(entry)!.Select(field => names.Contains(field.Name) ? field with { Fingerprint = FingerprintOf(entry, field.Name) } : field));
        }
    }

    private static void WriteStored(PwEntry entry, IEnumerable<StoredField> fields)
    {
        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();

            foreach (StoredField field in fields)
            {
                writer.WriteStartObject();
                writer.WriteString("name", field.Name);

                if (field.IsTypeJson)
                {
                    writer.WritePropertyName("type");
                    writer.WriteRawValue(field.Type!);
                }
                else if (field.Type is not null)
                {
                    writer.WriteString("type", field.Type);
                }

                if (field.Fingerprint is not null)
                {
                    writer.WriteString("fingerprint", field.Fingerprint);
                }

                if (field.Guessed is { } guessed)
                {
                    writer.WriteBoolean("guessed", guessed);
                }

                LaterParts.Write(writer, field.Later);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        entry.CustomData.Set(_fieldLayout, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    // Sixteen bytes tell a changed value apart; only a value typed as one shown in the clear, which the app shows anyway, is fingerprinted, inside the encrypted file.
    private static string FingerprintOf(PwEntry entry, string name)
    {
        byte[] value = entry.Strings.Get(name)!.ReadUtf8();
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];

        try
        {
            SHA256.HashData(value, hash);
            return Convert.ToBase64String(hash[..16]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(value);
        }
    }

    /// <summary>The layout an edit leaves: renames keep their place and type unless the edit names one, removals leave, new fields go last, then the edit's order.</summary>
    /// <remarks>An entry with no stored layout and an edit giving no order stays in ordinal order of name.</remarks>
    private static List<LayoutField> LayoutAfter(PwEntry entry, IReadOnlyList<EntryField> before, ItemEdit edit)
    {
        List<LayoutField> after = [];

        foreach (EntryField field in before)
        {
            if (edit.Fields.FirstOrDefault(change => string.Equals(change.From, field.Name, StringComparison.Ordinal)) is not { } change)
            {
                after.Add(LayoutOf(field));
            }
            else if (change.To is { } to)
            {
                after.Add(change.Type is { } type ? new LayoutField(to, type, change.TypeGuessed) : LayoutOf(field) with { Name = to });
            }
        }

        after.AddRange(edit.Fields
            .Where(change => change.From is null && change.To is not null)
            .Select(change => new LayoutField(change.To!, change.Type, change.Type is not null && change.TypeGuessed)));

        if (edit.Order is null && StoredLayout(entry).Count == 0)
        {
            return [.. after.OrderBy(field => field.Name, StringComparer.Ordinal)];
        }

        if (edit.Order is null)
        {
            return after;
        }

        List<LayoutField> ordered = [];

        foreach (string? name in edit.Order)
        {
            int index = after.FindIndex(field => string.Equals(field.Name, name, StringComparison.Ordinal));

            if (index >= 0)
            {
                ordered.Add(after[index]);
                after.RemoveAt(index);
            }
        }

        return [.. ordered, .. after];
    }

    /// <summary>Each field's record before an edit, by the name the edit leaves it; none for a new field, whatever name it takes.</summary>
    private static Func<string, StoredField?> RecordsBefore(PwEntry entry, ItemEdit edit)
    {
        List<StoredField> stored = ReadStored(entry) ?? [];
        return name => (edit.Fields.FirstOrDefault(change => string.Equals(change.To, name, StringComparison.Ordinal)) is { } change ? change.From : name) is { } from ? RecordOf(stored, from) : null;
    }

    private static bool SameLayout(IReadOnlyList<EntryField> before, List<LayoutField> after) =>
        before.Select(LayoutOf).SequenceEqual(after);

    private static LayoutField LayoutOf(EntryField field) => new(field.Name, field.Type, field.IsTypeGuessed);

    private static LayoutField LayoutOf(FieldWrite write) => new(write.Name, write.Type, write.Type is not null && write.TypeGuessed);
}
