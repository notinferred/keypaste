using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// A project's seal on this computer: the folders this computer allowed, each with Remove, and Rotate seal key, which seals again
/// the allowed folders whose files still hold the copy last verified here and leaves the others to ask at their next run.
/// </summary>
/// <remarks>Every vault change goes through the session's save before a file names the key, so no file is sealed under a key the vault did not keep.</remarks>
internal sealed partial class ProjectSealViewModel : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    internal ProjectSealViewModel(AppVaultSession session, string project, Action<string?> report, Action<string?, ToastTone> announce)
    {
        _session = session;
        Project = project;
        _report = report;
        _announce = announce;
        BeginRotateCommand = new RelayCommand(() => IsConfirmingRotate = true, () => !IsConfirmingRotate);
        CancelRotateCommand = new RelayCommand(() => IsConfirmingRotate = false);
        RotateCommand = new AsyncRelayCommand(RotateAsync, () => IsConfirmingRotate);
    }

    internal string Project { get; }

    internal Func<bool> ShellHookNeedsLink { get; set; } = () => false;

    /// <summary>The folders this computer allowed to use the project.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<AllowedFolderRow> AllowedFolders { get; private set; } = [];

    internal bool HasAllowedFolders => AllowedFolders.Count > 0;

    /// <summary>Whether Rotate seal key waits for the person to confirm it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginRotateCommand), nameof(RotateCommand))]
    internal partial bool IsConfirmingRotate { get; private set; }

    internal RelayCommand BeginRotateCommand { get; }

    internal RelayCommand CancelRotateCommand { get; }

    internal AsyncRelayCommand RotateCommand { get; }

    /// <summary>Reads the allowed folders again.</summary>
    internal void Refresh()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            AllowedFolders = [];
            IsConfirmingRotate = false;
            OnPropertyChanged(nameof(HasAllowedFolders));
            return;
        }

        var record = ProjectRecords.Find(vault, Project);
        AllowedFolders = record is null || _session.Lifetime is not { } lifetime || _session.FoldersOf(vault) is not { } folders
            ? []
            : [.. folders.All().Where(allow => Names(vault, allow, record)).Select(allow => new AllowedFolderRow(
                allow.Folder, allow.AutomaticLoading, () => Remove(lifetime, allow),
                enabled => SetAutomaticLoadingAsync(lifetime, allow.Folder, record.Id, enabled), () => ShellHookNeedsLink()))];
        OnPropertyChanged(nameof(HasAllowedFolders));
    }

    /// <summary>
    /// Gives the project a new seal key, saved, then seals again each allowed folder whose file still holds exactly the copy last
    /// verified on this computer; any other file, one a former holder of the old key sealed included, is left to ask Seal again.
    /// </summary>
    internal async Task RotateAsync()
    {
        IsConfirmingRotate = false;
        SealKeyRotation rotation;

        using (var read = _session.Read())
        {
            if (read.Vault is not { } vault || ProjectRecords.Find(vault, Project) is null)
            {
                _report("The vault is locked. Unlock it, then try again.");
                return;
            }

            rotation = SealKeyRotation.Plan(vault, Project, _session.FoldersOf(vault)?.All() ?? []);
        }

        var rotated = await _session.WriteAsync(vault => ProjectSealKey.Rotate(vault, Project), update => update.Changed).ConfigureAwait(true);

        if (rotated.Outcome != WriteOutcome.Saved || rotated.Value?.Key is null)
        {
            _report($"The seal key was not rotated{(rotated.Why is { } why ? $": {why}" : string.Empty)}.");
            return;
        }

        var resealed = 0;

        using (var read = _session.Read())
        {
            if (read.Vault is { } vault)
            {
                resealed = rotation.Reseal(vault, _session.FoldersOf(vault), _session.Clock.GetUtcNow()).Count;
            }
        }

        _report(rotation.Left.Count == 0 ? null : $"These folders ask to be sealed again: {string.Join(", ", rotation.Left.Select(ProjectFolderViewModel.ShownPath))}.");
        _announce(
            $"Rotated the seal key of {EntryNameSanitizer.Sanitize(Project).Text}. Sealed {UseText.Folders(resealed)} again on this computer.",
            ToastTone.Success);
        Refresh();
    }

    private async Task<bool> SetAutomaticLoadingAsync(SessionLifetime lifetime, string folder, string projectId, bool enabled)
    {
        var session = _session;
        var project = Project;
        var problem = await session.WritingAsync(() =>
        {
            using var read = session.Read();

            if (read.Vault is not { } vault || !ReferenceEquals(vault, session.UnlockedFor(lifetime)) || session.FoldersFor(lifetime) is not { } folders
                || !string.Equals(ProjectRecords.Find(vault, project)?.Id, projectId, StringComparison.Ordinal)
                || !string.Equals(PathIdentity.Canonical(folder), folder, PathIdentity.Comparison))
            {
                return Strings.FolderLinkChanged;
            }

            return folders.TrySetAutomaticLoading(folder, projectId, enabled, out var why) ? null : why;
        }).ConfigureAwait(true);

        if (!lifetime.IsLive)
        {
            return false;
        }

        _report(problem);

        if (problem is not null)
        {
            Refresh();
        }

        return problem is null;
    }

    private void Remove(SessionLifetime lifetime, FolderAllowance selected)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || !ReferenceEquals(vault, _session.UnlockedFor(lifetime)) || _session.FoldersFor(lifetime) is not { } folders
            || ProjectRecords.Find(vault, Project) is not { } record || !Names(vault, selected, record))
        {
            _report(Strings.FolderLinkChanged);
            return;
        }

        _report(folders.TryRemove(selected, out var problem) ? null : problem);
        Refresh();
    }

    /// <summary>Every folder's link to the project, read before the project is deleted, since no ID leads to it afterwards.</summary>
    internal IReadOnlyList<FolderAllowance> Links()
    {
        using var read = _session.Read();

        return read.Vault is { } vault && _session.FoldersOf(vault) is { } folders && ProjectRecords.Find(vault, Project) is { } record
            ? [.. folders.All().Where(allow => Names(vault, allow, record))]
            : [];
    }

    /// <summary>Removes the links a deleted project had.</summary>
    /// <param name="links">What <see cref="Links"/> read.</param>
    /// <returns>Why one was left, or null.</returns>
    internal string? RemoveAll(IReadOnlyList<FolderAllowance> links)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || _session.FoldersOf(vault) is not { } folders)
        {
            return null;
        }

        string? left = null;

        foreach (var allow in links)
        {
            left = folders.TryRemove(allow, out var problem) ? left : problem;
        }

        return left;
    }

    /// <summary>Whether an allow names this project, by any of its records' IDs.</summary>
    private static bool Names(Vault vault, FolderAllowance allow, ProjectRecord record) =>
        ProjectRecords.FindById(vault, allow.ProjectId) is { } named && string.Equals(named.Id, record.Id, StringComparison.Ordinal);
}
