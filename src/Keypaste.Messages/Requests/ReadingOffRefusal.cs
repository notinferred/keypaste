namespace Keypaste.Messages.Requests;

/// <summary>What the app answers when no value may be read into the conversation, which the bridge tells the agent in its own words.</summary>
public static class ReadingOffRefusal
{
    /// <summary>Why the value isn't read.</summary>
    public const string Reason = "values can't be read into the conversation, unless the person turns on Read values for this agent in keypaste, under Agents";

    /// <summary>Whether a refusal is this one, which may name what it is about first.</summary>
    /// <param name="reason">The app's reason.</param>
    /// <returns>Whether it is.</returns>
    public static bool Is(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return reason.EndsWith(Reason, StringComparison.Ordinal);
    }
}
