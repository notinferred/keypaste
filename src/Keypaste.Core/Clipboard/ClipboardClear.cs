namespace Keypaste.Core.Clipboard;

/// <summary>
/// When a secret keypaste copied is cleared, and the only copy of that rule.
/// </summary>
/// <remarks>
/// <c>keypaste get</c> and the desktop app wait and reach the clipboard differently, on purpose. What they must not do
/// differently is decide, so the deciding lives here. There is no clipboard here: each asks its own.
/// </remarks>
public static class ClipboardClear
{
    /// <summary>How long a secret stays on the clipboard unless a caller says otherwise.</summary>
    /// <remarks>
    /// Fifteen seconds is long enough to switch windows and paste, and short enough that walking
    /// away mid-task does not leave a password behind. Stated once so the CLI's default and the
    /// app's countdown cannot drift apart into two documented numbers.
    /// </remarks>
    public static TimeSpan DefaultWindow { get; } = TimeSpan.FromSeconds(15);

    /// <summary>Whether a clipboard should be cleared, given what the system says about keypaste's copy.</summary>
    /// <param name="stillOurs">Whether the clipboard still holds the copy keypaste made, or <see langword="null"/> when the system can't say.</param>
    /// <returns><see langword="true"/> when the clipboard should be cleared.</returns>
    /// <remarks>
    /// Anything copied since stays. <b>Not knowing means clear</b>: something copied can be copied again, and a secret left
    /// behind can't be taken back.
    /// </remarks>
    public static bool Should(bool? stillOurs) => stillOurs is not false;
}
