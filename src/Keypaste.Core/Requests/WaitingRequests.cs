namespace Keypaste.Core.Requests;

/// <summary>How many of one agent's requests may be outstanding at once, which the pipe and the bridge make room for.</summary>
public static class WaitingRequests
{
    /// <summary>How many of one agent's requests may wait behind the prompt on screen (THREATS.md T-11).</summary>
    public const int MaximumPerAgent = 3;
}
