namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>What would drop a received share that no longer opens, which the receive sheet asks about first.</summary>
internal enum ShareLeave
{
    /// <summary>Close, Escape or the ✕.</summary>
    Close = 0,

    /// <summary>A lock the person asked for.</summary>
    Lock = 1,

    /// <summary>Quitting keypaste.</summary>
    Quit = 2,
}
