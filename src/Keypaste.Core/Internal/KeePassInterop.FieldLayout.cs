extern alias KeePass;

using System.Buffers;
using System.Text.Json;
using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An entry's custom data listing its custom fields in order with their types, as [{"name":"Region","type":"text","fingerprint":"…"}], which KeePassXC keeps and ignores.
    private const string _fieldLayout = "keypaste.fields";

    /// <summary>One field as the stored layout names it, read as written.</summary>
    private readonly record struct StoredField(string Name, string? Type, string? Fingerprint);

    /// <summary>An entry's or a revision's custom fields by name, flag and stored type: those its stored layout names first, in that order, then the rest in ordinal order of name.</summary>
    private static List<EntryField> FieldsOf(PwEntry entry)
    {
        List<(string Name, FieldType? Type)> stored = StoredLayout(entry);
        HashSet<string> named = new(stored.Select(field => field.Name), StringComparer.Ordinal);

        return
        [
            .. stored.Select(field => FieldOf(entry, field.Name, field.Type)),
            .. entry.Strings
                .Select(field => field.Key)
                .Where(key => !PwDefs.IsStandardField(key) && !named.Contains(key))
                .Order(StringComparer.Ordinal)
                .Select(key => FieldOf(entry, key, null)),
        ];
    }

    private static EntryField FieldOf(PwEntry entry, string name, FieldType? type) =>
        new(name, entry.Strings.Get(name)!.IsProtected, !FieldNameRules.IsWritable(name, out _)) { Type = type };

    /// <summary>
    /// The stored layout's fields the entry holds, each once, in stored order. A plain type holds only while the field keeps
    /// the value keypaste typed, since another program may since have put a secret there; anything malformed is skipped.
    /// </summary>
    private static List<(string Name, FieldType? Type)> StoredLayout(PwEntry entry) =>
    [
        .. (ReadStored(entry) ?? [])
            .Where(field => IsHeld(entry, field.Name))
            .Select(field => (field.Name, FieldTypes.TryParse(field.Type, out FieldType type)
                && (FieldTypes.IsSecret(type) || string.Equals(field.Fingerprint, FingerprintOf(entry, field.Name), StringComparison.Ordinal))
                    ? type
                    : (FieldType?)null)),
    ];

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
                    fields.Add(new StoredField(name, Text(field, "type"), Text(field, "fingerprint")));
                }
            }

            return fields;
        }
        catch (JsonException)
        {
            return null;
        }

        static string? Text(JsonElement field, string property) =>
            field.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static bool IsHeld(PwEntry entry, string name) => !PwDefs.IsStandardField(name) && entry.Strings.Exists(name);

    /// <summary>
    /// Stores the layout of the entry's custom fields, those it holds, each once, with a fingerprint of each plain-typed value as
    /// it is now; with no type and the fields in ordinal order there is nothing to keep, so the entry keeps no layout.
    /// </summary>
    private static void StoreLayout(PwEntry entry, IEnumerable<(string Name, FieldType? Type)> layout)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<(string Name, FieldType? Type)> held = [.. layout.Where(field => IsHeld(entry, field.Name) && seen.Add(field.Name))];
        held.AddRange(entry.Strings
            .Select(field => field.Key)
            .Where(key => !PwDefs.IsStandardField(key) && !seen.Contains(key))
            .Order(StringComparer.Ordinal)
            .Select(key => (key, (FieldType?)null)));

        if (held.All(field => field.Type is null) && held.Select(field => field.Name).SequenceEqual(held.Select(field => field.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            entry.CustomData.Remove(_fieldLayout);
            return;
        }

        WriteStored(entry, held.Select(field => field.Type is { } type
            ? new StoredField(field.Name, FieldTypes.Name(type), FieldTypes.IsSecret(type) ? null : FingerprintOf(entry, field.Name))
            : new StoredField(field.Name, null, null)));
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

                if (field.Type is not null)
                {
                    writer.WriteString("type", field.Type);
                }

                if (field.Fingerprint is not null)
                {
                    writer.WriteString("fingerprint", field.Fingerprint);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        entry.CustomData.Set(_fieldLayout, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    // Sixteen bytes tell a changed value apart; only a plain-typed value, which the app shows anyway, is fingerprinted, inside the encrypted file.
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
    private static List<(string Name, FieldType? Type)> LayoutAfter(PwEntry entry, IReadOnlyList<EntryField> before, ItemEdit edit)
    {
        List<(string Name, FieldType? Type)> after = [];

        foreach (EntryField field in before)
        {
            if (edit.Fields.FirstOrDefault(change => string.Equals(change.From, field.Name, StringComparison.Ordinal)) is not { } change)
            {
                after.Add((field.Name, field.Type));
            }
            else if (change.To is { } to)
            {
                after.Add((to, change.Type ?? field.Type));
            }
        }

        after.AddRange(edit.Fields.Where(change => change.From is null && change.To is not null).Select(change => (change.To!, change.Type)));

        if (edit.Order is null && StoredLayout(entry).Count == 0)
        {
            return [.. after.OrderBy(field => field.Name, StringComparer.Ordinal)];
        }

        if (edit.Order is null)
        {
            return after;
        }

        List<(string Name, FieldType? Type)> ordered = [];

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

    private static bool SameLayout(IReadOnlyList<EntryField> before, List<(string Name, FieldType? Type)> after) =>
        before.Select(field => (field.Name, field.Type)).SequenceEqual(after);
}
