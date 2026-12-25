using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What leaves a project: Copy as .env, one environment's values.</summary>
/// <remarks>
/// Values leave through the clipboard that clears itself and carries the secret markers, all or nothing as
/// <c>project export --reveal</c> writes them (<see cref="EnvDotEnvCopy"/>), and a protected environment asks first.
/// </remarks>
internal sealed partial class EnvCopyMenu : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Func<string, bool> _holdsUnsaved;

    private string _copying = string.Empty;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="clipboard">The clipboard copies go through.</param>
    /// <param name="project">The project's name, as the vault holds it.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    /// <param name="holdsUnsaved">Whether the table holds changes to an environment that the vault doesn't have, which a copy leaves out.</param>
    internal EnvCopyMenu(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        string project,
        Action<string?> report,
        Action<string?, ToastTone> announce,
        Func<string, bool> holdsUnsaved)
    {
        _session = session;
        _clipboard = clipboard;
        Project = project;
        _report = report;
        _announce = announce;
        _holdsUnsaved = holdsUnsaved;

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
        await _clipboard.CopyAsync(new string(text.Value), $"{DisplayName}/{EntryNameSanitizer.Sanitize(stage).Text} .env", note: _holdsUnsaved(stage) ? Strings.SavedValuesOnly : null).ConfigureAwait(true);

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
