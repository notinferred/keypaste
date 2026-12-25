using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// What leaves a project: Copy as .env, the selected stage's values.
/// </summary>
/// <remarks>
/// Values leave through the clipboard that clears itself and carries the secret markers, all or nothing as
/// <c>project export --reveal</c> writes them (<see cref="EnvDotEnvCopy"/>), and a protected stage asks first.
/// </remarks>
internal sealed partial class EnvCopyMenu : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Func<string> _stage;

    private IReadOnlyList<string> _keys = [];

    /// <param name="session">The vault the project is in.</param>
    /// <param name="clipboard">The clipboard copies go through.</param>
    /// <param name="project">The project's name, as the vault holds it.</param>
    /// <param name="stage">The stage the project shows.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    internal EnvCopyMenu(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string project,
        Func<string> stage,
        Action<string?> report,
        Action<string?, ToastTone> announce)
    {
        _session = session;
        _clipboard = clipboard;
        Project = project;
        _stage = stage;
        _report = report;
        _announce = announce;

        CopyDotEnvCommand = new AsyncRelayCommand(CopyDotEnvAsync, () => HasVariables && !IsConfirmingCopy);
        ConfirmCopyCommand = new AsyncRelayCommand(ConfirmCopyAsync, () => IsConfirmingCopy);
        CancelCopyCommand = new RelayCommand(() => IsConfirmingCopy = false, () => IsConfirmingCopy);
    }

    /// <summary>Whether the stage has a variable to copy.</summary>
    internal bool HasVariables => _keys.Count > 0;

    /// <summary>Copy as .env: the stage's values through the clipboard that clears itself, after asking for a protected stage.</summary>
    internal AsyncRelayCommand CopyDotEnvCommand { get; }

    /// <summary>Copies the protected stage's values the question asked about.</summary>
    internal AsyncRelayCommand ConfirmCopyCommand { get; }

    internal RelayCommand CancelCopyCommand { get; }

    /// <summary>Whether Copy as .env waits for the person to confirm a protected stage.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyQuestion), nameof(CopyNote), nameof(CopyAction))]
    [NotifyCanExecuteChangedFor(nameof(CopyDotEnvCommand), nameof(ConfirmCopyCommand), nameof(CancelCopyCommand))]
    internal partial bool IsConfirmingCopy { get; private set; }

    /// <summary>What the confirmation asks, naming the stage and how many values leave.</summary>
    internal string CopyQuestion => UseText.CopyProtected(EntryNameSanitizer.Sanitize(_stage()).Text, _keys.Count);

    /// <summary>The note under the question: the stage is protected, and the clipboard clears.</summary>
    internal string CopyNote => UseText.ProtectedClipboardClears(EntryNameSanitizer.Sanitize(_stage()).Text);

    /// <summary>The button that copies, naming how many values leave.</summary>
    internal string CopyAction => UseText.CopyValues(_keys.Count);

    private string Project { get; }

    private string DisplayName => EntryNameSanitizer.Sanitize(Project).Text;

    /// <summary>Takes the selected stage's keys after the project reads them again.</summary>
    internal void Refresh(IReadOnlyList<string> keys)
    {
        _keys = keys;
        IsConfirmingCopy = false;
        OnPropertyChanged(nameof(HasVariables));
        CopyDotEnvCommand.NotifyCanExecuteChanged();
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
}
