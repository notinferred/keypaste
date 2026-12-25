using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

// The project commands a person types while the app has their vault open: the names in its projects, and the link of a folder to one.
public sealed partial class SessionAuthority
{
    private const string _namesNeedTheirApp = "the keypaste app gives these names only to a terminal it can tell is yours, with no AI tool in it";

    /// <summary>Who <c>keypaste project use</c> is on a card.</summary>
    private const string _linkerName = "keypaste project use";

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
            : OwnRun.AppOf(Peer(), request.UnderAgent) is null
                ? new ProjectNamesReply(null, AuditMethod.OutOfScope, _namesNeedTheirApp)
                : await JudgedAsync(
                    Requester.Terminal,
                    lifetime,
                    (method, reason) => new ProjectNamesReply(null, method, reason),
                    _ => false,
                    () => ValueTask.FromResult(ReadProjects(request, lifetime)),
                    cancellationToken).ConfigureAwait(false);

        var said = reply.Reading is { } reading
            ? $"a terminal read the names in {(request.Question is { Project: null } && request.SealedFile is null ? "every project" : $"the project {(reading.Projects is [var listed] ? listed.Name : request.Question.Project)}")}{(request.Question.Compares ? " to compare its stages" : string.Empty)}"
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

        var question = request.Question;

        if (request is { SealedFile: { } bytes, Folder: { } folder })
        {
            if (environments.Folders is not { } folders || SealedEnvFile.TryRead(bytes, out var file, out var problem) != SealedEnvFileRead.Read)
            {
                return new ProjectNamesReply(null, AuditMethod.InvalidRequest, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} names no project");
            }

            if (!FolderProjects.TryName(vault, folders, folder, file!, environments.Home, out var project, out problem))
            {
                return new ProjectNamesReply(null, AuditMethod.InvalidRequest, problem);
            }

            question = question with { Project = project };
        }

