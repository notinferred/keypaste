using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// The import sheet (DESIGN 204): what kind of file comes in and which file, before the KeePass dialog or the export's review opens.
/// </summary>
/// <remarks>
/// It reads nothing itself: Continue hands the chosen file to the shell, which opens it as a KeePass database or as the export a
/// reader recognizes, whatever kind was chosen. The kind decides only the plaintext warning, since another app's export holds every
/// secret readable. A plaintext <c>.env</c> goes into a project from Projects, not here.
/// </remarks>
internal sealed partial class ImportSheetViewModel : ObservableObject
{
    private readonly Func<Task<string?>> _pick;
    private readonly Action<string> _open;
    private readonly Action _close;

    /// <param name="vault">The vault the items come into, by name.</param>
    /// <param name="pick">The system's file picker, answering null when cancelled.</param>
    /// <param name="open">Opens the chosen file in the dialog that imports it.</param>
    /// <param name="close">Closes the sheet.</param>
    /// <param name="export">The export whose review went back to this sheet, still chosen; null for a sheet that starts empty.</param>
    internal ImportSheetViewModel(string vault, Func<Task<string?>> pick, Action<string> open, Action close, string? export = null)
    {
        IsKeePass = export is null;
        File = export ?? string.Empty;
        Sub = UseText.ItemsComeInto(vault);
        _pick = pick;
        _open = open;
        _close = close;
    }

    /// <summary>"Items come into the Personal vault."</summary>
    internal string Sub { get; }

    /// <summary>Whether a KeePass file is chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExport), nameof(WarnsPlaintext))]
    internal partial bool IsKeePass { get; set; } = true;

    /// <summary>Whether another app's export is chosen.</summary>
    internal bool IsExport
    {
        get => !IsKeePass;
        set => IsKeePass = !value;
    }

    /// <summary>The file chosen, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileShown), nameof(HasFile), nameof(WarnsPlaintext))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    internal partial string File { get; private set; } = string.Empty;

    internal bool HasFile => File.Length > 0;

    /// <summary>The file as the sheet shows it, inert.</summary>
    internal string FileShown => HasFile ? DisplayTextSanitizer.Sanitize(File).Text : Strings.NoFileChosen;

    /// <summary>Whether the plaintext warning shows: an export is chosen, and it holds every secret readable.</summary>
    internal bool WarnsPlaintext => IsExport;

    /// <summary>Choose…: the system's picker.</summary>
    [RelayCommand]
    private async Task ChooseAsync()
    {
        if (await _pick().ConfigureAwait(true) is { } path)
        {
            File = path;
        }
    }

    /// <summary>Continue: the chosen file opens in the dialog that imports it.</summary>
    [RelayCommand(CanExecute = nameof(HasFile))]
    private void Continue()
    {
        var file = File;
        _close();
        _open(file);
    }

    [RelayCommand]
    private void Cancel() => _close();
}
