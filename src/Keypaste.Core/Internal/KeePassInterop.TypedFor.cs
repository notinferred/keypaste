extern alias KeePass;

using System.Buffers;
using System.Globalization;
using System.Text.Json;
using KeePass::KeePassLib;
using KeePass::KeePassLib.Utility;
using Keypaste.Core.Approval;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    // An entry's custom data naming, for each field the person typed at an agent's request, that agent and the day, never the value (T-77).
    private const string _typedFor = "keypaste.typed-for";

    private const int _checkSaltBytes = 16;
    private const int _checkBytes = 16;

    /// <summary>Records on an entry that the person typed this field's value at this agent's request, bound to the value now held so a later change ends it.</summary>
    /// <exception cref="VaultException">No entry, or more than one, answers to that name, or it holds no such field.</exception>
    internal void MarkTypedFor(EntryName name, string field, TypedMark mark)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            throw new VaultException($"'{name.Title}' is not in this vault.");
        }

        var key = TypedKey(field);
        var salt = RandomNumberGenerator.GetBytes(_checkSaltBytes);
        var check = Check(found.Entry, key, salt) ?? throw new VaultException($"'{name.Title}' holds no {field}.");
        var marks = ReadTypedMarks(found.Entry);
        marks[key] = (mark, $"{Convert.ToBase64String(salt)}.{check}");
        found.Entry.CustomData.Set(_typedFor, WriteTypedMarks(marks));
    }

    /// <summary>The agent the person typed this field's value for, or null when no mark names it or the value has changed since.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal TypedMark? TypedFor(EntryName name, string field)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found || !ReadTypedMarks(found.Entry).TryGetValue(TypedKey(field), out var held))
        {
            return null;
        }

        var parts = held.Check.Split('.');

        try
        {
            return parts.Length == 2 && Check(found.Entry, TypedKey(field), Convert.FromBase64String(parts[0])) is { } now
                && CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(now), Convert.FromBase64String(parts[1]))
                ? held.Mark
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // An agent's name for a standard field is the KeePass one's, so a request for "password" and the saved Password are one field.
    private static string TypedKey(string field)
    {
        foreach (var (name, key) in _standardFields)
        {
            if (string.Equals(name, field, StringComparison.Ordinal))
            {
                return key;
            }
        }

        return field;
    }

    // A keyed hash of the value, inside the encrypted vault beside the value itself, which tells only whether it has changed.
    private static string? Check(PwEntry entry, string key, byte[] salt)
    {
        if (entry.Strings.Get(key) is not { IsEmpty: false } value)
        {
            return null;
        }

        var bytes = value.ReadUtf8();

        try
        {
            return Convert.ToBase64String(HMACSHA256.HashData(salt, bytes).AsSpan(0, _checkBytes));
        }
        finally
        {
            MemUtil.ZeroByteArray(bytes);
        }
    }

    private static Dictionary<string, (TypedMark Mark, string Check)> ReadTypedMarks(PwEntry entry)
    {
        Dictionary<string, (TypedMark, string)> marks = new(StringComparer.Ordinal);

        if (entry.CustomData.Get(_typedFor) is not { Length: > 0 } text)
        {
            return marks;
        }

        try
        {
            using var document = JsonDocument.Parse(text);

            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (field.Value.TryGetProperty("agent", out var agent) && agent.ValueKind == JsonValueKind.String
                    && field.Value.TryGetProperty("client", out var client) && client.ValueKind == JsonValueKind.String
                    && field.Value.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.String
                    && DateOnly.TryParseExact(on.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && field.Value.TryGetProperty("check", out var check) && check.ValueKind == JsonValueKind.String)
                {
                    marks[field.Name] = (new TypedMark(agent.GetString()!, client.GetString()!, day), check.GetString()!);
                }
            }
        }
        catch (JsonException)
        {
            // A mark another program damaged names nobody; the fields it named are then decided as any other.
        }

        return marks;
    }

    private static string WriteTypedMarks(Dictionary<string, (TypedMark Mark, string Check)> marks)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var (field, (mark, check)) in marks.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteStartObject(field);
                writer.WriteString("agent", mark.Agent);
                writer.WriteString("client", mark.Client);
                writer.WriteString("on", mark.On.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                writer.WriteString("check", check);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
