namespace Keypaste.Cli.Clipboard;

/// <summary>
/// Decides how the clipboard gets cleared after keypaste puts a secret on it.
/// </summary>
/// <remarks>
/// This interface exists so the blocking-versus-detached choice lives in exactly one place.
/// keypaste blocks today; when holding the terminal until the clipboard clears
/// becomes the top complaint, a detached implementation drops in here and no command code
/// changes.
/// </remarks>
internal interface IClipboardClearStrategy
{
    /// <summary>
    /// Clears the clipboard <paramref name="delay"/> after a secret was copied, unless something was copied since.
    /// </summary>
    /// <param name="clipboard">The clipboard the secret was copied to.</param>
    /// <param name="delay">How long to leave the secret in place.</param>
    /// <param name="status">Receives progress messages; in practice stderr.</param>
    /// <returns><see langword="null"/> once the secret is off the clipboard, or why it may still be there.</returns>
    string? ClearAfter(IClipboard clipboard, TimeSpan delay, TextWriter status);
}
