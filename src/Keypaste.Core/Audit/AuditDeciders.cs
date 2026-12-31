namespace Keypaste.Core.Audit;

/// <summary>What settled a request, from the rule or the method that answered it.</summary>
internal static class AuditDeciders
{
    /// <summary>What settled a request the agent rules decided.</summary>
    /// <param name="decided">The rules' decision.</param>
    /// <returns>The sentence, or the default.</returns>
    public static AuditDecider Of(Agents.DecidedRule decided) => decided is { Level: Agents.RuleLevel.Rule, Said: { } said } ? AuditDecider.OfRule(said.Id) : AuditDecider.Default;

    /// <summary>What settled a request whose method alone says so.</summary>
    /// <param name="tool">The line's tool, since a browser's lookup goes by the page it is on and no bridge's exposure.</param>
    /// <param name="method">The line's method.</param>
    /// <returns>The decider, or null when the method doesn't say or nothing settled it, such as a request nobody answered.</returns>
    internal static AuditDecider? Of(string tool, AuditMethod method) => method switch
    {
        AuditMethod.Prompt or AuditMethod.Pressed or AuditMethod.Picked or AuditMethod.Continued => AuditDecider.Person,
        AuditMethod.Exposure when !string.Equals(tool, AuditTools.Browser, StringComparison.Ordinal) => AuditDecider.Exposure,
        AuditMethod.UntilLocked => _untilLocked,
        AuditMethod.ShellGrant => _inThisTerminal,
        AuditMethod.NameDenied => _deniedEarlier,
        _ => null,
    };

    private static readonly AuditDecider _untilLocked = new(AuditDeciderKind.Rule, Name: "allowed until the vault locks");
    private static readonly AuditDecider _deniedEarlier = new(AuditDeciderKind.Rule, Name: "denied earlier in this unlock");
    private static readonly AuditDecider _inThisTerminal = new(AuditDeciderKind.Rule, Name: "allowed in this terminal");
}
