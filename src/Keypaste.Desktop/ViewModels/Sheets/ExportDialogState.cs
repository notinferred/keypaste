
namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>Where the export dialog is.</summary>
internal enum ExportDialogState
{
    /// <summary>The file is being read.</summary>
    Reading = 0,

    /// <summary>The file was refused, and the dialog says why.</summary>
    Unreadable = 1,

    /// <summary>The preview shows, and nothing is imported yet.</summary>
    Previewing = 2,

    /// <summary>The items are in the vault and saved, and the dialog says what it did.</summary>
    Imported = 3,

    /// <summary>The dialog is closed and holds nothing of the export.</summary>
    Closed = 4,
}
