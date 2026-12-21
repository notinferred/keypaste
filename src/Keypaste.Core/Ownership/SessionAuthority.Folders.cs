using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Ownership;

// A folder's .env.keypaste, sent as read by a run or the hook: its project ID finds its vault among those this app has unlocked,
// it is verified there under its project's key, sealed again only at the person's word, and used only once the person allowed
// that folder on this computer.
public sealed partial class SessionAuthority
{
    private const string _manualFolder = "automatic loading is off or could not be verified for this folder on this computer. Use keypaste run for one command";
    private const string _noFolders = "the keypaste app with this vault open does not use a folder's .env.keypaste";

    /// <summary>
    /// What admitting a folder's file came to: the verified file and the vault it resolves in, or how it was refused, and the vault it is
    /// released from when that is not the vault the request named.
    /// </summary>
    private sealed record FolderAdmission(VerifiedEnvFile? File, Func<SessionLifetime, Vault?>? Source, string Project, AuditMethod Method, EnvOutcome Outcome, string Refusal, ReleasingVault? ReleasedFrom = null, SealedEnvFile? Frame = null);

    /// <summary>A vault unlocked here that holds a folder's project ID: its name, its identity key as an audit line names a vault, and what reads it, keeps its folders' allows and saves it.</summary>
    private sealed record FolderVault(string Name, string Key, string UnlockId, Func<Vault?> Read, FolderAllowances Folders, Func<Func<Vault, bool>, Agents.AgentSave>? Save);

    /// <summary>The vault a folder's set is released from when it is not the one the request named: its name, sanitized, for prompts and its identity key for the audit line.</summary>
    private sealed record ReleasingVault(string Name, string Key, string UnlockId);

    /// <summary>
    /// Shows a folder's changed or unsealed file to the person, as the app's Seal again does, and answers whether they chose to seal it.
    /// </summary>
    /// <param name="prompt">The comparison; one the person could not be shown whole is never sealed, whatever they answer.</param>
    /// <param name="cancellationToken">Withdraws the question.</param>
    /// <returns>Whether the person chose Seal or Seal again.</returns>
    public async ValueTask<bool> AskSealAgainAsync(FileSealPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        if (_environments is not { } environments)
        {
            return false;
        }

        var answer = await environments.Gate.AskAsync(string.Join('\0', "seal", prompt.Folder, Guid.NewGuid().ToString("N")), prompt, cancellationToken).ConfigureAwait(false);
        return answer.Releases() && prompt.CanSeal;
    }

    /// <summary>
    /// Verifies a folder's file from the exact bytes the requester read and, when it is the folder's first use here, asks the person
    /// to allow it. A seal that fails or is missing shows the file against the copy last verified here, and only the person's Seal
    /// again seals it, after checking the folder still holds those bytes; nothing in an unverified file is used.
    /// </summary>
    /// <remarks>
    /// The order is the security property: the file's frame, the one vault unlocked here that holds its project ID, the request naming
    /// that project, its seal, then the folder's Yes. Nothing is written, not even a seal key, before the request is known to name the
    /// file's project.
    /// </remarks>
    private async ValueTask<FolderAdmission> AdmitFolderAsync(
        SessionLifetime admitted, string folder, byte[] bytes, string requestProject, string stage, RequesterIdentity identity, CancellationToken cancellationToken, bool hook = false)
    {
        if (_environments is not { Folders: { } folders } environments)
        {
            return Refuse(AuditMethod.NoSession, EnvOutcome.NoSession, _noFolders);
        }

        if (environments.VaultFor(admitted) is not { } asked)
        {
            return Refuse(AuditMethod.VaultLocked, EnvOutcome.Locked, "the vault was locked before the set was released");
        }

        switch (SealedEnvFile.TryRead(bytes, out var file, out var problem))
        {
            case SealedEnvFileRead.NoHeader:
                return Refuse(
                    AuditMethod.InvalidRequest,
                    EnvOutcome.Invalid,
                    $"{EnvReferenceFile.FileName} in {ShownLine(folder)} names no project, so nothing in it was used; run `keypaste project use <project>` there to give it its project line and seal it");

            case SealedEnvFileRead.Refused:
                return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} cannot be used: {problem}");
        }

