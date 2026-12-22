using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;

namespace Keypaste.Core.AuditRecords;

/// <summary>Who acted in a line written before lines recorded it, by what keypaste itself wrote in it.</summary>
/// <remarks>
/// The tool, the method, a value request's requester and keypaste's own reason are keypaste's words, so they decide before the
/// client's name, which an agent chooses. A name decides only on a line no agent could have caused, and a line that leaves an
/// agent and one of keypaste's programs both possible is said to be neither.
/// </remarks>
internal static class EarlierLines
{
    /// <summary>Who acted, or null when the line can't tell.</summary>
    /// <param name="line">A line that names no actor.</param>
    /// <returns>The kind of party, or null.</returns>
    internal static AuditActor? ActorOf(AuditEntry line) => line.Tool switch
    {
        AuditTools.List or AuditTools.Find or AuditTools.Credential or AuditTools.Set or AuditTools.Save or AuditTools.ItemChange => AuditActor.Agent,
        AuditTools.Summary => line.FoldsBrowserLookups ? AuditActor.Browser : AuditActor.Agent,
        AuditTools.Browser => line.Field == "remove" || Is(line.Method, AuditMethod.Removed) ? AuditActor.Person : AuditActor.Browser,
        AuditTools.Edit or AuditTools.ItemExists or AuditTools.TokenBundle => AuditActor.Terminal,
        AuditTools.KindChange => AuditActor.Person,
        AuditTools.Merge or AuditTools.Removed or AuditTools.Compaction => AuditActor.Keypaste,
        AuditTools.WaitForUnlock => line.Name == RequestRecords.TerminalWaiter ? AuditActor.Terminal : AuditActor.Agent,
        AuditTools.Value => line.Requester == RequestRecords.RequesterKind(ValueRequester.Run) ? AuditActor.Terminal
            : line.Requester == RequestRecords.RequesterKind(ValueRequester.Hook) ? AuditActor.Hook
            : AuditActor.Agent,
        AuditTools.AccessChange => Changed(line),
        AuditTools.Run => Ran(line),
        AuditTools.Pick => Picked(line),

        // A share's line says the same whether the app or a terminal made the link, and either is the person's.
        _ when Is(line.Method, AuditMethod.ShareCreated) || Is(line.Method, AuditMethod.ShareRevoked) => AuditActor.Person,
        _ when Is(line.Method, AuditMethod.Checkpoint) => AuditActor.Keypaste,
        _ => line.Client.Length > 0 && !IsOwnProgram(line) ? AuditActor.Agent : null,
    };

    /// <summary>The agent a change to the rules was about, which such a line held as its client's label, or empty.</summary>
    /// <param name="tool">The line's tool.</param>
    /// <param name="label">The line's client label.</param>
    /// <returns>The agent's name, or empty when the line names none.</returns>
    internal static string AgentOf(string tool, string label) =>
        tool == AuditTools.AccessChange && label is not (SessionAuthority.RunnerClient or RequestRecords.AnyShellHook) ? label : string.Empty;

    // No agent can change the rules, so the name on such a line is keypaste's own.
    private static AuditActor? Changed(AuditEntry line) => line.Name switch
    {
        RequestRecords.RulesClient => AuditActor.Terminal,
        _ when line.Name.StartsWith("keypaste clients", StringComparison.Ordinal) => AuditActor.Terminal,
        "keypaste app" => AuditActor.Person,
        "keypaste" when Is(line.Method, AuditMethod.UntilLockedEnded) => UntilLockedAnswers.EndedByThePerson(line.Reason) ? AuditActor.Person : AuditActor.Keypaste,

        // Let it ask again names the variable it is about; writing the rules file again in a new form names nothing.
        "keypaste" => line.Entry.Length > 0 ? AuditActor.Person : AuditActor.Keypaste,
        _ => null,
    };

    // An agent's run always carries its reason's hash, and a run asked for by keypaste's own programs never does.
    private static AuditActor? Ran(AuditEntry line) => line switch
    {
        { ReasonSha256.Length: > 0 } => AuditActor.Agent,
        _ when Is(line.Method, AuditMethod.Token) => AuditActor.Terminal,
        _ when Is(line.Method, AuditMethod.Pressed) || line.Reason.EndsWith(RequestRecords.ConfirmedInApp, StringComparison.Ordinal) => AuditActor.Person,
        _ when line.Name.StartsWith(RequestRecords.ShellHookClient, StringComparison.Ordinal) => AuditActor.Hook,
        _ when IsOwnProgram(line) => AuditActor.Terminal,
        _ => AuditActor.Agent,
    };

    private static AuditActor? Picked(AuditEntry line) => line switch
    {
        _ when line.Reason.EndsWith(RequestRecords.PickedIn(RequestRecords.Projects), StringComparison.Ordinal) => AuditActor.Person,
        _ when line.Reason.EndsWith(RequestRecords.PickedIn(RequestRecords.RunsTerminal), StringComparison.Ordinal) => AuditActor.Terminal,
        { Label.Length: > 0 } => AuditActor.Agent,
        _ => IsOwnProgram(line) ? null : AuditActor.Agent,
    };

    private static bool IsOwnProgram(AuditEntry line) =>
        line.Label.Length == 0
        && (line.Name.StartsWith(RequestRecords.ShellHookClient, StringComparison.Ordinal)
            || line.Name is SessionAuthority.RunnerClient or RequestRecords.SessionRunner or "keypaste run --token" or "keypaste app" or "keypaste");

    private static bool Is(string word, AuditMethod method) => string.Equals(word, AuditLog.Wire(method), StringComparison.Ordinal);
}