        return new ProjectNamesReply(ProjectReader.Read(vault, question, environments.Clock), AuditMethod.LookedUp, string.Empty);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The person is always asked, unless this computer already allowed the folder for that project and its file is sealed. A changed file is
    /// shown whole before it is sealed. It releases no value.
    /// </remarks>
    public async ValueTask<LinkFolderReply> LinkFolderAsync(LinkFolderRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var reply = !TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal)
            ? new LinkFolderReply(false, refusal.Method, refusal.Reason)
            : !_recorder.Opens
                ? new LinkFolderReply(false, AuditMethod.Failed, RequestRecorder.Unopened)
                : await JudgedAsync(
                    Requester.Terminal,
                    lifetime,
                    (method, reason) => new LinkFolderReply(false, method, reason),
                    _ => false,
                    () => LinkAsync(request, lifetime, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

        _recorder.Recorded(RequestRecords.FolderLink(
            AuditClient.Of(AuditActor.Terminal, "keypaste", CoreInfo.Version, null), request, reply, request.Session, VaultNamed(request.Vault)));

        return reply;
    }

    private async ValueTask<LinkFolderReply> LinkAsync(LinkFolderRequest request, SessionLifetime lifetime, CancellationToken cancellationToken)
    {
        static LinkFolderReply Not(AuditMethod method, string reason) => new(false, method, reason);

        if (_environments is not { Folders: { } folders } environments)
        {
            return Not(AuditMethod.NoSession, _noFolders);
        }

        if (environments.VaultFor(lifetime) is not { } vault)
        {
            return Not(AuditMethod.VaultLocked, _lockedReason);
        }

        var identity = RequesterIdentity.Current(_linkerName);
        SealedEnvFile? file = null;

        if (request.File is { } bytes && SealedEnvFile.TryRead(bytes, out file, out var problem) == SealedEnvFileRead.Refused)
        {
            return Not(AuditMethod.InvalidRequest, $"{EnvReferenceFile.FileName} could not be sealed: {problem}");
        }

        if (file is null)
        {
            return request.Project is { } project
                ? await LinkNewAsync(environments, folders, vault, lifetime, request, project, identity, cancellationToken).ConfigureAwait(false)
                : Not(AuditMethod.InvalidRequest, $"{EnvReferenceFile.FileName} names no project; name one");
        }

        if (ProjectRecords.FindById(vault, file.ProjectId) is not { } record)
        {
            return Not(AuditMethod.InvalidRequest, $"{EnvReferenceFile.FileName} could not be sealed: {VerifiedEnvFile.NotInVault(file.ProjectId)}");
        }

        if (request.Project is { } named && !string.Equals(named, record.Name, StringComparison.Ordinal))
        {
            return Not(AuditMethod.InvalidRequest, $"{EnvReferenceFile.FileName} names the project '{EntryNameSanitizer.Sanitize(record.Name).Text}', not '{EntryNameSanitizer.Sanitize(named).Text}'");
        }

        // The file names its project already, so it is sealed again and allowed exactly as a run in the folder would have it.
        var admission = await AdmitFolderAsync(lifetime, request.Folder, request.File!, file.ProjectId, EnvProfileNames.Default, identity, cancellationToken).ConfigureAwait(false);

        return admission.File is { } verified
            ? new LinkFolderReply(true, AuditMethod.Prompt, string.Empty)
            {
                Project = record.Name,
                Allowed = folders.Allows(request.Folder, verified.ProjectId),
                Literals = verified.Document.Lines.Count(line => line.Reference is null),
            }
            : Not(admission.Method, admission.Refusal);
    }

    /// <summary>Links a folder with no file, or one whose file names no project yet: asks, saves the project's seal key, writes the sealed file and keeps the Yes, in that order.</summary>
    private static async ValueTask<LinkFolderReply> LinkNewAsync(
        SessionEnvironments environments,
        FolderAllowances folders,
        Vault vault,
        SessionLifetime lifetime,
        LinkFolderRequest request,
        string project,
        RequesterIdentity identity,
        CancellationToken cancellationToken)
    {
        static LinkFolderReply Not(AuditMethod method, string reason) => new(false, method, reason);

        if (ProjectCatalog.Read(vault).Find(project) is null)
        {
            return Not(AuditMethod.OutOfScope, $"no item is tagged into the project '{EntryNameSanitizer.Sanitize(project).Text}'");
        }

        var record = ProjectRecords.Find(vault, project);
        var key = record is null ? null : ProjectSealKey.Current(vault, record);

        if (key is null && vault.WriteBlock is { } block)
        {
            return Not(AuditMethod.Failed, $"the project's seal key cannot be saved: {VaultWriteBlocks.Why(block)}");
        }

        var rewrote = string.Empty;
        ApprovalAnswer answer;

        if (request.File is { } bytes)
        {
            var adopted = FolderSeal.Adoption(vault, bytes, project);

            if (adopted.Text is null)
            {
                return Not(AuditMethod.InvalidRequest, $"{EnvReferenceFile.FileName} could not be sealed: {adopted.Problem}");
            }

            rewrote = adopted.Rewrites.Sentence ?? string.Empty;
            var previous = folders.Of(request.Folder);
            var prompt = FileSealPrompt.For(request.Folder, project, adopted.Text, null, previous?.VerifiedCopy, previous?.VerifiedAt, environments.Home) with { Identity = identity };
            answer = await environments.Gate.AskAsync(string.Join('\0', "seal", request.Folder, Convert.ToHexStringLower(SHA256.HashData(bytes))), prompt, cancellationToken).ConfigureAwait(false);

            if (!prompt.CanSeal)
            {
                return Not(AuditMethod.InvalidRequest, FileSealPrompt.TooLongText);
            }
        }
        else
        {
            var prompt = FolderAllowPrompt.For(request.Folder, project, key?.Id ?? "new", EnvProfileNames.Default, allowedElsewhere: null, environments.Home) with { Identity = identity };
            answer = await environments.Gate.AskAsync(string.Join('\0', "folder", request.Folder, project), prompt, cancellationToken).ConfigureAwait(false);
        }

        if (!answer.Releases())
        {
            return Not(answer.ToAuditMethod(), $"{ShownLine(request.Folder)} was not allowed to use the project {EntryNameSanitizer.Sanitize(project).Text}");
        }

        if (environments.VaultFor(lifetime) is not { } held)
        {
            return Not(AuditMethod.VaultLocked, "the vault was locked before the folder was linked");
        }

        if (!TrySaveSealKey(environments.Save, project, out var unsaved))
        {
            return Not(AuditMethod.Failed, unsaved);
        }

        var made = request.File is null ? FolderSeal.New(held, project) : FolderSeal.Reseal(held, request.File, project);

        if (!made.Sealed || made.VaultChanged)
        {
            return Not(AuditMethod.Failed, $"{EnvReferenceFile.FileName} could not be sealed: {(made.Sealed ? "its project's seal key is not saved" : made.Problem)}");
        }

        if (!FolderSeal.TryReplace(new DiscoveredEnvFile(request.Folder, Path.Combine(request.Folder, EnvReferenceFile.FileName)), request.File, made.Text, out var problem)
            || SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(made.Text), out var written, out problem) != SealedEnvFileRead.Read)
        {
            return Not(AuditMethod.Failed, problem);
        }

        var allowed = folders.TryAllow(request.Folder, made.Record.Id, written!.ShownText, environments.Clock.GetUtcNow(), out problem);

        return new LinkFolderReply(true, AuditMethod.Prompt, allowed ? string.Empty : problem)
        {
            Project = made.Record.Name,
            Allowed = allowed,
            Literals = written.TryVerify(held, out var verified, out _) == EnvSealCheck.Verified ? verified!.Document.Lines.Count(line => line.Reference is null) : 0,
            Rewrote = rewrote,
        };
    }
}
