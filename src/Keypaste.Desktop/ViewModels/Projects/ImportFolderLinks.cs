using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>The two permissions a first import can make, as shown in its review before converting.</summary>
internal sealed record ImportFolderLinks(ProjectFolderChoice Selected, string Source, FolderIdentity Identity, string? PreviousId, bool SourceAutomatic)
{
    internal bool SameFolder => string.Equals(Selected.Folder, Source, PathIdentity.Comparison);

    internal static ImportFolderLinks? Review(AppVaultSession session, ProjectFolderChoice selected, string source)
    {
        using var read = session.Read();

        try
        {
            if (read.Vault is not { } vault || session.FoldersOf(vault) is not { } folders || !selected.Matches(vault)
                || !selected.Unchanged(folders) || !Directory.Exists(source))
            {
                return null;
            }

            var canonical = PathIdentity.Canonical(source);
            var previous = folders.Of(canonical);

            // Converting a different directory cannot replace another project's permission there.
            return folders.Ignored is not null || FolderIdentity.Of(canonical) is not { } identity || (previous is not null && (selected.RecordId is null || !folders.Allows(canonical, selected.RecordId)))
                ? null : new ImportFolderLinks(selected, canonical, identity, previous?.ProjectId, previous?.AutomaticLoading ?? true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or VaultException)
        {
            return null;
        }
    }

    internal bool StillReviewed(string folder, FolderAllowances folders)
    {
        try
        {
            var current = folders.Of(Source);
            return !Selected.Waiting.IsCancellationRequested && Directory.Exists(folder) && string.Equals(Source, PathIdentity.Canonical(folder), PathIdentity.Comparison)
                && Identity == FolderIdentity.Of(Source) && folders.Ignored is null
                && string.Equals(current?.ProjectId, PreviousId, StringComparison.Ordinal) && (current?.AutomaticLoading ?? true) == SourceAutomatic;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal string Outcome(AppVaultSession session, string? recordId)
    {
        using var read = session.Read();
        var folders = read.Vault is { } vault ? session.FoldersOf(vault) : null;
        var chosen = State(Selected.Folder);
        return SameFolder ? chosen : $"{chosen} {State(Source)}";

        string State(string folder)
        {
            var reference = new DiscoveredEnvFile(folder, Path.Combine(folder, EnvReferenceFile.FileName));
            var linked = read.Vault is { } open && recordId is not null && folders?.Allows(folder, recordId) == true
                && ProjectFolderChoice.Verified(reference, open, recordId, out _);
            return UseText.FolderLinkStatus(ProjectFolderViewModel.ShownPath(folder), linked);
        }
    }
}
