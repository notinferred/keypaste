namespace Keypaste.Messages.Requests;

/// <summary>
/// What a program that is told no names reads for every refusal that depends on what the vault holds or on the person: one reply for a name
/// nothing has, one it can't see, one set to Never and one nobody allowed, so it learns of no name that it is right. The activity log keeps which it was.
/// </summary>
public static class UnnamedRefusal
{
    /// <summary>The method such a reply carries, whatever the log's says.</summary>
    public const AuditMethod Method = AuditMethod.OutOfScope;

    /// <summary>The reply.</summary>
    public const string Reason = "Nothing was given or done. keypaste doesn't tell this program which it was: nothing has that name, the person hasn't answered yet, or they or their settings said no. Tell the person what you need, and make the same call again only once they say they allowed it.";

    /// <summary>The reply to a program that isn't taken for the tool it says, which depends on that alone and so says nothing of what it asked for.</summary>
    /// <param name="whyNotRecognized">Why it isn't and what the person can do, or empty for any other program.</param>
    /// <returns>The reply.</returns>
    public static string ReasonFor(string whyNotRecognized) => string.IsNullOrEmpty(whyNotRecognized) ? Reason : $"{Reason} {whyNotRecognized}";

    /// <summary>Whether a refusal's reason is this reply, to any program.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>Whether it is.</returns>
    public static bool Is(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return reason.StartsWith(Reason, StringComparison.Ordinal);
    }
}
