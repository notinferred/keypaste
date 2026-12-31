namespace Keypaste.Messages.Requests;

/// <summary>How many requests may wait in the one line for the person's answer, which the pipe and the bridge make room for.</summary>
public static class WaitingRequests
{
    /// <summary>How many requests the line holds at most, the card on screen included (THREATS.md T-11).</summary>
    public const int MaximumInLine = 12;

    /// <summary>How many of one asker's requests the line holds at most: an agent's, a terminal's or the browsers' (THREATS.md T-11).</summary>
    public const int MaximumPerAsker = 3;
}
