namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>Where Uninstall keypaste… stands.</summary>
internal enum RemovalStage
{
    /// <summary>Nothing shows.</summary>
    Idle,

    /// <summary>keypaste is reading each AI tool's settings and each browser.</summary>
    Looking,

    /// <summary>The list of what will be removed waits for the person's word.</summary>
    Confirming,

    /// <summary>keypaste is removing what the person agreed to.</summary>
    Removing,

    /// <summary>Something could not be removed or checked, and the person reads what before quitting or staying.</summary>
    Unfinished,

    /// <summary>All that is left is keypaste in AI tools it can't be taken out of; the person reads which and where, and the app then goes.</summary>
    ToolsLeft,
}
