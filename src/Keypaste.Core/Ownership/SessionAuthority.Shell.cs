using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Ipc;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// A shell hook's load of a project's stage: asked once per shell with Allow in this terminal, then loaded unasked under that
// grant until the vault locks, each load recorded before it is released.
public sealed partial class SessionAuthority
{
    private const string _protectedStage = "a protected stage never loads into a shell by itself; start what needs it with keypaste run";
    private const string _noShells = "the keypaste app with this vault open does not load shells";

    private readonly ShellGrants _shellGrants = new();

    /// <summary>The lineage of the connection being answered, which binds a shell's grant; the listener's own unless a test gives another.</summary>
    internal Func<PeerLineage?> Peer { get; set; } = () => PipeCaller.Lineage;

    /// <summary>How many shells hold a grant under the live unlock.</summary>
    internal int ShellGrantCount => _shellGrants.Count;

    /// <summary>Ends every terminal's grant to load a stage just renamed or removed, or any stage of a project just renamed or deleted, and the person's Yeses to its runs, so each asks again.</summary>
    /// <param name="gone">The stage or the project, by its old name, of this vault or of another unlocked one a terminal attached here loaded from.</param>
    /// <returns>How many grants ended.</returns>
    public int EndShellGrants(ShellGrantScope gone)
    {
        ArgumentNullException.ThrowIfNull(gone);

        // A stage made later under the same name is another stage, so a Yes to the old one's runs goes too.
        _environments?.Folders?.TryForgetRuns(run => gone.Covers(_vault.Key, run.ProjectId, run.Stage), out _);

        return _shellGrants.End(gone);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The order is the security property. Admitted; then bound to the shell the system shows started the asking keypaste,
    /// through nothing but subshells of the same program, with its id, start time and terminal; then refused unasked for a
    /// protected stage; then resolved under the admitted unlock. A shell holding a grant for these names, from the same items under
    /// the same protection, loads them unasked, a changed value with them; any other is asked, Deny or Allow in this terminal, and an allow grants that shell until the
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
            RequestRecords.ShellLoad(request.Shell, request.Project, request.Stage, method, decided, decision?.Into, request.Session, _vault.Key, decision?.ReleasedFrom?.Key));

        if (reply.Set.Outcome == EnvOutcome.Resolved && decision is { } made)
        {
            if (made.Shown is { } shown)
            {
                _shellGrants.Grant(admitted, made.Shell, request.Project, request.Stage, request.Directory, shown, made.ReleasedFrom?.Key ?? _vault.Key, made.File, made.Loaded);
            }

            Record(admitted, EntriesOf(reply.Set), RequestRecords.ShellHook(request.Shell), "shell");
        }

