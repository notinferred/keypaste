using Keypaste.Core;

namespace Keypaste.Desktop.Clipboard;

/// <summary>
/// The system clipboard, as much of it as the desktop app needs.
/// </summary>
/// <remarks>
/// <para>
/// <b>No member hands a caller the clipboard's text</b>, which is the rule
/// <c>Keypaste.Cli.Clipboard.IClipboard</c> was written to and the reason both seams look alike.
/// Auto-clear only needs to know whether the clipboard still holds the copy keypaste made, so that
/// question has a member of its own and nothing is read to answer it; paste needs the characters to
/// reach a buffer the caller already owns, so that one takes the buffer and answers with an outcome.
/// Returning the text would pull the user's whole clipboard into a process holding an unlocked
/// vault, for no benefit, and would give some future caller something to log.
/// </para>
/// <para>
/// <b>It is not the CLI's <c>IClipboard</c>, and that is deliberate.</b> The two front ends share
/// a purpose — a clipboard is cleared only while it holds what keypaste put there, or when that
/// can't be told — and not the transport. A terminal has no window and shells out to <c>clip.exe</c>,
/// <c>pbcopy</c> or <c>wl-copy</c>; this app has a window, so it can hand the windowing system a
/// data object carrying the secret markers, the Windows exclusion formats among them, which a
/// subprocess cannot express. So the app keeps copies out of Windows Clipboard History and asks
/// clipboard managers to skip them, and the CLI does neither: a real difference, written down rather
/// than smoothed over.
/// </para>
/// <para>
/// Asynchronous because the platform is. It exists as an interface so
/// <see cref="ClipboardCountdown"/> can be tested with no window, no display and no clipboard —
/// which is where the security assertions live (CONTRIBUTING.md requires tests on the secret path).
/// </para>
/// </remarks>
internal interface IAppClipboard
{
    /// <summary>Puts a secret on the clipboard, asking the platform not to remember it.</summary>
    /// <param name="secret">The value.</param>
    /// <returns>Whether it landed.</returns>
    Task<bool> TrySetSecretAsync(string secret);

    /// <summary>Puts something that is not a secret on the clipboard.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Whether it landed.</returns>
    /// <remarks>
    /// Separate from <see cref="TrySetSecretAsync"/> so the secret markers are not applied to a
    /// command line somebody wants in their clipboard history. Asking Windows to keep
    /// <c>keypaste run billing --</c> out of clipboard history would be a small hostility.
    /// </remarks>
    Task<bool> TrySetPlainAsync(string text);

    /// <summary>Whether the clipboard still holds the copy this made last, asked of the system and never found out by reading.</summary>
    /// <returns>Whether it does, or null when the system can't say. Anything copied since is another copy, the same secret included.</returns>
    /// <remarks>Reading would make macOS ask the person, who may be away, and would bring whatever they copied since into this process.</remarks>
    Task<bool?> IsStillOursAsync();

    /// <summary>Appends what the clipboard holds to a buffer, without handing it back.</summary>
    /// <param name="destination">The buffer to append to.</param>
    /// <returns>What happened, decided by <see cref="Core.SecretInput"/>.</returns>
    /// <remarks>
    /// The buffer comes in rather than the text going out, so this interface still has no member a
    /// caller can read a secret through. What the rule accepts is not this seam's business: every
    /// implementation, the test doubles included, defers to <see cref="Core.SecretInput.Accept"/>
    /// so a headless test cannot be asserting against a second copy of it.
    /// </remarks>
    Task<PasteOutcome> TryPasteIntoAsync(SecretBuffer destination);

    /// <summary>Appends what the clipboard holds to a buffer as lines, such as a whole <c>.env</c>, without handing it back.</summary>
    /// <param name="destination">The buffer to append to.</param>
    /// <returns>What happened, decided by <see cref="Core.SecretInput.AcceptLines"/>.</returns>
    Task<PasteOutcome> TryPasteLinesIntoAsync(SecretBuffer destination);

    /// <returns>Whether it emptied.</returns>
    Task<bool> TryClearAsync();
}
