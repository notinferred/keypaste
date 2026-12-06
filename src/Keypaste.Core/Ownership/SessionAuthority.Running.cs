using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;

namespace Keypaste.Core.Ownership;

// The programs a release's runner starts, listed with the app's Stop under the release's own project and stage.
public sealed partial class SessionAuthority
{
    /// <summary>The app's list of the programs keypaste started, which a released set's runner adds its program to; null where this owner lists none.</summary>
    public RunningPrograms? Running { get; init; }

    /// <inheritdoc/>
    public ValueTask<RunListedReply> ListRunAsync(RunStartedRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out _, out var refusal))
        {
            return ValueTask.FromResult(new RunListedReply(false, refusal.Reason));
        }

        if (Running is not { } running)
        {
            return ValueTask.FromResult(new RunListedReply(false, IApproverHandler.ListsNoPrograms));
        }

        var starter = Peer()?.Chain is [var caller, ..] ? caller.Pid : (int?)null;
        var (listed, reason) = running.Add(request.Listing, request.Pid, request.Started, request.Program, starter);

        return ValueTask.FromResult(new RunListedReply(listed, reason));
    }

    /// <inheritdoc/>
    public ValueTask<RunListedReply> EndRunAsync(RunEndedRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out _, out var refusal))
        {
            return ValueTask.FromResult(new RunListedReply(false, refusal.Reason));
        }

        return ValueTask.FromResult(new RunListedReply(Running?.End(request.Pid, request.Started) == true, string.Empty));
    }

    /// <summary>The listing a released set's runner presents with the program it starts, or null for a refusal or an owner that lists none.</summary>
    private string? ListingFor(EnvResolved set, string? agent) =>
        set.Outcome == EnvOutcome.Resolved && Running is { } running ? running.Issue(set.Project, set.Profile, _vault.Path, agent) : null;
}
