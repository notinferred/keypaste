using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// What leaves a project: Copy as .env, one environment's values, and Export .env.keypaste, which writes the project's
/// sealed file to a folder.
/// </summary>
/// <remarks>
/// Values leave through the clipboard that clears itself and carries the secret markers, all or nothing as
/// <c>project export --reveal</c> writes them (<see cref="EnvDotEnvCopy"/>), and a protected environment asks first.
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

    private string _copying = string.Empty;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="clipboard">The clipboard copies go through.</param>
    /// <param name="project">The project's name, as the vault holds it.</param>
    /// <param name="stage">The environment Export names, the project's first.</param>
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
        ConfirmCopyCommand = new AsyncRelayCommand(ConfirmCopyAsync, () => IsConfirmingCopy);
        CancelCopyCommand = new RelayCommand(() => IsConfirmingCopy = false, () => IsConfirmingCopy);
    }

    /// <summary>Copies the protected environment's values the question asked about.</summary>
    internal AsyncRelayCommand ConfirmCopyCommand { get; }

    internal RelayCommand CancelCopyCommand { get; }

    /// <summary>Whether Copy as .env waits for the person to confirm a protected environment.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyQuestion), nameof(CopyNote), nameof(CopyAction))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCopyCommand), nameof(CancelCopyCommand))]
    internal partial bool IsConfirmingCopy { get; private set; }

    /// <summary>What the confirmation asks, naming the environment and how many values leave.</summary>
    internal string CopyQuestion => UseText.CopyProtected(EntryNameSanitizer.Sanitize(_copying).Text, Count);

    /// <summary>The note under the question: the environment is protected, and the clipboard clears.</summary>
    internal string CopyNote => UseText.ProtectedClipboardClears(EntryNameSanitizer.Sanitize(_copying).Text);

    /// <summary>The button that copies, naming how many values leave.</summary>
    internal string CopyAction => UseText.CopyValues(Count);

    private int Count => _session.Read(vault => EnvResolution.List(vault, Project, _copying).Variables.Count, 0);

    private string Project { get; }

    private string DisplayName => EntryNameSanitizer.Sanitize(Project).Text;

    /// <summary>Asks where to save the project's <c>.env.keypaste</c> and writes it there: its header and seal, which load the environment chosen at run time, safe to commit.</summary>
    internal AsyncRelayCommand ExportReferencesCommand { get; }

    /// <summary>Writes the sealed file, never a value.</summary>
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
            return ($"The project's seal key could not be saved{(keyed.Why is { } why ? $": {why}" : string.Empty)}. Nothing was written.", false);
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
        }

        return (export.Outcome switch
        {
            EnvReferenceExportOutcome.Written =>
                $"Wrote the sealed .env.keypaste for {DisplayName} to {target}. It loads the environment chosen at run time, holds no value and is safe to commit.",
            EnvReferenceExportOutcome.NoProject or EnvReferenceExportOutcome.NoProfile =>
                $"{DisplayName}/{stage} has no values yet, so nothing was written.",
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

    /// <summary>Copies an environment's saved values as a .env, asking first for a protected one.</summary>
    /// <param name="environment">The environment.</param>
    internal async Task CopyAsync(string environment)
    {
        _copying = environment;

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        if (EnvDotEnvCopy.AsksFirst(vault, Project, environment))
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

        var stage = _copying;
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

    /// <summary>Records this computer's Yes for the folder a <c>.env.keypaste</c> was exported into, since the person made it here.</summary>
    private void AllowFolder(Vault vault, string target, string text)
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
    /// Gives the project and its variables their IDs where its record has none, saved before the file leaves, so a reference
    /// written in it still finds its variable after a rename. A save that fails leaves the IDs in the open vault, which the next save writes.
    /// </summary>
    private async Task GiveIdsAsync()
    {
        var project = Project;
        await _session.WriteAsync(vault => ProjectRecords.Ensure(vault, project), update => update.Changed).ConfigureAwait(true);
    }
}
