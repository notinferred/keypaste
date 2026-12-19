using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// The export sheet (DESIGN 206): what the vault is exported as, before the system's save dialog.
/// </summary>
/// <remarks>
/// keypaste exports a vault only as an encrypted KeePass copy, which opens with this vault's master password; Export… leads into the
/// save dialog that writes it, as before.
/// </remarks>
internal sealed partial class ExportSheetViewModel : ObservableObject
{
    private readonly Action _export;
    private readonly Action _close;

    /// <param name="vault">The vault, by name.</param>
    /// <param name="items">How many items it holds.</param>
    /// <param name="export">Asks where, and writes the copy.</param>
    /// <param name="close">Closes the sheet.</param>
    internal ExportSheetViewModel(string vault, int items, Action export, Action close)
    {
        Title = UseText.ExportVault(vault);
        Sub = UseText.Items(items.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        _export = export;
        _close = close;
    }

    /// <summary>"Export Personal vault".</summary>
    internal string Title { get; }

    /// <summary>How many items it holds.</summary>
    internal string Sub { get; }

    /// <summary>Export…: the sheet closes and the save dialog asks where.</summary>
    [RelayCommand]
    private void Export()
    {
        _close();
        _export();
    }

    [RelayCommand]
    private void Cancel() => _close();
}
