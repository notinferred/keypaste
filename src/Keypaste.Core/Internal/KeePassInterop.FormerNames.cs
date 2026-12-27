extern alias KeePass;

using System.Buffers;
using System.Text.Json;
using KeePass::KeePassLib;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An entry's custom data naming, for each custom field renamed in keypaste, the names it had, the latest first: {"API_KEY":["TOKEN"]}. An entry with none keeps nothing.
    private const string _formerNames = "keypaste.former-names";

    /// <summary>The names each custom field the entry holds had before.</summary>
    private static FormerNames FormerNamesOf(PwEntry entry)
    {
        HashSet<string> held = [.. entry.Strings.Select(field => field.Key).Where(field => IsHeld(entry, field))];
        Dictionary<string, List<string>> names = new(StringComparer.Ordinal);

        if (entry.CustomData.Get(_formerNames) is not { } stored)
        {
            return new(names, held, null);
        }

        try
        {
            using var document = JsonDocument.Parse(stored);

            foreach (var field in document.RootElement.EnumerateObject())
            {
                List<string> former = [.. field.Value.EnumerateArray().Select(name => name.GetString() ?? throw new JsonException())];

                if (held.Contains(field.Name))
                {
                    names[field.Name] = former;
                }
            }

            return new(names, held, null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Another kind of JSON, or a name that is no text, such as half a character, is the InvalidOperationException.
            return new(new(StringComparer.Ordinal), held, stored);
        }
    }

    /// <summary>Keeps the names renamed fields had, once the entry holds them under their new ones.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="before">The names kept before the renames.</param>
    /// <param name="renames">The renames, all made at once, so two fields can trade names.</param>
    private static void KeepFormerNames(PwEntry entry, FormerNames before, IReadOnlyList<(string From, string To)> renames)
    {
        Dictionary<string, List<string>> after = new(before.Names, StringComparer.Ordinal);

        foreach (var (from, _) in renames)
        {
            after.Remove(from);
        }

        foreach (var (from, to) in renames)
        {
            after[to] = [.. before.Names.GetValueOrDefault(from, []).Prepend(from).Where(name => !string.Equals(name, to, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
        }

        WriteFormerNames(entry, before with { Names = after });
    }

    /// <summary>Drops the names of each field the entry no longer holds, so a later one called the same starts with none.</summary>
    private static void PruneFormerNames(PwEntry entry)
    {
        if (entry.CustomData.Exists(_formerNames))
        {
            WriteFormerNames(entry, FormerNamesOf(entry));
        }
    }

    private static void WriteFormerNames(PwEntry entry, FormerNames names)
    {
        if (names.Unread is { } unread)
        {
            entry.CustomData.Set(_formerNames, unread);
            return;
        }

        List<KeyValuePair<string, List<string>>> held = [.. names.Names.Where(field => field.Value.Count > 0 && IsHeld(entry, field.Key)).OrderBy(field => field.Key, StringComparer.Ordinal)];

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

    /// <summary>The names an entry's custom fields had before.</summary>
    /// <param name="Names">Each renamed field the entry holds, with the names it had, the latest first.</param>
    /// <param name="Held">Every custom field the entry holds.</param>
    /// <param name="Unread">What is kept in a form this keypaste can't read, which is written back as it is; otherwise null.</param>
    private readonly record struct FormerNames(Dictionary<string, List<string>> Names, HashSet<string> Held, string? Unread)
    {
        /// <summary>
        /// The names kept in either of two states of one entry, for the one that is made of both. A field one state holds under a name the
        /// other renamed is followed back too, so what was said of the new name holds for the old one again.
        /// </summary>
        internal FormerNames With(FormerNames other)
        {
            var joined = new[] { this, other }.SelectMany(state => state.Names)
                .Concat(Undone(this, other)).Concat(Undone(other, this))
                .GroupBy(field => field.Key, field => field.Value, StringComparer.Ordinal)
                .ToDictionary(same => same.Key, same => same.SelectMany(names => names).Where(name => name != same.Key).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
            return new(joined, [.. Held, .. other.Held], Unread ?? other.Unread);
        }

        private static IEnumerable<KeyValuePair<string, List<string>>> Undone(FormerNames renamed, FormerNames state) =>
            from field in renamed.Names
            from former in field.Value
            where state.Held.Contains(former) && !state.Names.GetValueOrDefault(field.Key, []).Contains(former)
            select KeyValuePair.Create(former, field.Value.Prepend(field.Key).ToList());
    }
}
