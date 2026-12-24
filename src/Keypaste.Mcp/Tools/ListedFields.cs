using System.Text.Json;
using Keypaste.Core;

namespace Keypaste.Mcp.Tools;

/// <summary>One field a listing names to an agent, as <c>{name, type, release}</c>: its sanitized name, its type and what that type lets leave.</summary>
/// <param name="Name">The field's name, sanitized.</param>
/// <param name="Type">The type that decides it.</param>
/// <param name="Altered">Whether sanitizing changed the name.</param>
internal sealed record ListedField(string Name, FieldType Type, bool Altered)
{
    /// <summary>What a request for it gives, whatever a rule says.</summary>
    public ReleaseForm Release => FieldTypes.Of(Type).Release;

    /// <summary>The listed fields of one entry, each name sanitized.</summary>
    /// <param name="entry">The entry as its owner listed it.</param>
    /// <returns>Its fields in listing order.</returns>
    public static IReadOnlyList<ListedField> Of(ListedEntry entry) =>
        [.. entry.Fields.Select(field =>
        {
            var shown = EntryNameSanitizer.Sanitize(field);
            return new ListedField(shown.Text, entry.TypeOf(field), shown.WasAltered);
        })];

    /// <summary>The fields as the text block names them, such as <c>OPENAI_API_KEY (secret), totp (one-time code: current code only)</c>.</summary>
    /// <param name="fields">The fields.</param>
    /// <returns>One line's worth.</returns>
    public static string Text(IReadOnlyList<ListedField> fields) =>
        string.Join(", ", fields.Select(field => field.Release == ReleaseForm.Value
            ? $"{field.Name} ({FieldTypes.Word(field.Type)})"
            : $"{field.Name} ({FieldTypes.Word(field.Type)}: {FieldTypes.Gives(field.Release)})"));

    /// <summary>The names of an entry's fields that hold nothing, each sanitized.</summary>
    /// <param name="entry">The entry as its owner listed it.</param>
    /// <returns>The names in listing order, and whether sanitizing changed one.</returns>
    public static (IReadOnlyList<string> Names, bool Altered) WithoutValue(ListedEntry entry)
    {
        List<SanitizedName> shown = [.. entry.WithoutValue.Select(field => EntryNameSanitizer.Sanitize(field))];

        return ([.. shown.Select(name => name.Text)], shown.Any(name => name.WasAltered));
    }

    /// <summary>Writes the fields as an array of <c>{name, type, release}</c>.</summary>
    /// <param name="writer">Where.</param>
    /// <param name="fields">The fields.</param>
    public static void Write(Utf8JsonWriter writer, IReadOnlyList<ListedField> fields)
    {
        writer.WriteStartArray("fields");

        foreach (var field in fields)
        {
            writer.WriteStartObject();
            writer.WriteString("name", field.Name);
            writer.WriteString("type", FieldTypes.Token(field.Type));
            writer.WriteString("release", FieldTypes.ReleaseToken(field.Release));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
