using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One folder on the migration summary: the folder, what its row ends with, and a line under it, or none.</summary>
/// <param name="Folder">The folder, the home folder as <c>~</c>.</param>
/// <param name="End">The project or the reason, at the row's end.</param>
/// <param name="Helper">What to do next, under the folder, or null.</param>
/// <param name="Machine">The command in <paramref name="Helper"/>, set in the monospace, or null.</param>
internal sealed record MigrationSummaryRow(string Folder, string End, string? Helper, string? Machine = null)
{
    internal bool HasHelper => Helper is not null;
}

/// <summary>
/// What release 1.0.0's folder links became at a vault's first unlock, said once: the folders sealed and allowed, those that load dev
/// now in place of the stage they loaded, those left alone and why, and those waiting for another vault.
/// </summary>
/// <remarks>Not a prompt: nothing waits on it and no value moves, so it has no requester and no Deny.</remarks>
internal sealed class MigrationSummaryViewModel
{
    /// <param name="vault">The vault unlocked, as the app names it.</param>
    /// <param name="result">What the migration did.</param>
    internal MigrationSummaryViewModel(string vault, ProjectsJsonMigrationResult result)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(result);

        Line = UseText.MovedProjectFolders(vault);
        Sealed = [.. result.Sealed.Where(folder => folder.FormerStage is null).Select(folder => new MigrationSummaryRow(Shown(folder.Folder), End(folder), null))];
        NowDev = [.. result.Sealed.Where(folder => folder.FormerStage is not null).Select(folder => new MigrationSummaryRow(Shown(folder.Folder), End(folder), UseText.ItLoadedStage(Named(folder.FormerStage!)), $"keypaste stage {Named(folder.FormerStage!)}"))];
        Left = [.. result.Left.Select(folder => new MigrationSummaryRow(Shown(folder.Folder), Prose(folder.Why), null))];
        Waiting = [.. result.Waiting.Select(folder => new MigrationSummaryRow(Shown(folder.Folder), UseText.SealedWhenYouUnlock(Named(Path.GetFileNameWithoutExtension(folder.Vault))), null))];
        KeptNote = result.Renamed ? Strings.OldListStaysUntilNextRelease : string.Empty;
    }

    /// <summary>The line under the title, naming the vault.</summary>
    internal string Line { get; }

    internal IReadOnlyList<MigrationSummaryRow> Sealed { get; }

    internal IReadOnlyList<MigrationSummaryRow> NowDev { get; }

    internal IReadOnlyList<MigrationSummaryRow> Left { get; }

    internal IReadOnlyList<MigrationSummaryRow> Waiting { get; }

    internal string SealedHeading => UseText.SealedAndAllowed(Sealed.Count);

    internal string NowDevHeading => UseText.NowLoadsDev(NowDev.Count);

    internal string LeftHeading => UseText.LeftAlone(Left.Count);

    internal string WaitingHeading => UseText.Waiting(Waiting.Count);

    internal bool HasSealed => Sealed.Count > 0;

    internal bool HasNowDev => NowDev.Count > 0;

    internal bool HasLeft => Left.Count > 0;

    internal bool HasWaiting => Waiting.Count > 0;

    /// <summary>That <c>projects.json</c> is kept as <c>projects.json.1.0.0</c>, once it was renamed; empty otherwise.</summary>
    internal string KeptNote { get; }

    internal bool HasKeptNote => KeptNote.Length > 0;

    /// <summary>A sealed folder's row end: its project, then what changed in it.</summary>
    private static string End(MigratedFolder folder)
    {
        List<string> parts = [Named(folder.Project)];

        if (folder.HeaderAdded)
        {
            parts.Add(Strings.HeaderAdded);
        }

        if (folder.StageFreed)
        {
            parts.Add(Strings.StageNamedReferencesFollowTheStage);
        }

        if (folder.LoadedOnlyWhenChosen)
        {
            parts.Add(Strings.DidntLoadOnEntry);
        }

        return string.Join(" · ", parts);
    }

    private static string Shown(string folder) => Core.Approval.FolderAllowPrompt.ShownFolder(folder, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static string Named(string name) => Core.EntryNameSanitizer.Sanitize(name).Text;

    private static string Prose(string text) => Core.EntryNameSanitizer.SanitizeProse(text, 512).Text;
}
