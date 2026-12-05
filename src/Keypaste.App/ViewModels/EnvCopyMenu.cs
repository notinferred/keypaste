using Keypaste.App.Clipboard;
using Keypaste.App.Session;
using Keypaste.Core;
using Keypaste.Core.Projects;

namespace Keypaste.App.ViewModels;

/// <summary>
/// Copy ▾ on a project: the selected stage as a <c>.env</c> of values, its <c>kp://</c> references, or the run command
/// for a terminal; and Export .env.keypaste, which writes the references to a file.
/// </summary>
/// <remarks>
/// Values leave through the clipboard that clears itself and carries the secret markers, all or nothing as
/// <c>project export --dotenv</c> writes them (<see cref="EnvDotEnvCopy"/>), and a protected stage asks first. References and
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
    private readonly Func<string?> _command;

    private IReadOnlyList<string> _referenceKeys = [];
    private IReadOnlyDictionary<string, string> _referenceIds = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <param name="session">The vault the project is in.</param>
    /// <param name="clipboard">The clipboard copies go through.</param>
    /// <param name="project">The project's name, as the vault holds it.</param>
    /// <param name="stage">The stage the project shows.</param>
    /// <param name="folder">The project's folder on this computer, where a save dialog starts, or null.</param>
    /// <param name="command">The command the project's folder runs, or null.</param>
    /// <param name="picker">Where a save dialog comes from, or null where there is none.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    internal EnvCopyMenu(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string project,
        Func<string> stage,
        Func<string?> folder,
        Func<string?> command,
        IVaultFilePicker? picker,
        Action<string?> report,
        Action<string?, ToastTone> announce)
    {
        _session = session;
        _clipboard = clipboard;
        Project = project;
        _stage = stage;
        _folder = folder;
        _command = command;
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
    [NotifyPropertyChangedFor(nameof(CopyQuestion))]
    [NotifyCanExecuteChangedFor(nameof(CopyDotEnvCommand), nameof(ConfirmCopyCommand), nameof(CancelCopyCommand))]
    internal partial bool IsConfirmingCopy { get; private set; }

    /// <summary>What the confirmation asks, naming the stage and how many values leave.</summary>
    internal string CopyQuestion => UseText.CopyProtected(EntryNameSanitizer.Sanitize(_stage()).Text, _referenceKeys.Count);

    private string Project { get; }

    private string DisplayName => EntryNameSanitizer.Sanitize(Project).Text;

    /// <summary>Whether another open vault has a project of this name, which <see cref="RunCommand"/> then names its vault for.</summary>
    internal Func<string, bool> ProjectElsewhere { get; set; } = static _ => false;

    /// <summary>Told once <see cref="RunCommand"/> is copied, so the window can offer to link the <c>keypaste</c> it runs; none tells nobody.</summary>
    internal Action? RunCommandCopied { get; set; }

    /// <summary>The command that injects the selected stage, for the copy helper and the card, or null when the vault's path or the project's name gets none.</summary>
    /// <remarks>
    /// It names the project and the stage, so it runs from any directory and not only the one <c>projects.json</c>
    /// maps, and the vault where <see cref="CopiedRunCommand.NamesVault"/> says a terminal needs it; the command is the
    /// mapped one, or <c>npm start</c> to edit.
    /// </remarks>
    internal string? RunCommand => _session.VaultPath is { } vault
        ? CopiedRunCommand.For(CopiedRunCommand.NamesVault(vault, _session.Home, ProjectElsewhere(Project)) ? vault : null, Project, _stage(), _command() ?? "npm start")
        : null;

    /// <summary>Whether the card offers <see cref="RunCommand"/>, which a vault path or a name a terminal could run never gets.</summary>
    internal bool HasRunCommand => RunCommand is not null;

    /// <summary>What the card says in place of <see cref="RunCommand"/> when it offers none, or empty.</summary>
    internal string RunCommandNote =>
        HasRunCommand ? string.Empty
        : CopiedRunCommand.IsCopyable(Project, OperatingSystem.IsWindows()) ? CopiedRunCommand.NoCommandForVaultNote
        : CopiedRunCommand.NoCommandNote;

    /// <summary>The <c>.env.keypaste</c> the selected stage exports: references only, safe to commit.</summary>
    internal string ReferencePreview => EnvReferenceFile.Format(Project, _stage(), _referenceKeys, ids: _referenceIds);

    /// <summary>Asks where to save <see cref="ReferencePreview"/> and writes it there.</summary>
    internal AsyncRelayCommand ExportReferencesCommand { get; }

    /// <summary>Takes the selected stage's keys, and the IDs its project's record gives them, after the project reads them again.</summary>
    internal void Refresh(IReadOnlyList<string> referenceKeys, IReadOnlyDictionary<string, string>? ids = null)
    {
        _referenceKeys = referenceKeys;
        _referenceIds = ids ?? new Dictionary<string, string>(StringComparer.Ordinal);
        IsConfirmingCopy = false;
        OnPropertyChanged(nameof(ReferencePreview));
        OnPropertyChanged(nameof(HasVariables));
        CopyDotEnvCommand.NotifyCanExecuteChanged();
        CopyReferencesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Says that the stage or the folder's command changed what the menu copies.</summary>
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
    internal string ExportReferences(string path, bool replace = false) => Export(path, replace, out _);

    private string Export(string path, bool replace, out bool written)
    {
        ArgumentNullException.ThrowIfNull(path);
        written = false;
        GiveIds();

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return "The vault is locked. Unlock it, then try again.";
        }

        var target = Path.GetFullPath(path);
        var overVault = $"{target} is a vault, so nothing was written. Choose another file.";

        if (VaultOverwriteRule.Check(vault.Path, target) != VaultOverwrite.None)
        {
            return overVault;
        }

        if (File.Exists(target) && !replace)
        {
            return $"{target} already exists, so nothing was written. Replace it to overwrite it.";
        }

        var stage = _stage();
        var export = EnvReferenceExport.Run(vault, Project, stage, target, replace);
        written = export.Outcome == EnvReferenceExportOutcome.Written;

        return export.Outcome switch
        {
            EnvReferenceExportOutcome.Written =>
                $"Wrote {(export.Count == 1 ? "1 reference" : $"{export.Count} references")} to {target}. It holds no value and is safe to commit.",
            EnvReferenceExportOutcome.NoProject or EnvReferenceExportOutcome.NoProfile =>
                $"{DisplayName}/{stage} has no variables yet, so nothing was written.",
            EnvReferenceExportOutcome.Refused =>
                $"{EntryNameSanitizer.SanitizeProse(export.Problem, 1024).Text.TrimEnd('.')}. Nothing was written. Correct that, then export again.",
            EnvReferenceExportOutcome.OverVault => overVault,
            _ => $"{target} could not be written: {export.Problem?.TrimEnd('.')}. Choose another place.",
        };
    }

    private async Task ExportReferencesAsync()
    {
        if (_picker is null || await _picker.PickReferenceFileAsync(EnvReferenceFile.FileName, _folder()).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        // The save dialog has already asked before replacing a file, so its answer is the person's.
        var message = Export(path, replace: true, out var written);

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
        GiveIds();
        await _clipboard.CopyPlainAsync(ReferencePreview, EnvReferenceFile.FileName).ConfigureAwait(true);
    }

    /// <summary>
    /// Gives the project and its variables their IDs where its record has none, saved before a reference leaves, so the reference
    /// still finds its variable after a rename. A save that fails leaves the IDs in the open vault, which the next save writes.
    /// </summary>
    private void GiveIds()
    {
        _session.Write(vault => ProjectRecords.Ensure(vault, Project), update => update.Changed);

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
