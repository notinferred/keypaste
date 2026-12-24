using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The selected path, its resolved directory and the project record as they stood at Choose.</summary>
internal sealed record ProjectFolderChoice(string Picked, string Folder, FolderIdentity Identity, string Project, string? RecordId, bool Existing)
{
    private DiscoveredEnvFile FileInFolder => new(Folder, Path.Combine(Folder, EnvReferenceFile.FileName));

    private IReadOnlyList<(string Stage, string? Item)> Members { get; init; } = [];

    internal CancellationToken Waiting { get; init; }

    // Before the first seal a project may have no ID. Bind the choice to its actual members through each save.
    private IReadOnlyList<(string Stage, string? Item)> MembersIn(Vault vault) =>
        ProjectCatalog.Read(vault).Find(Project) is { } listing
            ? [.. listing.Environments.SelectMany(stage => stage.Members.Select(item => (stage.Name, vault.EntryUuid(item))))]
            : [];

    internal bool Matches(Vault vault) =>
        !Waiting.IsCancellationRequested && string.Equals(ProjectRecords.Find(vault, Project)?.Id, RecordId, StringComparison.Ordinal)
        && Members.SequenceEqual(MembersIn(vault));

    internal ProjectFolderChoice AfterEdit(Vault vault) =>
        this with { RecordId = ProjectRecords.Find(vault, Project)?.Id, Members = MembersIn(vault) };

    internal static ProjectFolderChoice? Choose(string picked, string project, Vault vault, FolderAllowances folders, out string? problem)
    {
        problem = Strings.FolderLinkChanged;
        try
        {
            if (!Path.IsPathFullyQualified(picked) || !Directory.Exists(picked))
            {
                return null;
            }

            var folder = PathIdentity.Canonical(picked);
            var allow = folders.Of(folder);

            if (folders.Ignored is { } ignored)
            {
                problem = ignored;
                return null;
            }

            if (FolderIdentity.Of(folder) is not { } identity)
            {
                return null;
            }

            var recordId = ProjectRecords.Find(vault, project)?.Id;
            var choice = new ProjectFolderChoice(picked, folder, identity, project, recordId, allow is not null);

            if (allow is null ? !choice.IsFree() : recordId is null || !folders.Allows(folder, recordId) || !Verified(choice.FileInFolder, vault, recordId, out _))
            {
                problem = Strings.FolderLinkExists;
                return null;
            }

            problem = null;
            return choice.AfterEdit(vault);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or VaultException)
        {
            return null;
        }
    }

    // Saving the key comes before writing its file. The folder only gets its Yes after the file verifies.
    internal string? Create(AppVaultSession session, SessionLifetime lifetime, bool automatic, bool converted)
    {
        try
        {
            if (Existing || session.FoldersFor(lifetime) is not { } folders || !Unchanged(folders, converted))
            {
                return Strings.FolderLinkChanged;
            }

            var saved = session.WriteFor(lifetime, vault =>
            {
                if (Members.Count == 0 || !Matches(vault))
                {
                    return null;
                }

                return FolderSeal.New(vault, Project);
            }, seal => seal is { VaultChanged: true }, lockApart: false);

            if (saved.Problem("choose the folder again") is { } problem)
            {
                return problem;
            }

            using var read = session.Read();

            if (saved.Value is not { Text: { } text, Record: { } record }
                || read.Vault is not { } vault || !ReferenceEquals(vault, session.UnlockedFor(lifetime))
                || !string.Equals(ProjectRecords.Find(vault, Project)?.Id, record.Id, StringComparison.Ordinal)
                || !Unchanged(folders, converted))
            {
                return Strings.FolderLinkChanged;
            }

            // Conversion already wrote this same file. Verify it below without replacing it.
            if (!converted && !FolderSeal.TryReplace(FileInFolder, expected: null, text, out var why))
            {
                return EntryNameSanitizer.SanitizeProse(why).Text;
            }

            if (Waiting.IsCancellationRequested || !SamePath() || !ReferenceEquals(vault, session.UnlockedFor(lifetime))
                || !Verified(FileInFolder, vault, record.Id, out var verified, text) || folders.Of(Folder) is not null || folders.Ignored is not null)
            {
                return UseText.FolderPermissionFailed(Strings.FolderLinkChanged);
            }

            return folders.TryAllow(Folder, verified!.ProjectId, verified.ShownText, session.Clock.GetUtcNow(), out why, automatic)
                ? null : UseText.FolderPermissionFailed(EntryNameSanitizer.SanitizeProse(why).Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or VaultException or ObjectDisposedException)
        {
            return Strings.FolderLinkChanged;
        }
    }

    private bool SamePath() =>
        Directory.Exists(Picked) && string.Equals(PathIdentity.Canonical(Picked), Folder, PathIdentity.Comparison);

    private bool IsFree() => !Path.Exists(FileInFolder.Path) && new FileInfo(FileInFolder.Path).LinkTarget is null;

    internal bool Unchanged(FolderAllowances folders, bool converted = false) =>
        !Waiting.IsCancellationRequested && SamePath() && FolderIdentity.Of(Folder) == Identity
        && (converted || IsFree()) && folders.Of(Folder) is null && folders.Ignored is null;

    internal static bool Verified(DiscoveredEnvFile reference, Vault vault, string recordId, out VerifiedEnvFile? verified, string? expected = null)
    {
        verified = null;

        return EnvFileDiscovery.TryRead(reference, out var bytes, out _)
            && (expected is null || bytes.AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(expected)))
            && SealedEnvFile.TryRead(bytes, out var file, out _) == SealedEnvFileRead.Read
            && file!.TryVerify(vault, out verified, out _) == EnvSealCheck.Verified
            && string.Equals(ProjectRecords.FindById(vault, verified!.ProjectId)?.Id, recordId, StringComparison.Ordinal);
    }
}
