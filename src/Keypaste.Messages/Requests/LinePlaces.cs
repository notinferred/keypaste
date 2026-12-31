namespace Keypaste.Messages.Requests;

/// <summary>
/// Where a request's place in the waiting line is passed along the calling flow: on the owner's side, from the line to
/// whoever carries the request in, and on the peer's side, from the reply's reader to whoever bounds the wait.
/// </summary>
public static class LinePlaces
{
    private static readonly AsyncLocal<Action<int>?> _told = new();
    private static readonly AsyncLocal<Action<int>?> _heard = new();

    /// <summary>
    /// On the owner's side, where the calling flow's request is told its place as it changes: 0 once its turn has started, else
    /// how many cards are ahead of it. Set by whoever carries the request in, before it is asked.
    /// </summary>
    public static Action<int>? Told
    {
        get => _told.Value;
        set => _told.Value = value;
    }

    /// <summary>On the peer's side, where the calling flow hears its request's place as the owner tells it; null hears nothing.</summary>
    public static Action<int>? Heard
    {
        get => _heard.Value;
        set => _heard.Value = value;
    }
}
