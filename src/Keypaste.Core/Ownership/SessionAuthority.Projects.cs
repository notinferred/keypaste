using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Ipc;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// The project commands a person types while the app has their vault open: the names in its projects.
public sealed partial class SessionAuthority
{
    private const string _namesNeedTheirApp = "the keypaste app gives these names only to a terminal it can tell is yours, with no AI tool in it";

    /// <summary>Which programs started the one asking, read from the pipe it asks on, for a test to answer in its place.</summary>
    internal Func<PeerLineage?> Peer { get; set; } = () => PipeCaller.Lineage;

    /// <inheritdoc/>
    /// <remarks>
    /// Answered without asking, since it is names and the person's own app and terminal asked: a request from anything else, an AI tool's
    /// terminal included, is refused, and the command then asks for the master password as it does with the app closed. Stages are compared
    /// here, so their values never leave. Recorded before the reply; an answer whose line cannot be written is not given.
    /// </remarks>
    public async ValueTask<ProjectNamesReply> ReadProjectsAsync(ProjectNamesRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var reply = !TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal)
            ? new ProjectNamesReply(null, refusal.Method, refusal.Reason)
            : !OwnTerminal.Asks(Peer(), request.UnderAgent)
                ? new ProjectNamesReply(null, AuditMethod.OutOfScope, _namesNeedTheirApp)
                : await JudgedAsync(
                    Requester.Terminal,
                    lifetime,
                    (method, reason) => new ProjectNamesReply(null, method, reason),
                    _ => false,
                    () => ValueTask.FromResult(ReadProjects(request, lifetime)),
                    cancellationToken).ConfigureAwait(false);

        var said = reply.Reading is { } reading
            ? $"a terminal read the names in {(request.Question is { Project: null } ? "every project" : $"the project {(reading.Projects is [var listed] ? listed.Name : request.Question.Project)}")}{(request.Question.Compares ? " to compare its stages" : string.Empty)}"
            : $"not answered: {reply.Reason}";

        var line = RequestRecords.Listing(
            AuditClient.Of(AuditActor.Terminal, "keypaste", CoreInfo.Version, null),
            reply.Reading is null ? AuditDecision.Denied : AuditDecision.Granted,
            reply.Method,
            EntryNameSanitizer.SanitizeProse(said, AuditArgs.ReasonExcerptLength).Text,
            [],
            request.Session,
            VaultNamed(request.Vault));

        return _recorder.Recorded(line) || reply.Reading is null ? reply : new ProjectNamesReply(null, AuditMethod.Failed, "the audit log could not be written");
    }

    private ProjectNamesReply ReadProjects(ProjectNamesRequest request, SessionLifetime lifetime)
    {
        if (_environments is not { } environments || environments.VaultFor(lifetime) is not { } vault)
        {
            return new ProjectNamesReply(null, AuditMethod.VaultLocked, _lockedReason);
        }

        return new ProjectNamesReply(ProjectReader.Read(vault, request.Question, environments.Clock), AuditMethod.LookedUp, string.Empty);
    }
}
