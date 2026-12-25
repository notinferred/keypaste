using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// A project's seal on this computer: the folders this computer allowed, and Rotate seal key, which seals again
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
        RotateCommand = new AsyncRelayCommand(RotateAsync, () => IsConfirmingRotate);
        CancelRotateCommand = SheetCancel.Of(() => IsConfirmingRotate = false, RotateCommand);
    }

    internal string Project { get; }

    /// <summary>What this computer allowed the project's folders.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<FolderAllowance> Allowed { get; private set; } = [];

    /// <summary>The folders this computer allowed to use the project.</summary>
    internal IReadOnlyList<string> Folders => [.. Allowed.Select(allow => allow.Folder)];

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
            Allowed = [];
            IsConfirmingRotate = false;
            return;
        }

        IReadOnlyList<FolderAllowance> now = ProjectRecords.Find(vault, Project) is { } record && _session.FoldersOf(vault) is { } folders
            ? [.. folders.All().Where(allow => Names(vault, allow, record))]
            : [];

        if (!now.SequenceEqual(Allowed))
        {
            Allowed = now;
        }
    }

    /// <summary>Takes back what this computer allowed folders of the project.</summary>
    /// <returns>Why one was left, or null.</returns>
    internal Task<string?> TakeBackAsync(IReadOnlyList<FolderAllowance> allowed) => ChangeAsync(allowed, (folders, allow) =>
        folders.TryRemove(allow, out var problem) ? null : problem);

    /// <summary>Allows folders again just as they were allowed before.</summary>
    /// <returns>Why one was not, or null.</returns>
    internal Task<string?> GiveBackAsync(IReadOnlyList<FolderAllowance> allowed) => ChangeAsync(allowed, (folders, allow) =>
        !string.Equals(PathIdentity.Canonical(allow.Folder), allow.Folder, PathIdentity.Comparison) ? Strings.FolderLinkChanged
        : folders.TryAllow(allow.Folder, allow.ProjectId, allow.VerifiedCopy, allow.VerifiedAt, out var problem, allow.AutomaticLoading) ? null
        : problem);

    private async Task<string?> ChangeAsync(IReadOnlyList<FolderAllowance> allowed, Func<FolderAllowances, FolderAllowance, string?> change)
    {
        if (allowed.Count == 0)
        {
            return null;
        }

        if (_session.Lifetime is not { } lifetime)
        {
            return Strings.FolderLinkChanged;
        }

        var problem = await _session.WritingAsync(() =>
        {
            using var read = _session.Read();

            if (read.Vault is null || _session.FoldersFor(lifetime) is not { } folders)
            {
                return Strings.FolderLinkChanged;
            }

            string? left = null;

            foreach (var allow in allowed)
            {
                left = change(folders, allow) ?? left;
            }

            return left;
        }).ConfigureAwait(true);

        Refresh();
        return problem;
    }

    /// <summary>
    /// Gives the project a new seal key, saved, then seals again each allowed folder whose file still holds exactly the copy last
    /// verified on this computer; any other file, one a former holder of the old key sealed included, is left to ask Seal again.
    /// </summary>
    internal async Task RotateAsync()
    {
        try
        {
            await SealAgainAsync().ConfigureAwait(true);
        }
        finally
        {
            IsConfirmingRotate = false;
        }
    }

    private async Task SealAgainAsync()
    {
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

        _report(rotation.Left.Count == 0 ? null : $"These folders ask to be sealed again: {string.Join(", ", rotation.Left.Select(ShownPath.Of))}.");
        _announce(
            $"Rotated the seal key of {EntryNameSanitizer.Sanitize(Project).Text}. Sealed {UseText.Folders(resealed)} again on this computer.",
            ToastTone.Success);
        Refresh();
    }

    /// <summary>Removes every folder's link to the project, as deleting it does.</summary>
    /// <returns>Why one was left, or null.</returns>
    internal string? RemoveAll()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || _session.FoldersOf(vault) is not { } folders || ProjectRecords.Find(vault, Project) is not { } record)
        {
            return null;
        }

        string? left = null;

        foreach (var allow in folders.All().Where(allow => Names(vault, allow, record)))
        {
            left = folders.TryRemove(allow, out var problem) ? left : problem;
        }

        return left;
    }

    /// <summary>Whether an allow names this project, by any of its records' IDs.</summary>
    private static bool Names(Vault vault, FolderAllowance allow, ProjectRecord record) =>
        ProjectRecords.FindById(vault, allow.ProjectId) is { } named && string.Equals(named.Id, record.Id, StringComparison.Ordinal);
}
