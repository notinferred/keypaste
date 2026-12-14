namespace Keypaste.Core;

/// <summary>The field a reference leads to, as a request for it names it; never its value.</summary>
/// <param name="Item">The source item, with its UUID.</param>
/// <param name="Field">The source field as a request names it.</param>
/// <param name="Shown">How a prompt and a log line name it, such as <c>work/Stripe › password</c>.</param>
public sealed record ReferenceSource(EntryName Item, string Field, string Shown);

/// <summary>Where a field whose whole value is a reference led: the field it gives the value of, or why it leads nowhere keypaste releases.</summary>
/// <remarks><see cref="ToString"/> never shows a value.</remarks>
public sealed class FollowedReference
{
    private FollowedReference(EntryName? source, string field, string? refusal, string value, FieldType type, PlaceholderFields? fields)
    {
        Source = source;
        Field = field;
        Refusal = refusal;
        Value = value;
        Type = type;
        Fields = fields;
    }

    /// <summary>The item the chain of references ends at, with its UUID; null when <see cref="Refusal"/> says why it ends nowhere.</summary>
    public EntryName? Source { get; }

    /// <summary>The source's field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name; empty with a refusal.</summary>
    public string Field { get; }

    /// <summary>Why it gives nothing, completing a sentence about the referring field, such as <c>is a reference to an item the vault no longer has</c>; null when it reached a source.</summary>
    public string? Refusal { get; }

    /// <summary>The source's value as stored, never itself a reference; empty with a refusal.</summary>
    internal string Value { get; }

    /// <summary>The type that decides the source's field: its name, its item's kind, its protection and the type it keeps (<see cref="FieldTypes.OfRequest"/>), never looser than this computer recorded.</summary>
    public FieldType Type { get; }

    /// <summary>The source item's fields its own placeholders fill in from.</summary>
    internal PlaceholderFields? Fields { get; }

    /// <summary>The source as a request for it names it, or null with a refusal.</summary>
    public ReferenceSource? Reached => Source is { } source ? new ReferenceSource(source, Field, Shown) : null;

    /// <summary>How a prompt and a log line name the source, such as <c>work/Stripe › password</c>.</summary>
    public string Shown => Source is { } source ? $"{EntryName.Shown(source)} › {EntryNameSanitizer.Sanitize(Field).Text}" : string.Empty;

    internal static FollowedReference To(EntryName source, string field, string value, FieldType type, PlaceholderFields fields) =>
        new(source, field, null, value, type, fields);

    internal static FollowedReference Refused(string refusal) => new(null, string.Empty, refusal, string.Empty, FieldType.Secret, null);

    /// <summary>The source, or the refusal.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => Refusal ?? Shown;
}
