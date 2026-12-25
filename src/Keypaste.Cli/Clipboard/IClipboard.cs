namespace Keypaste.Cli.Clipboard;

/// <summary>Why a clipboard operation could not be performed.</summary>
internal enum ClipboardStatus
{
    /// <summary>The operation succeeded.</summary>
    Ok,

    /// <summary>There is no graphical session at all — a headless server or bare SSH.</summary>
    NoDisplay,

    /// <summary>There is a session, but none of the known clipboard tools is installed.</summary>
    NoTool,

    /// <summary>A tool was found and failed.</summary>
    Failed,
}

/// <summary>
/// The system clipboard, as each platform reaches it.
/// </summary>
/// <remarks>
/// <b>No member reads what the clipboard holds.</b> Auto-clear only needs to know whether keypaste's copy is still the
/// current one, and each system can say so without it. Reading would pull the person's whole clipboard, secrets
/// keypaste never wrote included, into this process, and on macOS can ask them for permission first.
/// </remarks>
internal interface IClipboard
{
    /// <summary>Puts <paramref name="text"/> on the clipboard.</summary>
    /// <param name="text">What to copy.</param>
    /// <param name="clearedLater">Whether this process stays to ask <see cref="IsStillOurs"/> and clear the copy; without it the copy only has to outlive the process.</param>
    /// <param name="error">Why the copy failed.</param>
    ClipboardStatus TrySet(string text, bool clearedLater, out string error);

    /// <summary>Whether the clipboard still holds this object's last copy, which the same text copied again by anyone else is not.</summary>
    /// <returns><see langword="null"/> when the system can't say.</returns>
    bool? IsStillOurs();

    /// <summary>Empties the clipboard, whatever it holds.</summary>
    ClipboardStatus TryClear(out string error);
}
