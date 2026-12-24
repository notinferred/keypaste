using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// The export sheet (DESIGN 206): what the vault is exported as, before the system's save dialog.
/// </summary>
/// <remarks>
/// keypaste exports a vault only as an encrypted KeePass copy, which opens with whatever opens this vault; Export… leads into the
/// save dialog that writes it, as before.
/// </remarks>
internal sealed partial class ExportSheetViewModel : ObservableObject
{
    private readonly Action _export;
    private readonly Action _close;

    /// <param name="vault">The vault, by name.</param>
    /// <param name="items">How many items it holds.</param>
    /// <param name="factors">Everything the vault needs to open, as <see cref="UseText.FactorsOf"/> names it.</param>
    /// <param name="export">Asks where, and writes the copy.</param>
    /// <param name="close">Closes the sheet.</param>
    internal ExportSheetViewModel(string vault, int items, string factors, Action export, Action close)
    {
        Title = UseText.ExportVault(vault);
        Sub = UseText.Items(items);
        OpensWith = UseText.OpensWith(factors);
        _export = export;
        _close = close;
    }

    /// <summary>"Export Personal vault".</summary>
    internal string Title { get; }

    /// <summary>How many items it holds.</summary>
    internal string Sub { get; }

    /// <summary>What the copy opens with: everything the vault opens with now.</summary>
    internal string OpensWith { get; }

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
