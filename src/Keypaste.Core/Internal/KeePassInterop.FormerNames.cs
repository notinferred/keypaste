extern alias KeePass;

using System.Buffers;
using System.Text.Json;
using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An entry's custom data naming, for each custom field renamed in keypaste, the names it had, the latest first: {"API_KEY":["TOKEN"]}. An entry with none keeps nothing.
    private const string _formerNames = "keypaste.former-names";

    /// <summary>The names each custom field the entry holds had before, or none when what it keeps is not that.</summary>
    private static Dictionary<string, List<string>> FormerNamesOf(PwEntry entry)
    {
        if (entry.CustomData.Get(_formerNames) is not { } stored)
        {
            return new(StringComparer.Ordinal);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);
            Dictionary<string, List<string>> names = new(StringComparer.Ordinal);

            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in document.RootElement.EnumerateObject().Where(field => field.Value.ValueKind == JsonValueKind.Array && IsHeld(entry, field.Name)))
                {
                    names[field.Name] = [.. field.Value.EnumerateArray().Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!)];
                }
            }

            return names;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A name that is no text, such as half a character, is the InvalidOperationException.
            return new(StringComparer.Ordinal);
        }
    }

    /// <summary>Keeps the names renamed fields had, once the entry holds them under their new ones.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="before">The names kept before the renames.</param>
    /// <param name="renames">The renames, all made at once, so two fields can trade names.</param>
    private static void KeepFormerNames(PwEntry entry, Dictionary<string, List<string>> before, IReadOnlyList<(string From, string To)> renames)
    {
        Dictionary<string, List<string>> after = new(before, StringComparer.Ordinal);

        foreach (var (from, _) in renames)
        {
            after.Remove(from);
        }

        foreach (var (from, to) in renames)
        {
            after[to] = [.. before.GetValueOrDefault(from, []).Prepend(from).Where(name => !string.Equals(name, to, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
        }

        WriteFormerNames(entry, after);
    }

    /// <summary>The names either of two copies' fields had.</summary>
    private static Dictionary<string, List<string>> MergedFormerNames(PwEntry mine, PwEntry theirs) =>
        FormerNamesOf(mine).Concat(FormerNamesOf(theirs))
            .GroupBy(field => field.Key, field => field.Value, StringComparer.Ordinal)
            .ToDictionary(same => same.Key, same => same.SelectMany(names => names).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

    /// <summary>Drops the names of each field the entry no longer holds, so a later one called the same starts with none.</summary>
    private static void PruneFormerNames(PwEntry entry)
    {
        if (entry.CustomData.Exists(_formerNames))
        {
            WriteFormerNames(entry, FormerNamesOf(entry));
        }
    }

    private static void WriteFormerNames(PwEntry entry, Dictionary<string, List<string>> names)
    {
        List<KeyValuePair<string, List<string>>> held = [.. names.Where(field => field.Value.Count > 0 && IsHeld(entry, field.Key)).OrderBy(field => field.Key, StringComparer.Ordinal)];

        if (held.Count == 0)
        {
            entry.CustomData.Remove(_formerNames);
            return;
        }

        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();

            foreach (var (field, former) in held)
            {
                writer.WriteStartArray(field);
                former.ForEach(writer.WriteStringValue);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        entry.CustomData.Set(_formerNames, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