        return reply;
    }

    /// <inheritdoc/>
    /// <remarks>The terminal grant and, for a folder, the seal and local setting must still hold. Nothing is released or recorded.</remarks>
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

        string? digest;
        VerifiedEnvFile? file = null;
        var enabled = request.SealedFile is null ? TryDirectGrant(request, admitted, out digest) : (digest = EnabledFile(request, admitted, out file)) is not null;
        var grant = enabled ? _shellGrants.Of(admitted, shell, request.Project, request.Stage, request.Directory, digest) : null;
        var source = SourceOf(request.SealedFile, admitted) ?? (() => _environments?.VaultFor(admitted));
        var differs = DiffersFromItsFile(source);

        return ValueTask.FromResult(new ShellAliveReply(grant is not null, grant is not null ? string.Empty : enabled ? "this shell holds no grant for that stage" : _manualFolder)
        {
            Held = differs || (grant is null && _environments?.Gate.HasCard == true),
            Changed = !differs && grant is { Loaded: { } loaded } && loaded.ChangedFrom(ValuesIn(source, request, file)),
        });
    }

    /// <summary>Reads what a shell's stage holds against any clock, without what the stage lacks, or null while no vault is open to read.</summary>
    private static Func<TimeProvider, EnvResolved?> ValuesIn(Func<Vault?> source, ShellLoadRequest request, VerifiedEnvFile? file) => clock =>
    {
        try
        {
            if (source() is not { } vault)
            {
                return null;
            }

            if (file is null)
            {
                return EnvResolution.Resolve(vault, request.Project, request.Stage, clock, toPerson: true);
            }

            var set = file.Resolve(vault, request.Stage, clock);
            return set.StartsWithout() is { Count: > 0 } absent ? file.Resolve(vault, request.Stage, clock, absent) : set;
        }
        catch (ObjectDisposedException)
        {
            // Locked or replaced since it was handed over, which the next request finds out.
            return null;
        }
    };

    /// <summary>Whether a vault holds what its file doesn't, or another program saved the file, so nothing is released from it.</summary>
    private static bool DiffersFromItsFile(Func<Vault?> read)
    {
        try
        {
            return read()?.QuickSaveState().Status is VaultSaveStatus.ChangedOnDisk or VaultSaveStatus.Unsaved;
        }
        catch (ObjectDisposedException)
        {
            // Replaced or locked away between handing it over and reading it, which the load finds out.
            return false;
        }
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
            return (AuditMethod.Protected, Refused(request.Project, request.Stage, EnvOutcome.Unauthorized, _protectedStage), new ShellDecision(shell, null, into, null));
        }

        // A folder's file is verified and its folder allowed before the set is read; its grant is held under the project ID it names
        // and the verified file's text, so a changed literal value asks again.
        VerifiedEnvFile? folderFile = null;
        SealedEnvFile? frame = null;
        string? fileDigest;
        ReleasingVault? releasingVault = null;
        Func<SessionLifetime, Vault?> source = environments.VaultFor;

        if (request.SealedFile is { } sealedBytes)
        {
            if (request.FileLines is not null || request.Folder is not { } folder || !string.Equals(folder, request.Directory, PathIdentity.Comparison))
            {
                return (AuditMethod.InvalidRequest, Refused(request.Project, request.Stage, EnvOutcome.Invalid, "a folder's file is sent with nothing else that names a set"), new ShellDecision(shell, null, into, null));
            }

            var admission = await AdmitFolderAsync(admitted, folder, sealedBytes, request.Project, request.Stage, RequesterIdentity.Current(ShellLoadPrompt.HookName) with { App = shell.App }, cancellationToken, hook: true).ConfigureAwait(false);

            if (admission is not { File: { } admittedFile, Source: { } admittedSource })
            {
                return (admission.Method, Refused(request.Project, request.Stage, admission.Outcome, admission.Refusal), new ShellDecision(shell, null, into, null));
            }

            folderFile = admittedFile;
            frame = admission.Frame;
            source = admittedSource;
            releasingVault = admission.ReleasedFrom;
            fileDigest = FileDigest(releasingVault?.Key ?? _vault.Key, request.Directory, folderFile.ShownText, releasingVault?.UnlockId ?? admitted.Id);
        }
        else if (!TryDirectGrant(request, admitted, out fileDigest))
        {
            return (AuditMethod.OutOfScope, Refused(request.Project, request.Stage, EnvOutcome.Unauthorized, _manualFolder), new ShellDecision(shell, null, into, null));
        }

        // The shell as the system read it, and the stage it asked for: another shell's refusal holds nothing back.
        var cooldownKey = string.Join('\0', [
            "shell", .. new[] { shell.Pid, shell.Started, shell.Terminal ?? -1 }.Select(n => n.ToString(CultureInfo.InvariantCulture)),
            request.Project, request.Stage, request.Directory]);
        var granted = _shellGrants.Of(admitted, shell, request.Project, request.Stage, request.Directory, fileDigest);
        var fileLines = (request.FileLines ?? folderFile?.ShownLines ?? []).Select(ShownLine).ToList();
        var answer = ApprovalAnswer.NoChannel;
        var underGrant = false;
        var typedCount = 0;
        IReadOnlyList<EnvVariable> typed = [];
        EnvPreview? shown = null;
        (AuditMethod Method, string Reason)? refused = null;

        var resolver = new SessionEnvResolver(
            () => ReferenceEquals(Live(), admitted) ? admitted : null,
            source,
            environments.Clock)
        {
            ToPerson = true,
        };

        // Read before the set the shell gets, so a value changed in between shows as a change at the next prompt and never goes unnoticed.
        var loaded = LoadedValues.Of(ValuesIn(() => source(admitted), request, folderFile), environments.Clock);

        Func<EnvPreview, CancellationToken, ValueTask<bool>> confirm = async (preview, withdrawn) =>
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

            // Nothing left to ask about: the person typed every value this load gets, for this terminal alone, in the prompt just answered.
            if (preview.Keys.Count == 0 && typedCount > 0)
            {
                return true;
            }

            // The person allowed these names, from these items and under this protection, in this shell and this unlock.
            if (granted is not null && granted.Shown.Covers(preview))
            {
                underGrant = true;
                return true;
            }

            var prompt = ShellLoadPrompt.For(preview, request.Directory, string.Create(CultureInfo.InvariantCulture, $"{program} (pid {shell.Pid})"), shell.App) with
            {
                FileLines = fileLines,
                ReleasedFrom = releasingVault?.Name,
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
        };

        var resolved = folderFile is not null
            ? await resolver.ResolveSealedAsync(folderFile, request.Stage, confirm, cancellationToken).ConfigureAwait(false)
            : await resolver.ResolveAsync(request.Project, request.Stage, keys: null, confirm, cancellationToken).ConfigureAwait(false);

        // A variable on two items with different values is the person's to pick, in keypaste's prompt; the stage is then read again.
        if (resolved.LacksOnlyPicks && source(admitted) is { } clashing)
        {
            if (await AskClashesAsync(
                resolved.Clashes,
                ValueRequester.Hook,
                RequesterIdentity.Current(ShellLoadPrompt.HookName) with { App = shell.App },
                string.Empty,
                string.Empty,
                string.Create(CultureInfo.InvariantCulture, $"pick\0{_hookRequester}{shell.Pid}\0{shell.Started}"),
                null,
                AuditClient.Of(AuditActor.Hook, RequestRecords.ShellHook(request.Shell), CoreInfo.Version, null),
                admitted,
                clashing,
                writes: releasingVault is null,
                cancellationToken).ConfigureAwait(false) is { } pickRefused)
            {
                return (pickRefused.Method, Refused(request.Project, request.Stage, EnvOutcome.Declined, pickRefused.Reason), new ShellDecision(shell, null, into, fileDigest, releasingVault));
            }

            resolved = folderFile is not null
                ? await resolver.ResolveSealedAsync(folderFile, request.Stage, confirm, cancellationToken).ConfigureAwait(false)
                : await resolver.ResolveAsync(request.Project, request.Stage, keys: null, confirm, cancellationToken).ConfigureAwait(false);
        }

        // A variable the folder's file names and its stage lacks is asked for in keypaste's prompt; a value typed with Use once loads into
        // this terminal alone, until it leaves the folder, and a name denied is not asked again for this shell until the vault locks.
        if (folderFile is not null && resolved.LacksOnlyMissing && _values is not null && source(admitted) is { } holding)
        {
            var asked = await AskMissingAsync(
                resolved.Missing,
                ValueRequester.Hook,
                RequesterIdentity.Current(ShellLoadPrompt.HookName) with { App = shell.App },
                string.Empty,
                request.Directory,
                string.Create(CultureInfo.InvariantCulture, $"{_hookRequester}{shell.Pid}\0{shell.Started}"),
                AuditClient.Of(AuditActor.Hook, RequestRecords.ShellHook(request.Shell), CoreInfo.Version, null),
                admitted,
                holding,
                writes: releasingVault is null,
                cancellationToken).ConfigureAwait(false);

            if (asked.SetRefusal is { } valueRefused)
            {
                return (valueRefused.Method, Refused(request.Project, request.Stage, EnvOutcome.Declined, valueRefused.Reason), new ShellDecision(shell, null, into, fileDigest, releasingVault));
            }

            typed = asked.Typed;
            typedCount = typed.Count;
            resolved = (await resolver.ResolveSealedAsync(folderFile, request.Stage, Names(typed), confirm, cancellationToken).ConfigureAwait(false)).Including(typed);
        }

        // What nobody gave a value for is left out, and said, rather than keeping the rest from the terminal.
        if (folderFile is not null && resolved.StartsWithout() is { Count: > 0 } absent)
        {
            resolved = (await resolver.ResolveSealedAsync(folderFile, request.Stage, Names(typed).Union(absent, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal), confirm, cancellationToken).ConfigureAwait(false))
                .Including(typed).WithLacks(absent);
        }

        if (refused is { } before)
        {
            return (before.Method, Refused(request.Project, request.Stage, before.Method == AuditMethod.Protected ? EnvOutcome.Unauthorized : EnvOutcome.Invalid, before.Reason), new ShellDecision(shell, null, into, null));
        }

        // A switch can change or a releasing vault can lock while the terminal's question is open.
        if (resolved.Outcome == EnvOutcome.Resolved && (folderFile is null
            ? !TryDirectGrant(request, admitted, out var current) || !string.Equals(current, fileDigest, StringComparison.Ordinal)
            : !string.Equals(EnabledFile(request, admitted, out _, frame), fileDigest, StringComparison.Ordinal)))
        {
            return (AuditMethod.OutOfScope, Refused(request.Project, request.Stage, EnvOutcome.Unauthorized, _manualFolder), new ShellDecision(shell, null, into, null, releasingVault));
        }

        var delivered = Deliverable(new EnvReply(resolved, resolved.Outcome == EnvOutcome.Declined ? Declined(answer) : resolved.Refusal));

        var method = delivered.Set.Outcome switch
        {
            EnvOutcome.Resolved => underGrant ? AuditMethod.ShellGrant : AuditMethod.Prompt,
            EnvOutcome.Declined => answer.Releases() ? AuditMethod.Cancelled : answer.ToAuditMethod(),
            _ => MethodOf(delivered.Set.Outcome),
        };

        return (method, delivered, new ShellDecision(shell, underGrant ? granted!.Shown : shown, into, fileDigest, releasingVault) { Loaded = loaded });
    }

    // Earlier shell requests identify a project by name in the attached vault, without a sealed file.
    private bool TryDirectGrant(ShellLoadRequest request, SessionLifetime admitted, out string? digest)
    {
        digest = null;

        if (_environments is not { Folders: { } folders } environments)
        {
            return true;
        }

        if (request.Directory.Length is 0 or > ShellLoadPrompt.MaximumDirectoryLength || environments.VaultFor(admitted) is not { } vault)
        {
            return false;
        }

        if (ProjectRecords.Find(vault, request.Project) is not { } project)
        {
            return true;
        }

        if (!folders.MayAskHook(request.Directory, project.Id, out var link))
        {
            return false;
        }

        // A linked folder's terminal grant cannot survive as an unlinked grant after the permission disappears.
        digest = link is null ? null : "direct:" + FileDigest(_vault.Key, link.Folder, project.Id);
        return true;
    }

    // The releasing vault can lock and reopen while the attached vault stays unlocked.
    private static string FileDigest(string vault, string folder, string shownText, string? unlock = null) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', vault, unlock, PathIdentity.Canonical(folder), shownText))));

    private string? EnabledFile(ShellLoadRequest request, SessionLifetime admitted, out VerifiedEnvFile? verified, SealedEnvFile? file = null)
    {
        verified = null;

        if (request.Folder is not { Length: > 0 } folder || !string.Equals(folder, request.Directory, PathIdentity.Comparison)
            || request.SealedFile is not { } bytes || (file is null && SealedEnvFile.TryRead(bytes, out file, out _) != SealedEnvFileRead.Read)
            || _environments is not { Folders: { } folders } environments || environments.VaultFor(admitted) is not { } asked
            || Holders(environments, admitted, asked, folders, file!.ProjectId) is not [var holder]
            || holder.Read() is not { } vault || file.TryVerify(vault, out verified, out _) != EnvSealCheck.Verified
            || holder.Folders.ForProject(folder, verified!.ProjectId) is not { LoadsInTerminal: true })
        {
            return null;
        }

        return FileDigest(holder.Key, folder, verified.ShownText, holder.UnlockId);
    }

    /// <summary>What a shell's load decided beyond its reply: the shell, what the person allowed it, now or before, the line's words for it, the folder file's digest, and the vault a folder's file released from when it is not the one asked.</summary>
    private sealed record ShellDecision(ShellBinding Shell, EnvPreview? Shown, string Into, string? File, ReleasingVault? ReleasedFrom = null)
    {
        /// <summary>What the values were just before they were read for this load.</summary>
        internal LoadedValues? Loaded { get; init; }
    }
}
