using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Ownership;

// A shell hook's load of a project's stage: asked once per shell with Allow in this terminal, then loaded unasked under that
// grant until the vault locks, each load recorded before it is released.
public sealed partial class SessionAuthority
{
    private const string _protectedStage = "a protected stage never loads into a shell by itself; start what needs it with keypaste run";
    private const string _noShells = "the keypaste process holding this vault does not load shells";

    private readonly ShellGrants _shellGrants = new();

    /// <summary>The lineage of the connection being answered, which binds a shell's grant; the listener's own unless a test gives another.</summary>
    internal Func<PeerLineage?> Peer { get; set; } = () => PipeCaller.Lineage;

    /// <summary>How many shells hold a grant under the live unlock.</summary>
    internal int ShellGrantCount => _shellGrants.Count;

    /// <summary>Ends every terminal's grant to load a stage that was just renamed, so a terminal asks again for it by its new name.</summary>
    /// <param name="project">The environment.</param>
    /// <param name="stage">The stage's old name.</param>
    /// <returns>How many grants ended.</returns>
    public int EndShellGrants(string project, string stage)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(stage);

        return _shellGrants.End(project, stage);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The order is the security property. Admitted; then bound to the shell the system shows started the asking keypaste,
    /// through nothing but subshells of the same program, with its id, start time and terminal; then refused unasked for a
    /// protected stage; then resolved under the admitted unlock. A shell holding a grant for exactly these names, items and
    /// protection loads unasked; any other is asked, Deny or Allow in this terminal, and an allow grants that shell until the
    /// lock. A refusal, or a question nobody answered, holds the same shell's request back for a minute (T-11); another
    /// shell's request is its own.
    /// </para>
    /// <para>
    /// Every load is recorded before it is released, and a load whose line cannot be written is refused and grants nothing
    /// (T-6). A lock withdraws a question waiting and forgets every grant.
    /// </para>
    /// </remarks>
    public async ValueTask<EnvReply> LoadShellAsync(ShellLoadRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var admitted, out var refusal))
        {
            var unadmitted = Refused(request.Project, request.Stage, refusal) with { Refusal = refusal.Method };
            return _recorder.Recorded(
                unadmitted,
                RequestRecords.ShellLoad(request.Shell, request.Project, request.Stage, refusal.Method, unadmitted, null, session: null, VaultNamed(request.Vault)));
        }

        var (method, decided, decision) = await Decided(
            token => DecideShellAsync(request, admitted, token),
            admitted,
            (how, reason) => (how, Refused(request.Project, request.Stage, OutcomeOf(how), reason), (ShellDecision?)null),
            CancellationToken.None,
            cancellationToken).ConfigureAwait(false);

        if (decided.Set.Outcome != EnvOutcome.Resolved)
        {
            decided = decided with { Refusal = method };
        }

        var reply = _recorder.Recorded(
            decided,
            RequestRecords.ShellLoad(request.Shell, request.Project, request.Stage, method, decided, decision?.Into, request.Session, _vault.Key));

        if (reply.Set.Outcome == EnvOutcome.Resolved && decision is { } made)
        {
            if (made.Shown is { } shown)
            {
                _shellGrants.Grant(admitted, made.Shell, request.Project, request.Stage, request.Directory, shown);
            }

            Record(admitted, EntriesOf(reply.Set), RequestRecords.ShellHook(request.Shell), "shell");
        }

        return reply;
    }

    /// <inheritdoc/>
    /// <remarks>Admitted and bound as a load is, then read from the grants alone: nothing is resolved, released or recorded.</remarks>
    public ValueTask<ShellAliveReply> IsShellGrantAliveAsync(ShellLoadRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var admitted, out var refusal))
        {
            return ValueTask.FromResult(new ShellAliveReply(false, refusal.Reason));
        }

        if (ShellBinding.Of(Peer(), request, out var unbound) is not { } shell)
        {
            return ValueTask.FromResult(new ShellAliveReply(false, unbound));
        }

        return ValueTask.FromResult(_shellGrants.Of(admitted, shell, request.Project, request.Stage, request.Directory) is null
            ? new ShellAliveReply(false, "this shell holds no grant for that stage")
            : new ShellAliveReply(true, string.Empty));
    }

    private async ValueTask<(AuditMethod Method, EnvReply Reply, ShellDecision? Decision)> DecideShellAsync(
        ShellLoadRequest request,
        SessionLifetime admitted,
        CancellationToken cancellationToken)
    {
        if (_environments is not { } environments)
        {
            return (AuditMethod.NoSession, Refused(request.Project, request.Stage, EnvOutcome.NoSession, _noShells), null);
        }

        if (!EnvConvention.IsValidProject(request.Project, out var invalid) || !EnvProfileNames.IsValid(request.Stage, out invalid))
        {
            return (AuditMethod.InvalidRequest, Refused(request.Project, request.Stage, EnvOutcome.Invalid, invalid), null);
        }

        if (request.Directory.Length is 0 or > ShellLoadPrompt.MaximumDirectoryLength)
        {
            return (
                AuditMethod.InvalidRequest,
                Refused(request.Project, request.Stage, EnvOutcome.Invalid, $"the folder must be given, in at most {ShellLoadPrompt.MaximumDirectoryLength} characters"),
                null);
        }

        if (ShellBinding.Of(Peer(), request, out var unbound) is not { } shell)
        {
            return (AuditMethod.Unbound, Refused(request.Project, request.Stage, EnvOutcome.Unauthorized, unbound), null);
        }

        var program = PeerLineage.ProgramName(shell.Program.Replace('\\', '/'));
        var into = string.Create(CultureInfo.InvariantCulture, $"into {program} {shell.Pid} in {ShownLine(request.Directory)}");

        if (EnvProfileNames.IsProtected(request.Stage))
        {
            return (AuditMethod.Protected, Refused(request.Project, request.Stage, EnvOutcome.Unauthorized, _protectedStage), new ShellDecision(shell, null, into));
        }

        // The shell as the system read it, and the stage it asked for: another shell's refusal holds nothing back.
        var cooldownKey = string.Join('\0', [
            "shell", .. new[] { shell.Pid, shell.Started, shell.Terminal ?? -1 }.Select(n => n.ToString(CultureInfo.InvariantCulture)),
            request.Project, request.Stage, request.Directory]);
        var granted = _shellGrants.Of(admitted, shell, request.Project, request.Stage, request.Directory);
        var fileLines = (request.FileLines ?? []).Select(ShownLine).ToList();
        var answer = ApprovalAnswer.NoChannel;
        var underGrant = false;
        EnvPreview? shown = null;
        (AuditMethod Method, string Reason)? refused = null;

        var resolver = new SessionEnvResolver(
            () => ReferenceEquals(Live(), admitted) ? admitted : null,
            environments.VaultFor,
            environments.Clock);

        var resolved = await resolver.ResolveAsync(
            request.Project,
            request.Stage,
            keys: null,
            async (preview, withdrawn) =>
            {
                // Checked before anybody is asked, so a person never allows a set its audit line cannot record.
                if (Unrecordable(preview) is { } unrecordable)
                {
                    refused = (AuditMethod.InvalidRequest, unrecordable);
                    return false;
                }

                if (preview.RequiresLiveApproval)
                {
                    refused = (AuditMethod.Protected, _protectedStage);
                    return false;
                }

                // The person allowed exactly these names, items and protection in this shell, under this unlock.
                if (granted is not null && preview.SameAs(granted))
                {
                    underGrant = true;
                    return true;
                }

                var prompt = ShellLoadPrompt.For(preview, request.Directory, string.Create(CultureInfo.InvariantCulture, $"{program} (pid {shell.Pid})"), shell.App) with
                {
                    FileLines = fileLines,
                };

                answer = await environments.Gate.AskAsync(cooldownKey, prompt, withdrawn).ConfigureAwait(false);

                // A withdrawn question is not a refusal: the resolver tells a lock from a hang-up.
                withdrawn.ThrowIfCancellationRequested();

                if (!answer.Releases())
                {
                    return false;
                }

                shown = preview;
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        if (refused is { } before)
        {
            return (before.Method, Refused(request.Project, request.Stage, before.Method == AuditMethod.Protected ? EnvOutcome.Unauthorized : EnvOutcome.Invalid, before.Reason), new ShellDecision(shell, null, into));
        }

        var delivered = Deliverable(new EnvReply(resolved, resolved.Outcome == EnvOutcome.Declined ? Declined(answer) : resolved.Refusal));

        var method = delivered.Set.Outcome switch
        {
            EnvOutcome.Resolved => underGrant ? AuditMethod.ShellGrant : AuditMethod.Prompt,
            EnvOutcome.Declined => answer.Releases() ? AuditMethod.Cancelled : answer.ToAuditMethod(),
            _ => MethodOf(delivered.Set.Outcome),
        };

        return (method, delivered, new ShellDecision(shell, underGrant ? null : shown, into));
    }

    /// <summary>What a shell's load decided beyond its reply: the shell, what the person allowed it if they were asked, and the line's words for it.</summary>
    private sealed record ShellDecision(ShellBinding Shell, EnvPreview? Shown, string Into);
}
