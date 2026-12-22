using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// A project's seal on this computer: whether its folder's <c>.env.keypaste</c> holds its seal, Seal or Seal again after the person
/// reads the file against the copy last verified here, the folders this computer allowed with Remove, and Rotate seal key, which
/// seals again the allowed folders whose files still hold that verified copy and leaves the others to ask.
/// </summary>
/// <remarks>Every vault change goes through the session's save before a file names the key, so no file is sealed under a key the vault did not keep.</remarks>
internal sealed partial class ProjectSealViewModel : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly Func<string?> _referencePath;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Func<Func<FileSealPrompt, Task<bool>>?> _askSeal;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="referencePath">The project's folder's <c>.env.keypaste</c> on this computer, or null.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    /// <param name="askSeal">Shows a comparison in the app's seal window and answers whether the person sealed, or gives null while the app is not answering.</param>
    internal ProjectSealViewModel(AppVaultSession session, string project, Func<string?> referencePath, Action<string?> report, Action<string?, ToastTone> announce, Func<Func<FileSealPrompt, Task<bool>>?> askSeal)
    {
        _session = session;
        Project = project;
        _referencePath = referencePath;
        _report = report;
        _announce = announce;
        _askSeal = askSeal;
        SealCommand = new AsyncRelayCommand(SealAsync, () => OffersSeal);
        BeginRotateCommand = new RelayCommand(() => IsConfirmingRotate = true, () => !IsConfirmingRotate);
        CancelRotateCommand = new RelayCommand(() => IsConfirmingRotate = false);
        RotateCommand = new AsyncRelayCommand(RotateAsync, () => IsConfirmingRotate);
    }

    internal string Project { get; }

    internal Func<bool> ShellHookNeedsLink { get; set; } = () => false;

    /// <summary>What the folder's file is now: sealed, changed, unsealed, or missing.</summary>
    [ObservableProperty]
    internal partial string FileState { get; private set; } = string.Empty;

    /// <summary>Whether Seal or Seal again is offered for the folder's file.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SealCommand))]
    internal partial bool OffersSeal { get; private set; }

    /// <summary>The seal button: Seal for a file with no seal, Seal again for one whose seal fails.</summary>
    [ObservableProperty]
    internal partial string SealLabel { get; private set; } = "Seal again";

    /// <summary>The folders this computer allowed to use the project.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<AllowedFolderRow> AllowedFolders { get; private set; } = [];

    internal bool HasAllowedFolders => AllowedFolders.Count > 0;

    /// <summary>Whether Rotate seal key waits for the person to confirm it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginRotateCommand), nameof(RotateCommand))]
    internal partial bool IsConfirmingRotate { get; private set; }

    internal AsyncRelayCommand SealCommand { get; }

    internal RelayCommand BeginRotateCommand { get; }

    internal RelayCommand CancelRotateCommand { get; }

    internal AsyncRelayCommand RotateCommand { get; }

    /// <summary>Reads the folder's file and the allowed folders again.</summary>
    internal void Refresh()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            FileState = string.Empty;
            OffersSeal = false;
            AllowedFolders = [];
            OnPropertyChanged(nameof(HasAllowedFolders));
            return;
        }

        (FileState, OffersSeal, SealLabel) = StateOf(vault);
        var record = ProjectRecords.Find(vault, Project);
        AllowedFolders = record is null || _session.Lifetime is not { } lifetime || _session.FoldersOf(vault) is not { } folders
            ? []
            : [.. folders.All().Where(allow => Names(vault, allow, record)).Select(allow => new AllowedFolderRow(
                allow.Folder, allow.AutomaticLoading, () => Remove(lifetime, allow),
                enabled => SetAutomaticLoadingAsync(lifetime, allow.Folder, record.Id, enabled), () => ShellHookNeedsLink()))];
        OnPropertyChanged(nameof(HasAllowedFolders));
    }

    /// <summary>
    /// Shows the folder's file against the copy last verified here, in the same window a run's changed file opens, and only at the
    /// person's Seal or Seal again seals it as it is and records this computer's Yes for the folder.
    /// </summary>
    internal async Task SealAsync()
    {
        if (_referencePath() is not { } path)
        {
            return;
        }

        var found = new DiscoveredEnvFile(Path.GetDirectoryName(path)!, path);

        if (!EnvFileDiscovery.TryRead(found, out var bytes, out var problem))
        {
            _report(problem);
            return;
        }

        if (_askSeal() is not { } ask)
        {
            _report("The keypaste app is not answering for this vault, so the file was not sealed. Unlock the vault, then try again.");
            return;
        }

        if (Comparison(found, bytes) is not { } prompt)
        {
            return;
        }

        if (!await ask(prompt).ConfigureAwait(true) || !prompt.CanSeal)
        {
            return;
        }

        var (refused, sealedText, verified) = await SealedAsync(bytes).ConfigureAwait(true);

        if (refused is not null)
        {
            _report(refused);
            return;
        }

        if (!sealedText.Sealed || sealedText.VaultChanged)
        {
            _report($"{EnvReferenceFile.FileName} was not sealed: {(sealedText.Sealed ? "the project's seal key is not saved" : sealedText.Problem.TrimEnd('.'))}.");
            return;
        }

        // Written only while the file still holds the bytes the person was shown.
        if (!FolderSeal.TryReplace(found, bytes, sealedText.Text, out problem))
        {
            _report(problem);
            return;
        }

        if (Allow(found.Folder, verified) is { } notAllowed)
        {
            _report($"{EnvReferenceFile.FileName} was sealed, but this computer's Yes for the folder was not recorded: {notAllowed.TrimEnd('.')}. Seal again to record it.");
            Refresh();
            return;
        }

        _report(null);
        _announce($"Sealed {EnvReferenceFile.FileName} in {ProjectFolderViewModel.ShownPath(found.Folder)}.", ToastTone.Success);
        Refresh();
    }

    /// <summary>The file compared with the copy last verified here, or null with the problem reported; a file with no project line is compared whole.</summary>
    private FileSealPrompt? Comparison(DiscoveredEnvFile found, byte[] bytes)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return null;
        }

        var previous = _session.FoldersOf(vault)?.Of(found.Folder);

        switch (SealedEnvFile.TryRead(bytes, out var file, out var problem))
        {
            case SealedEnvFileRead.Refused:
                _report($"{EnvReferenceFile.FileName} cannot be used: {problem}.");
                return null;

            // Shown as Seal will write it, project line first, since that and not the file on disk is what gets sealed.
            case SealedEnvFileRead.NoHeader:
                var adopted = FolderSeal.Adoption(vault, bytes, Project);

                if (adopted.Text is null)
                {
                    _report($"{EnvReferenceFile.FileName} cannot be sealed: {adopted.Problem.TrimEnd('.')}.");
                    return null;
                }

                return FileSealPrompt.For(found.Folder, Project, adopted.Text, null, previous?.VerifiedCopy, previous?.VerifiedAt, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) with
                {
                    Rewritten = adopted.Rewrites.Sentence,
                };

            default:
                return FileSealPrompt.For(found.Folder, Project, file!.ShownText, file.SealLine, previous?.VerifiedCopy, previous?.VerifiedAt, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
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
            _report($"The seal key was not rotated{(rotated.Reason is { } why ? $": {why.TrimEnd('.')}" : string.Empty)}.");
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

    /// <summary>Makes and saves the project's seal key when it has none yet, and seals the file under the key it saved, in the same write.</summary>
    /// <returns>Why the key could not be saved, or the sealed text.</returns>
    private async Task<(string? Refused, FolderSealText Text, VerifiedEnvFile? Verified)> SealedAsync(byte[] bytes)
    {
        var project = Project;
        var keyed = await _session.WriteAsync(
            vault =>
            {
                var key = ProjectSealKey.Ensure(vault, project);
                var text = FolderSeal.Reseal(vault, bytes, project);
                return (Key: key, Text: text, Verified: text is { Sealed: true, Text: { } sealedText } ? Verified(vault, sealedText) : null);
            },
            sealing => sealing.Key.Changed).ConfigureAwait(true);

        return keyed.Outcome switch
        {
            WriteOutcome.Saved or WriteOutcome.NothingToSave => (null, keyed.Value.Text, keyed.Value.Verified),
            WriteOutcome.Locked => ("The vault is locked. Unlock it, then try again.", default!, null),
            _ => ($"The project's seal key could not be saved{(keyed.Reason is { } why ? $": {why.TrimEnd('.')}" : string.Empty)}.", default!, null),
        };
    }

    private (string State, bool Offers, string Label) StateOf(Core.Vault vault)
    {
        if (_referencePath() is not { } path)
        {
            return (string.Empty, false, "Seal again");
        }

        var found = new DiscoveredEnvFile(Path.GetDirectoryName(path)!, path);

        if (!File.Exists(path) && new FileInfo(path).LinkTarget is null)
        {
            return ($"No {EnvReferenceFile.FileName} in this folder.", false, "Seal");
        }

        if (!EnvFileDiscovery.TryRead(found, out var bytes, out var problem))
        {
            return (problem, false, "Seal again");
        }

        return SealedEnvFile.TryRead(bytes, out var file, out problem) switch
        {
            SealedEnvFileRead.NoHeader => ($"{EnvReferenceFile.FileName} has no seal and names no project yet.", true, "Seal"),
            SealedEnvFileRead.Refused => ($"{EnvReferenceFile.FileName} cannot be used: {problem}", false, "Seal again"),
            _ => file!.TryVerify(vault, out _, out problem) switch
            {
                EnvSealCheck.Verified => ($"{EnvReferenceFile.FileName} is sealed.", false, "Seal again"),
                EnvSealCheck.Unsealed => ($"{EnvReferenceFile.FileName} has no seal, so runs and the shell hook use nothing from it.", true, "Seal"),
                EnvSealCheck.Broken or EnvSealCheck.OtherKey => ($"{EnvReferenceFile.FileName} changed since it was sealed, so runs and the shell hook use nothing from it.", true, "Seal again"),
                _ => ($"{EnvReferenceFile.FileName} cannot be used: {problem}", false, "Seal again"),
            },
        };
    }

    // Records this computer's Yes for the folder with the file the seal's write verified; why it was not, or null.
    private string? Allow(string folder, VerifiedEnvFile? verified)
    {
        if (verified is null)
        {
            return "the sealed file could not be verified";
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault || _session.FoldersOf(vault) is not { } folders)
        {
            return "the vault locked";
        }

        return folders.TryAllow(folder, verified.ProjectId, verified.ShownText, _session.Clock.GetUtcNow(), out var problem) ? null : problem;
    }

    private static VerifiedEnvFile? Verified(Core.Vault vault, string text) =>
        SealedEnvFile.TryRead(System.Text.Encoding.UTF8.GetBytes(text), out var file, out _) == SealedEnvFileRead.Read
        && file!.TryVerify(vault, out var verified, out _) == EnvSealCheck.Verified
            ? verified
            : null;

    /// <summary>Whether an allow names this project, by any of its records' IDs.</summary>
    private static bool Names(Core.Vault vault, FolderAllowance allow, ProjectRecord record) =>
        ProjectRecords.FindById(vault, allow.ProjectId) is { } named && string.Equals(named.Id, record.Id, StringComparison.Ordinal);
}
