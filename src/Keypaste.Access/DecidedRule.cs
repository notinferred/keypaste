namespace Keypaste.Access;

/// <summary>What decided a request.</summary>
public enum RuleLevel
{
    /// <summary>A default, or nothing the person set.</summary>
    Default = 0,

    /// <summary>A sentence the person set, <see cref="DecidedRule.Said"/>.</summary>
    Rule = 1,
}

/// <summary>How a request is decided, by what, and what a release of it carries.</summary>
/// <param name="Rule">Ask, Allow or Block.</param>
/// <param name="Level">Which answer set it.</param>
/// <param name="Target">What the deciding rule names: the field's type, or a one-time code's setup key.</param>
/// <param name="Release">What a release carries, whatever the answer.</param>
public readonly record struct DecidedRule(AccessRule Rule, RuleLevel Level, RuledType Target, ReleaseForm Release)
{
    /// <summary>The sentence that decided it, a default's included, or null when none did.</summary>
    public AccessStatement? Said { get; init; }

    /// <summary>Whether the agent can't find what it asks for, which it is told as if nothing were there.</summary>
    public bool IsOutOfSight { get; init; }

    /// <summary>Whether it is refused, or for a command asked about, since values may not be read into the conversation.</summary>
    public bool IsReadingOff { get; init; }

    /// <summary>The field that what was asked for fills in, where that decided it.</summary>
    internal RequestSubject? FilledIn { get; init; }

    /// <summary>What within the item was asked for, which tells a sentence about it from one about what it was called before.</summary>
    internal RequestSubject? Asked { get; init; }

    /// <summary>Whether this computer recorded a type that is stricter, or gives less, than the type the vault now stores, or the rules a person set can't be followed.</summary>
    public bool Unconfirmed { get; init; }

    /// <summary>The field's type as the request was decided for it, before any confirmed type, so a read can tell it changed since.</summary>
    public FieldType Type { get; init; } = Target.Type;

    /// <summary>The field's type and what a release gives, as a prompt and a log line name them, such as <c>one-time code: current code only</c>.</summary>
    public string Named => $"{Target.One}: {FieldTypes.Gives(Release)}";

    internal static int Strictness(AccessRule rule) => rule switch
    {
        AccessRule.Allow => 0,
        AccessRule.Ask => 1,
        _ => 2,
    };
}
