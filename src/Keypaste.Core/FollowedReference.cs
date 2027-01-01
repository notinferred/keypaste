namespace Keypaste.Core;

/// <summary>The field a reference leads to, as a request for it names it; never its value.</summary>
/// <param name="Item">The source item, with its UUID.</param>
/// <param name="Field">The source field as a request names it.</param>
/// <param name="Shown">How a prompt and a log line name it, such as <c>work/Stripe › password</c>.</param>
public sealed record ReferenceSource(EntryName Item, string Field, string Shown)
{
    /// <summary>The fields between the one asked for and this one, each itself a reference.</summary>
    internal IReadOnlyList<ReferenceStep> Through { get; init; } = [];
}

/// <summary>Why a reference leads nowhere, which a front end says in its own words.</summary>
public enum ReferenceProblem
{
    /// <summary>It reached a source.</summary>
    None = 0,

    /// <summary>It is a kind of reference keypaste does not follow.</summary>
    NotFollowed = 1,

    /// <summary>The vault no longer has the item it names.</summary>
    ItemGone = 2,

    /// <summary>The item it names doesn't have the field.</summary>
    FieldGone = 3,

    /// <summary>It leads back to itself.</summary>
    Loop = 4,

    /// <summary>It passes through more references than keypaste follows.</summary>
    TooLong = 5,
}

/// <summary>One field a reference was followed through.</summary>
/// <param name="Item">Its item's UUID as hex.</param>
/// <param name="Field">The field as a request names it.</param>
internal readonly record struct ReferenceStep(string Item, string Field);

/// <summary>Where a field whose whole value is a reference led: the field it gives the value of, or why it leads nowhere keypaste releases.</summary>
/// <remarks><see cref="ToString"/> never shows a value.</remarks>
public sealed class FollowedReference
{
    private FollowedReference(EntryName? source, string field, string? refusal, HeldValue held, FieldType type, PlaceholderFields? fields, IReadOnlyList<ReferenceStep> steps)
    {
        Source = source;
        Field = field;
        Refusal = refusal;
        Held = held;
        Type = type;
        Fields = fields;
        Steps = steps;
    }

    /// <summary>The same with its source's field as another type, for a caller that gives what its own type would not.</summary>
    internal FollowedReference As(FieldType type) => new(Source, Field, Refusal, Held, type, Fields, Steps);

    /// <summary>The item the chain of references ends at, with its UUID; null when <see cref="Refusal"/> says why it ends nowhere.</summary>
    public EntryName? Source { get; }

    /// <summary>The source's field as a request names it: <c>title</c>, <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's name; empty with a refusal.</summary>
    public string Field { get; }

    /// <summary>Why it gives nothing, completing a sentence about the referring field, such as <c>is a reference to an item the vault no longer has</c>; null when it reached a source.</summary>
    public string? Refusal { get; }

    /// <summary>The kind of <see cref="Refusal"/>.</summary>
    public ReferenceProblem Problem { get; private init; }

    /// <summary>The item and field the chain ends short of, for <see cref="ReferenceProblem.ItemGone"/> and <see cref="ReferenceProblem.FieldGone"/>; null otherwise.</summary>
    public ReferenceTarget? Missing { get; private init; }

    /// <summary>The item that doesn't have the field, for <see cref="ReferenceProblem.FieldGone"/>; null otherwise.</summary>
    public EntryName? Lacking { get; private init; }

    /// <summary>The source's value as stored, never itself a reference; empty with a refusal.</summary>
    internal HeldValue Held { get; }

    /// <summary><see cref="Held"/> as text, for where it is given.</summary>
    internal string Value => Held.Text();

    /// <summary>The type that decides the source's field: its name, its item's kind, its protection and the type it keeps (<see cref="FieldTypes.OfRequest"/>), never looser than this computer recorded.</summary>
    public FieldType Type { get; }

    /// <summary>The source item's fields its own placeholders fill in from; null with a refusal.</summary>
    internal PlaceholderFields? Fields { get; }

    /// <summary>The source as a request for it names it, or null with a refusal.</summary>
    public ReferenceSource? Reached => Source is { } source ? new ReferenceSource(source, Field, Shown) { Through = [.. Steps.SkipLast(1)] } : null;

    /// <summary>Each field after the first whose value it read on its way, the source's or the last before a refusal among them: a change to any of them changes where it leads or what it gives.</summary>
    internal IReadOnlyList<ReferenceStep> Steps { get; }

    /// <summary>How a prompt and a log line name the source, such as <c>work/Stripe › password</c>.</summary>
    public string Shown => Source is { } source ? $"{EntryName.Shown(source)} › {EntryNameSanitizer.Sanitize(Field).Text}" : string.Empty;

    internal static FollowedReference To(EntryName source, string field, HeldValue value, FieldType type, PlaceholderFields fields, IReadOnlyList<ReferenceStep> steps) =>
        new(source, field, null, value, type, fields, steps);

    internal static FollowedReference Refused(ReferenceProblem problem, string refusal, IReadOnlyList<ReferenceStep> steps, ReferenceTarget? missing = null, EntryName? lacking = null) =>
        new(null, string.Empty, refusal, HeldValue.Empty, FieldType.Secret, null, steps) { Problem = problem, Missing = missing, Lacking = lacking };

    /// <summary>The source, or the refusal.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => Refusal ?? Shown;
}