        var holders = Holders(environments, admitted, asked, folders, file!.ProjectId);

        switch (holders.Count)
        {
            case 0:
                return Refuse(AuditMethod.OutOfScope, EnvOutcome.NoProject, $"this folder's project (id {file.ProjectId}) is not in any vault unlocked in the keypaste app");

            case > 1:
                return Refuse(
                    AuditMethod.OutOfScope,
                    EnvOutcome.Invalid,
                    $"this folder's project (id {file.ProjectId}) is in both {ShownLine(holders[0].Name)} and {ShownLine(holders[1].Name)}, so keypaste cannot tell which vault it uses; lock one of them and try again");
        }

        var holder = holders[0];
        var releasedFrom = string.Equals(holder.Key, _vault.Key, StringComparison.Ordinal) ? null : new ReleasingVault(EntryNameSanitizer.Sanitize(holder.Name).Text, holder.Key, holder.UnlockId);

        if (holder.Read() is not { } vault)
        {
            return Refuse(AuditMethod.VaultLocked, EnvOutcome.Locked, "the vault was locked before the set was released");
        }

        // The request names its set by the project ID it read; any ID of the same project is that project, another is not.
        if (ProjectRecords.FindById(vault, requestProject)?.Id is not { } requested
            || !string.Equals(requested, ProjectRecords.FindById(vault, file.ProjectId)?.Id, StringComparison.Ordinal))
        {
            return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, $"the request names another project than {EnvReferenceFile.FileName} in {ShownLine(folder)}");
        }

        // An automatic request must not offer to reseal or repair a link with its hook off.
        if (hook && !holder.Folders.MayAskHook(folder, file.ProjectId, out _))
        {
            return Refuse(AuditMethod.OutOfScope, EnvOutcome.Unauthorized, _manualFolder);
        }

        var check = file.TryVerify(vault, out var verified, out problem);
        var project = ProjectRecords.FindById(vault, file.ProjectId)?.Name ?? file.ProjectId;

        switch (check)
        {
            case EnvSealCheck.NoProject:
                return Refuse(AuditMethod.OutOfScope, EnvOutcome.NoProject, problem);

            case EnvSealCheck.Unusable:
                return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} is sealed but cannot be used: {problem}");

            case EnvSealCheck.Unsealed or EnvSealCheck.Broken or EnvSealCheck.OtherKey:
                var resealed = await SealAgainAsync(environments, holder, folder, bytes, file, project, identity, cancellationToken).ConfigureAwait(false);

                if (resealed.File is null)
                {
                    return resealed;
                }

                verified = resealed.File;
                file = resealed.Frame!;
                break;
        }

        if (!holder.Folders.Allows(folder, verified!.ProjectId))
        {
            var prompt = FolderAllowPrompt.For(folder, project, verified.KeyId, stage, holder.Folders.AllowedElsewhere(folder, verified.ProjectId), environments.Home) with
            {
                Identity = identity,
                ReleasedFrom = releasedFrom?.Name,
            };
            var answer = await environments.Gate.AskAsync(string.Join('\0', "folder", folder, verified.ProjectId), prompt, cancellationToken).ConfigureAwait(false);

            if (!answer.Releases())
            {
                return Refuse(answer.ToAuditMethod(), EnvOutcome.Declined, $"{ShownLine(folder)} was not allowed to use the project {project}");
            }

            if (!holder.Folders.TryAllow(folder, verified.ProjectId, verified.ShownText, environments.Clock.GetUtcNow(), out problem))
            {
                environments.Narrate?.Invoke($"{ShownLine(folder)} was allowed for this run, but keypaste could not keep the allow: {problem}");
            }
        }
        else
        {
            holder.Folders.TryKeepCopy(folder, verified.ShownText, environments.Clock.GetUtcNow(), out _);
        }

        if (hook && holder.Folders.ForProject(folder, verified.ProjectId) is not { AutomaticLoading: true })
        {
            return Refuse(AuditMethod.OutOfScope, EnvOutcome.Unauthorized, _manualFolder);
        }

        return new FolderAdmission(verified, _ => holder.Read(), project, AuditMethod.Prompt, EnvOutcome.Resolved, string.Empty, releasedFrom, file);
    }

    private List<FolderVault> Holders(SessionEnvironments environments, SessionLifetime admitted, Vault asked, FolderAllowances folders, string projectId)
    {
        // The project ID finds its vault among those unlocked here; two holding it is refused rather than guessed between.
        List<FolderVault> holders = [];

        if (ProjectRecords.FindById(asked, projectId) is not null)
        {
            holders.Add(new FolderVault(System.IO.Path.GetFileNameWithoutExtension(_vault.Path), _vault.Key, admitted.Id, () => environments.VaultFor(admitted), folders, environments.Save));
        }

        foreach (var other in environments.OtherVaults?.Invoke() ?? [])
        {
            if (other.Read() is { } held && ProjectRecords.FindById(held, projectId) is not null)
            {
                holders.Add(new FolderVault(other.Name, other.Key, other.UnlockId, other.Read, other.Folders, other.Save));
            }
        }

        return holders;
    }

    /// <summary>Shows a changed or unsealed file against the last verified copy and, only at the person's Seal again, seals it as it is.</summary>
    /// <remarks>A comparison the person could not be shown whole is refused whatever they answer, and names the editor and <c>keypaste project use</c>.</remarks>
    private static async ValueTask<FolderAdmission> SealAgainAsync(
        SessionEnvironments environments,
        FolderVault holder,
        string folder,
        byte[] bytes,
        SealedEnvFile file,
        string project,
        RequesterIdentity identity,
        CancellationToken cancellationToken)
    {
        var previous = holder.Folders.Of(folder);
        var prompt = FileSealPrompt.For(folder, project, file.ShownText, file.SealLine, previous?.VerifiedCopy, previous?.VerifiedAt, environments.Home) with { Identity = identity };
        var cooldownKey = string.Join('\0', "seal", folder, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var answer = await environments.Gate.AskAsync(cooldownKey, prompt, cancellationToken).ConfigureAwait(false);

        if (!prompt.CanSeal)
        {
            return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Declined, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} is not sealed, so nothing in it was used. {FileSealPrompt.TooLongText}");
        }

        if (!answer.Releases())
        {
            return Refuse(answer.ToAuditMethod(), EnvOutcome.Declined, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} is not sealed, so nothing in it was used");
        }

        if (holder.Read() is not { } vault)
        {
            return Refuse(AuditMethod.VaultLocked, EnvOutcome.Locked, "the vault was locked before the file was sealed");
        }

        // A project's first seal makes its key, saved through the owner before any file names it.
        if (ProjectRecords.FindById(vault, file.ProjectId) is { } record && ProjectSealKey.Current(vault, record) is null)
        {
            var saved = holder.Save?.Invoke(edited => ProjectSealKey.Ensure(edited, record.Name).Changed);

            if (saved is not { Holds: true })
            {
                return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, $"the project's seal key could not be saved: {saved?.Reason ?? "this keypaste cannot save the vault"}");
            }
        }

        var sealedText = FolderSeal.Reseal(vault, bytes, project: null);

        if (!sealedText.Sealed || sealedText.VaultChanged)
        {
            return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} could not be sealed: {(sealedText.Sealed ? "its project's seal key is not saved" : sealedText.Problem)}");
        }

        if (!FolderSeal.TryReplace(new DiscoveredEnvFile(folder, Path.Combine(folder, EnvReferenceFile.FileName)), bytes, sealedText.Text, out var problem))
        {
            return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, problem);
        }

        if (SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(sealedText.Text), out var resealed, out problem) != SealedEnvFileRead.Read
            || resealed!.TryVerify(vault, out var verified, out problem) != EnvSealCheck.Verified)
        {
            return Refuse(AuditMethod.InvalidRequest, EnvOutcome.Invalid, $"{EnvReferenceFile.FileName} in {ShownLine(folder)} is sealed but cannot be used: {problem}");
        }

        return new FolderAdmission(verified, null, project, AuditMethod.Prompt, EnvOutcome.Resolved, string.Empty, Frame: resealed);
    }

    private static FolderAdmission Refuse(AuditMethod method, EnvOutcome outcome, string refusal) => new(null, null, string.Empty, method, outcome, refusal);
}
