using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// Copy ▾ on a project: the selected stage as a <c>.env</c> of values, its <c>kp://</c> references, or the run command
/// for a terminal; and Export .env.keypaste, which writes the project's sealed file to a folder.
/// </summary>
/// <remarks>
/// Values leave through the clipboard that clears itself and carries the secret markers, all or nothing as
/// <c>project export --reveal</c> writes them (<see cref="EnvDotEnvCopy"/>), and a protected stage asks first. References and
/// the run command hold no value, so they are copied plainly and stay.
/// </remarks>
internal sealed partial class EnvCopyMenu : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Func<string> _stage;
    private readonly Func<string?> _folder;

    private IReadOnlyList<string> _referenceKeys = [];
    private IReadOnlyDictionary<string, string> _referenceIds = new Dictionary<string, string>(StringComparer.Ordinal);
    private (string Id, string? KeyId)? _sealing;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="clipboard">The clipboard copies go through.</param>
    /// <param name="project">The project's name, as the vault holds it.</param>
    /// <param name="stage">The stage the project shows.</param>
    /// <param name="folder">The project's folder on this computer, where a save dialog starts, or null.</param>
    /// <param name="picker">Where a save dialog comes from, or null where there is none.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    internal EnvCopyMenu(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string project,
        Func<string> stage,
        Func<string?> folder,
        IVaultFilePicker? picker,
        Action<string?> report,
        Action<string?, ToastTone> announce)
    {
        _session = session;
        _clipboard = clipboard;
        Project = project;
        _stage = stage;
        _folder = folder;
        _picker = picker;
        _report = report;
        _announce = announce;

        ExportReferencesCommand = new AsyncRelayCommand(ExportReferencesAsync, () => _picker is not null);
        CopyDotEnvCommand = new AsyncRelayCommand(CopyDotEnvAsync, () => HasVariables && !IsConfirmingCopy);
        ConfirmCopyCommand = new AsyncRelayCommand(ConfirmCopyAsync, () => IsConfirmingCopy);
        CancelCopyCommand = new RelayCommand(() => IsConfirmingCopy = false, () => IsConfirmingCopy);
        CopyReferencesCommand = new AsyncRelayCommand(CopyReferencesAsync, () => HasVariables);
    }

    /// <summary>Whether the stage has a variable to copy.</summary>
    internal bool HasVariables => _referenceKeys.Count > 0;

    /// <summary>Copy as .env: the stage's values through the clipboard that clears itself, after asking for a protected stage.</summary>
    internal AsyncRelayCommand CopyDotEnvCommand { get; }

    /// <summary>Copies the protected stage's values the question asked about.</summary>
    internal AsyncRelayCommand ConfirmCopyCommand { get; }

    internal RelayCommand CancelCopyCommand { get; }

    /// <summary>Copy references: the stage's <c>kp://</c> lines, which hold no value.</summary>
    internal AsyncRelayCommand CopyReferencesCommand { get; }

    /// <summary>Whether Copy as .env waits for the person to confirm a protected stage.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyQuestion), nameof(CopyNote), nameof(CopyAction))]
    [NotifyCanExecuteChangedFor(nameof(CopyDotEnvCommand), nameof(ConfirmCopyCommand), nameof(CancelCopyCommand))]
    internal partial bool IsConfirmingCopy { get; private set; }

    /// <summary>What the confirmation asks, naming the stage and how many values leave.</summary>
    internal string CopyQuestion => UseText.CopyProtected(EntryNameSanitizer.Sanitize(_stage()).Text, _referenceKeys.Count);

    /// <summary>The note under the question: the stage is protected, and the clipboard clears.</summary>
    internal string CopyNote => UseText.ProtectedClipboardClears(EntryNameSanitizer.Sanitize(_stage()).Text);

    /// <summary>The button that copies, naming how many values leave.</summary>
    internal string CopyAction => UseText.CopyValues(_referenceKeys.Count);

    private string Project { get; }

    private string DisplayName => EntryNameSanitizer.Sanitize(Project).Text;

    /// <summary>Whether another open vault has a project of this name, which <see cref="RunCommand"/> then names its vault for.</summary>
    internal Func<string, bool> ProjectElsewhere { get; set; } = static _ => false;

    /// <summary>Told once <see cref="RunCommand"/> is copied, so the window can offer to link the <c>keypaste</c> it runs; none tells nobody.</summary>
    internal Action? RunCommandCopied { get; set; }

    /// <summary>The command that injects the selected stage, for the copy helper and the card, or null when the vault's path or the project's name gets none.</summary>
    /// <remarks>
    /// It names the project and the stage, so it runs from any directory and not only the project's folder, and the vault
    /// where <see cref="CopiedRunCommand.NamesVault"/> says a terminal needs it; the command is <c>npm start</c>, to edit.
    /// </remarks>
    internal string? RunCommand => _session.VaultPath is { } vault
        ? CopiedRunCommand.For(CopiedRunCommand.NamesVault(vault, _session.Home, ProjectElsewhere(Project)) ? vault : null, Project, _stage(), "npm start")
        : null;

    /// <summary>Whether the card offers <see cref="RunCommand"/>, which a vault path or a name a terminal could run never gets.</summary>
    internal bool HasRunCommand => RunCommand is not null;

    /// <summary>What the card says in place of <see cref="RunCommand"/> when it offers none, or empty.</summary>
    internal string RunCommandNote =>
        HasRunCommand ? string.Empty
        : CopiedRunCommand.IsCopyable(Project, OperatingSystem.IsWindows()) ? CopiedRunCommand.NoCommandForVaultNote
        : CopiedRunCommand.NoCommandNote;

    /// <summary>
    /// The <c>.env.keypaste</c> Export writes: the project's header and its seal, which load the stage chosen at run time, safe to
    /// commit; before the project's first seal its key and MAC are not known yet.
    /// </summary>
    internal string ReferencePreview => _sealing is { } sealing
        ? $"{SealedEnvFile.Header(Project, sealing.Id)}\n{EnvSeal.Prefix} {EnvSeal.Version} {sealing.KeyId ?? "<key ID>"} …\n"
        : $"{SealedEnvFile.Header(Project, "<project ID>")}\n{EnvSeal.Prefix} sealed when written\n";

    /// <summary>The stage's variables as references that follow the stage a run chooses, each with its ID; no value and no stage.</summary>
    internal string ReferenceLines => string.Concat(_referenceKeys.Select(key =>
        $"{key}={KpReferences.WithId(KpReferences.For(Project, key), _referenceIds.GetValueOrDefault(key))}\n"));

    /// <summary>Asks where to save <see cref="ReferencePreview"/> and writes it there.</summary>
    internal AsyncRelayCommand ExportReferencesCommand { get; }

    /// <summary>Takes the selected stage's keys, and the IDs its project's record gives them, after the project reads them again.</summary>
    internal void Refresh(IReadOnlyList<string> referenceKeys, IReadOnlyDictionary<string, string>? ids = null)
    {
        _referenceKeys = referenceKeys;
        _referenceIds = ids ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _sealing = _session.Read(vault => ProjectRecords.Find(vault, Project) is { } record ? (record.Id, ProjectSealKey.Current(vault, record)?.Id) : ((string, string?)?)null, null);
        IsConfirmingCopy = false;
        OnPropertyChanged(nameof(ReferencePreview));
        OnPropertyChanged(nameof(HasVariables));
        CopyDotEnvCommand.NotifyCanExecuteChanged();
        CopyReferencesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Says that the stage changed what the menu copies.</summary>
    internal void Changed()
    {
        OnPropertyChanged(nameof(RunCommand));
        OnPropertyChanged(nameof(HasRunCommand));
        OnPropertyChanged(nameof(RunCommandNote));
        OnPropertyChanged(nameof(ReferencePreview));
        CopyRunCommandCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Writes <see cref="ReferencePreview"/> to a file, never a value.</summary>
    /// <param name="path">The file.</param>
    /// <param name="replace">Whether an existing file may be replaced.</param>
    /// <returns>What happened, in a sentence the screen shows.</returns>
    internal async Task<string> ExportReferencesToAsync(string path, bool replace = false) => (await ExportAsync(path, replace).ConfigureAwait(true)).Message;

    private async Task<(string Message, bool Written)> ExportAsync(string path, bool replace)
    {
        ArgumentNullException.ThrowIfNull(path);
        await GiveIdsAsync().ConfigureAwait(true);

        // The seal key is made and saved before the file names it, so no file is sealed under a key the vault did not keep.
        var project = Project;
        var keyed = await _session.WriteAsync(vault => ProjectSealKey.Ensure(vault, project), update => update.Changed).ConfigureAwait(true);

        if (keyed.Outcome is not (WriteOutcome.Saved or WriteOutcome.NothingToSave))
        {
            return ($"The project's seal key could not be saved{(keyed.Reason is { } why ? $": {why.TrimEnd('.')}" : string.Empty)}. Nothing was written.", false);
        }

        return Written(path, replace);
    }

    private (string Message, bool Written) Written(string path, bool replace)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return ("The vault is locked. Unlock it, then try again.", false);
        }

        var target = Path.GetFullPath(path);
        var overVault = $"{target} is a vault, so nothing was written. Choose another file.";

        if (VaultOverwriteRule.Check(vault.Path, target) != VaultOverwrite.None)
        {
            return (overVault, false);
        }

        if (File.Exists(target) && !replace)
        {
            return ($"{target} already exists, so nothing was written. Replace it to overwrite it.", false);
        }

        var stage = _stage();
        var export = EnvReferenceExport.Run(vault, Project, stage, target, replace);
        var written = export.Outcome == EnvReferenceExportOutcome.Written;

        if (written)
        {
            AllowFolder(vault, target, export.Text);
            Refresh(_referenceKeys, _referenceIds);
        }

        return (export.Outcome switch
        {
            EnvReferenceExportOutcome.Written =>
                $"Wrote the sealed .env.keypaste for {DisplayName} to {target}. It loads the stage chosen at run time, holds no value and is safe to commit.",
            EnvReferenceExportOutcome.NoProject or EnvReferenceExportOutcome.NoProfile =>
                $"{DisplayName}/{stage} has no variables yet, so nothing was written.",
            EnvReferenceExportOutcome.Refused =>
                $"{EntryNameSanitizer.SanitizeProse(export.Problem, 1024).Text.TrimEnd('.')}. Nothing was written. Correct that, then export again.",
            EnvReferenceExportOutcome.OverVault => overVault,
            _ => $"{target} could not be written: {export.Problem?.TrimEnd('.')}. Choose another place.",
        }, written);
    }

    private async Task ExportReferencesAsync()
    {
        if (_picker is null || await _picker.PickReferenceFileAsync(EnvReferenceFile.FileName, _folder()).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        // The save dialog has already asked before replacing a file, so its answer is the person's.
        var (message, written) = await ExportAsync(path, replace: true).ConfigureAwait(true);

        if (written)
        {
            _report(null);
            _announce(message, ToastTone.Success);
        }
        else
        {
            _report(message);
        }
    }

    private async Task CopyDotEnvAsync()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        if (EnvDotEnvCopy.AsksFirst(vault, Project, _stage()))
        {
            IsConfirmingCopy = true;
            return;
        }

        await CopyValuesAsync().ConfigureAwait(true);
    }

    private async Task ConfirmCopyAsync()
    {
        IsConfirmingCopy = false;
        await CopyValuesAsync().ConfigureAwait(true);
    }

    private async Task CopyValuesAsync()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var stage = _stage();
        using var copy = EnvDotEnvCopy.Format(vault, Project, stage, _session.Clock);

        if (copy.Text is not { } text)
        {
            _report(DisplayTextSanitizer.Sanitize($"Nothing was copied: {copy.Refusal?.TrimEnd('.')}. Correct that, then copy again.", 2048).Text);
            return;
        }

        _report(null);
        var landed = _clipboard.Landings;
        await _clipboard.CopyAsync(new string(text.Value), $"{DisplayName}/{EntryNameSanitizer.Sanitize(stage).Text} .env").ConfigureAwait(true);

        // A use of each item a value came from.
        if (_clipboard.Landings > landed)
        {
            foreach (var item in copy.Items)
            {
                _session.CountUse(item);
            }
        }
    }

    private async Task CopyReferencesAsync()
    {
        _report(null);
        await GiveIdsAsync().ConfigureAwait(true);
        await _clipboard.CopyPlainAsync(ReferenceLines, $"{DisplayName} references").ConfigureAwait(true);
    }

    /// <summary>Records this computer's Yes for the folder a <c>.env.keypaste</c> was exported into, since the person made it here.</summary>
    private void AllowFolder(Core.Vault vault, string target, string text)
    {
        if (!string.Equals(Path.GetFileName(target), EnvReferenceFile.FileName, StringComparison.Ordinal)
            || _session.FoldersOf(vault) is not { } folders
            || SealedEnvFile.TryRead(System.Text.Encoding.UTF8.GetBytes(text), out var file, out _) != SealedEnvFileRead.Read
            || file!.TryVerify(vault, out var verified, out _) != EnvSealCheck.Verified)
        {
            return;
        }

        folders.TryAllow(Path.GetDirectoryName(target)!, verified!.ProjectId, verified.ShownText, _session.Clock.GetUtcNow(), out _);
    }

    /// <summary>
    /// Gives the project and its variables their IDs where its record has none, saved before a reference leaves, so the reference
    /// still finds its variable after a rename. A save that fails leaves the IDs in the open vault, which the next save writes.
    /// </summary>
    private async Task GiveIdsAsync()
    {
        var project = Project;
        await _session.WriteAsync(vault => ProjectRecords.Ensure(vault, project), update => update.Changed).ConfigureAwait(true);

        using (var read = _session.Read())
        {
            if (read.Vault is { } vault)
            {
                _referenceIds = ProjectRecords.IdsOf(vault, Project, EnvResolution.List(vault, Project, _stage()).Sources);
            }
        }

        OnPropertyChanged(nameof(ReferencePreview));
    }

    [RelayCommand(CanExecute = nameof(HasRunCommand))]
    private async Task CopyRunCommandAsync()
    {
        if (RunCommand is { } command)
        {
            await _clipboard.CopyPlainAsync(command, "Run command").ConfigureAwait(true);
            RunCommandCopied?.Invoke();
        }
    }
}
