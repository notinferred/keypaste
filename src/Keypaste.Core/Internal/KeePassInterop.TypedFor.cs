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

    // The same, for each field whose value an agent supplied and the person saved: that agent and the day, never the value (T-79).
    private const string _suppliedBy = "keypaste.supplied-by";

    private const int _checkSaltBytes = 16;
    private const int _checkBytes = 16;

    /// <summary>Records on an entry that the person typed this field's value at this agent's request, bound to the value now held so a later change ends it.</summary>
    /// <exception cref="VaultException">No entry, or more than one, answers to that name, or it holds no such field.</exception>
    internal void MarkTypedFor(EntryName name, string field, TypedMark mark) => MarkField(name, field, mark, _typedFor);

    /// <summary>The agent the person typed this field's value for, or null when no mark names it or the value has changed since.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal TypedMark? TypedFor(EntryName name, string field) => MarkedFor(name, field, _typedFor);

    /// <summary>Records on an entry that an agent supplied this field's value and the person saved it, bound to the value now held so a later change ends it.</summary>
    /// <exception cref="VaultException">No entry, or more than one, answers to that name, or it holds no such field.</exception>
    internal void MarkSuppliedBy(EntryName name, string field, TypedMark mark) => MarkField(name, field, mark, _suppliedBy);

    /// <summary>The agent that supplied this field's value, or null when none did or the value has changed since.</summary>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    internal TypedMark? SuppliedBy(EntryName name, string field) => MarkedFor(name, field, _suppliedBy);

    /// <summary>Each field of an entry whose value an agent supplied, while it is still that value; a mark whose value changed is left out.</summary>
    internal IReadOnlyList<FieldOrigin> SuppliedOrigins(EntryName name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            return [];
        }

        return [.. ReadFieldMarks(found.Entry, _suppliedBy)
            .Where(held => Holds(found.Entry, held.Key, held.Value.Check))
            .OrderBy(held => held.Key, StringComparer.Ordinal)
            .Select(held => new FieldOrigin(held.Key, FieldOrigin.Supplied, held.Value.Mark.Agent.Length > 0 ? held.Value.Mark.Agent : held.Value.Mark.Client, held.Value.Mark.On))];
    }

    private void MarkField(EntryName name, string field, TypedMark mark, string dataKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Locate(name) is not { } found)
        {
            throw new VaultException($"'{name.Title}' is not in this vault.");
        }

        var key = TypedKey(field);
        var check = CheckUnder(found.Entry, key, RandomNumberGenerator.GetBytes(_checkSaltBytes)) ?? throw new VaultException($"'{name.Title}' holds no {field}.");
        var marks = ReadFieldMarks(found.Entry, dataKey);
        marks[key] = (mark, check);
        found.Entry.CustomData.Set(dataKey, WriteFieldMarks(marks));
    }

    /// <summary>Which of these fields, by their KeePass names, still hold the value their mark was made for.</summary>
    private static List<string> HoldingMarks(PwEntry entry, IReadOnlyList<string> names, string dataKey) =>
        [.. ReadFieldMarks(entry, dataKey).Where(held => names.Contains(held.Key, StringComparer.Ordinal) && Holds(entry, held.Key, held.Value.Check)).Select(held => held.Key)];

    /// <summary>Binds these fields' marks, which held, to the values they hold now, each under its own salt, so two copies of a vault that renew one mark write the same.</summary>
    private static void RenewMarks(PwEntry entry, List<string> names, string dataKey)
    {
        if (names.Count == 0)
        {
            return;
        }

        var marks = ReadFieldMarks(entry, dataKey);

        foreach (var name in names)
        {
            var (mark, check) = marks[name];
            marks[name] = (mark, CheckUnder(entry, name, Convert.FromBase64String(check.Split('.')[0]))!);
        }

        entry.CustomData.Set(dataKey, WriteFieldMarks(marks));
    }

    // A mark's check as it is stored, its salt first; null for a field with no value.
    private static string? CheckUnder(PwEntry entry, string key, byte[] salt) =>
        Check(entry, key, salt) is { } check ? $"{Convert.ToBase64String(salt)}.{check}" : null;

    private TypedMark? MarkedFor(EntryName name, string field, string dataKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Locate(name) is { } found && ReadFieldMarks(found.Entry, dataKey).TryGetValue(TypedKey(field), out var held) && Holds(found.Entry, TypedKey(field), held.Check)
            ? held.Mark
            : null;
    }

    // Whether the field still holds the value a mark's check was taken of.
    private static bool Holds(PwEntry entry, string key, string check)
    {
        var parts = check.Split('.');

        try
        {
            return parts.Length == 2 && Check(entry, key, Convert.FromBase64String(parts[0])) is { } now
                && CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(now), Convert.FromBase64String(parts[1]));
        }
        catch (FormatException)
        {
            return false;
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

    private static Dictionary<string, (TypedMark Mark, string Check)> ReadFieldMarks(PwEntry entry, string dataKey)
    {
        Dictionary<string, (TypedMark, string)> marks = new(StringComparer.Ordinal);

        if (entry.CustomData.Get(dataKey) is not { Length: > 0 } text)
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

    private static string WriteFieldMarks(Dictionary<string, (TypedMark Mark, string Check)> marks)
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
