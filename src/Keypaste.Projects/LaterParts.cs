using System.Buffers;
using System.Text.Json;

namespace Keypaste.Projects;

/// <summary>
/// Members of a JSON object this version doesn't know, as a later keypaste may add: never read for what they mean, only kept as they were
/// written and written back beside the known ones. They are one JSON object with its members in order of name, or null for none.
/// </summary>
internal static class LaterParts
{
    /// <summary>The most characters kept of one object's unknown members, and of an item's after a merge, since anyone who can edit the file can add some; one that doesn't fit is left out.</summary>
    internal const int MaxLength = 64 * 1024;

    /// <summary>An object's members but the known ones.</summary>
    /// <param name="element">The object.</param>
    /// <param name="known">The names of the members this version reads.</param>
    internal static string? Of(JsonElement element, params ReadOnlySpan<string> known)
    {
        SortedDictionary<string, string> parts = new(StringComparer.Ordinal);

        foreach (var member in element.EnumerateObject())
        {
            if (NameOf(member) is { } name && !known.Contains(name))
            {
                parts[name] = member.Value.GetRawText();
            }
        }

        var left = MaxLength;

        foreach (var (name, value) in parts.ToList())
        {
            if (SizeOf(name, value) <= left)
            {
                left -= SizeOf(name, value);
            }
            else
            {
                parts.Remove(name);
            }
        }

        return TextOf(parts);
    }

    /// <summary>What a member counts of <see cref="MaxLength"/>, 0 for none.</summary>
    internal static int SizeOf(string name, string? value) => value is null ? 0 : name.Length + value.Length;

    /// <summary>A member's name, or null for one that is no text, such as half a character, which no program writes on purpose.</summary>
    internal static string? NameOf(JsonProperty member)
    {
        try
        {
            return member.Name;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Writes the members into the object a writer is in.</summary>
    internal static void Write(Utf8JsonWriter writer, string? later)
    {
        foreach (var (name, value) in Read(later))
        {
            writer.WritePropertyName(name);
            writer.WriteRawValue(value);
        }
    }

    /// <summary>The members less one that a known one takes the place of.</summary>
    internal static string? Without(string? later, string name)
    {
        var parts = Read(later);
        return parts.Remove(name) ? TextOf(parts) : later;
    }

    /// <summary>The members of either of two objects that become one, the first's where both have one.</summary>
    internal static string? Joined(string? one, string? other)
    {
        var parts = Read(other);

        foreach (var (name, value) in Read(one))
        {
            parts[name] = value;
        }

        return TextOf(parts);
    }

    /// <summary>The members by name, each as its JSON.</summary>
    internal static SortedDictionary<string, string> Read(string? later)
    {
        SortedDictionary<string, string> parts = new(StringComparer.Ordinal);

        if (later is not null)
        {
            using var document = JsonDocument.Parse(later);

            foreach (var member in document.RootElement.EnumerateObject())
            {
                parts[member.Name] = member.Value.GetRawText();
            }
        }

        return parts;
    }

    /// <summary>The members as one JSON object, or null for none.</summary>
    internal static string? TextOf(IReadOnlyCollection<KeyValuePair<string, string>> parts)
    {
        if (parts.Count == 0)
        {
            return null;
        }

        ArrayBufferWriter<byte> buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();

            foreach (var (name, value) in parts)
            {
                writer.WritePropertyName(name);
                writer.WriteRawValue(value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
