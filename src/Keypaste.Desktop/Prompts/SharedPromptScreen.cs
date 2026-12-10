using Keypaste.Core.Approval;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// The prompt on screen and the notice, which every open vault's channel shares, so a prompt brought forward or
/// asked about is the one in front of the person, whichever vault asked.
/// </summary>
internal sealed class SharedPromptScreen
{
    // Read and written on the UI thread only.
    internal WindowApprovalChannel.Showing? Showing { get; set; }

    // Requests asked on any thread whose prompts the UI thread has not yet taken up.
    internal int Queued;

    /// <summary>The one queue every open vault's requests wait their turn in, which the prompt on screen counts behind it; null counts none.</summary>
    internal PromptTurns? Turns { get; set; }

    // Where the last prompt was when it came down with others waiting, so the next opens there; read and written on the UI thread only.
    internal Avalonia.PixelPoint? Left { get; set; }
}
