namespace Keypaste.Core.Audit;

/// <summary>What kind of thing settled a request.</summary>
public enum AuditDeciderKind
{
    /// <summary>A person, who answered this request.</summary>
    Person = 0,

    /// <summary>A rule or a standing answer the person set earlier.</summary>
    Rule = 1,

    /// <summary>keypaste's default, which no rule changed.</summary>
    Default = 2,

    /// <summary>What the asking bridge is set up to show, which settles every listing and search.</summary>
    Exposure = 3,
}

/// <summary>What settled a request, as its line names it.</summary>
/// <param name="By">What kind of thing it was.</param>
/// <param name="Rule">The rule's fixed ID, or null for a rule that has none.</param>
/// <param name="Name">A rule without an ID in keypaste's words, such as <c>secrets for claude-code</c>; otherwise null.</param>
public sealed record AuditDecider(AuditDeciderKind By, string? Rule = null, string? Name = null)
{
    /// <summary>The longest rule ID or name a line keeps.</summary>
    internal const int TextLength = 200;

    /// <summary>A person answered it.</summary>
    public static AuditDecider Person { get; } = new(AuditDeciderKind.Person);

    /// <summary>keypaste's default settled it.</summary>
    public static AuditDecider Default { get; } = new(AuditDeciderKind.Default);

    /// <summary>What the bridge is set up to show settled it.</summary>
    public static AuditDecider Exposure { get; } = new(AuditDeciderKind.Exposure);

    /// <summary>A rule settled it, named by its fixed ID, which stays the same whatever the rule is changed to say.</summary>
    /// <param name="id">The rule's ID.</param>
    /// <returns>The decider.</returns>
    public static AuditDecider OfRule(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);

        return new AuditDecider(AuditDeciderKind.Rule, EntryNameSanitizer.Sanitize(id, TextLength).Text);
    }

    /// <summary>A rule or a standing answer that has no ID settled it, named in keypaste's words.</summary>
    /// <param name="name">What it covers.</param>
    /// <returns>The decider.</returns>
    public static AuditDecider OfNamedRule(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        return new AuditDecider(AuditDeciderKind.Rule, Name: EntryNameSanitizer.Sanitize(name, TextLength).Text);
    }

    /// <summary>What settled a request the agent rules decided.</summary>
    /// <param name="decided">The rules' decision.</param>
    /// <returns>The rule, the person's remembered answer for the item, or the default.</returns>
    public static AuditDecider Of(Agents.DecidedRule decided) => decided.Level switch
    {
        Agents.RuleLevel.Rule => OfNamedRule(decided.By!.Scope),
        Agents.RuleLevel.Item => OfNamedRule($"this item's {decided.Target.One}"),
        _ => Default,
    };

    /// <summary>What settled a request whose method alone says so.</summary>
    /// <param name="tool">The line's tool, since a browser's lookup goes by the page it is on and no bridge's exposure.</param>
    /// <param name="method">The line's method.</param>
    /// <returns>The decider, or null when the method doesn't say or nothing settled it, such as a request nobody answered.</returns>
    internal static AuditDecider? Of(string tool, AuditMethod method) => method switch
    {
        AuditMethod.Prompt or AuditMethod.Pressed or AuditMethod.Picked or AuditMethod.Continued => Person,
        AuditMethod.Exposure when !string.Equals(tool, AuditTools.Browser, StringComparison.Ordinal) => Exposure,
        AuditMethod.UntilLocked => _untilLocked,
        AuditMethod.ShellGrant => _inThisTerminal,
        AuditMethod.OwnRun => _ownRuns,
        AuditMethod.NameDenied => _deniedEarlier,
        _ => null,
    };

    private static readonly AuditDecider _untilLocked = OfNamedRule("allowed until the vault locks");
    private static readonly AuditDecider _deniedEarlier = OfNamedRule("denied earlier in this unlock");
    private static readonly AuditDecider _inThisTerminal = OfNamedRule("allowed in this terminal");
    private static readonly AuditDecider _ownRuns = OfNamedRule("allowed for your own runs in this folder");

    /// <summary>The word a line's <c>decided.by</c> holds.</summary>
    internal static string Wire(AuditDeciderKind kind) => kind switch
    {
        AuditDeciderKind.Person => "person",
        AuditDeciderKind.Rule => "rule",
        AuditDeciderKind.Default => "default",
        AuditDeciderKind.Exposure => "exposure",
        _ => "unknown",
    };

    /// <summary>The kind a word names, or null when it is none this keypaste knows.</summary>
    internal static AuditDeciderKind? KindOf(string word) => word switch
    {
        "person" => AuditDeciderKind.Person,
        "rule" => AuditDeciderKind.Rule,
        "default" => AuditDeciderKind.Default,
        "exposure" => AuditDeciderKind.Exposure,
        _ => null,
    };
}
