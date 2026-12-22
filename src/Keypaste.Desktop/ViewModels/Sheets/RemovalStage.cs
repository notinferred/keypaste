namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>Where Uninstall keypaste… stands.</summary>
internal enum RemovalStage
{
    /// <summary>Nothing shows.</summary>
    Idle,

    /// <summary>keypaste is asking each AI tool and reading each browser.</summary>
    Looking,

    /// <summary>The list of what will be removed waits for the person's word.</summary>
    Confirming,

    /// <summary>keypaste is removing what the person agreed to.</summary>
    Removing,

    /// <summary>Something could not be removed or checked, and the person reads what before quitting or staying.</summary>
    Unfinished,
}
