namespace Keypaste.Messages.Requests;

/// <summary>How many requests may wait for the person's answer, which the pipe and the bridge make room for.</summary>
public static class WaitingRequests
{
    /// <summary>How many requests wait at most, the card on screen included (THREATS.md T-11). The person can set fewer.</summary>
    public const int MaximumInLine = 12;
}
