namespace Keypaste.Desktop.ViewModels.Suggestions;

/// <summary>What a suggestion sets up, in the order Suggestions lists them.</summary>
internal enum SetUpKind
{
    /// <summary>Unlocking the vault in view with Touch ID or Windows Hello.</summary>
    QuickUnlock = 0,

    /// <summary>The browser extension.</summary>
    Browser = 1,

    /// <summary>An AI tool found on this computer.</summary>
    AITool = 2,

    /// <summary>Bringing in what another app holds.</summary>
    Import = 3,

    /// <summary>Keys left in notes, which Security finds.</summary>
    NoteKeys = 4,
}
