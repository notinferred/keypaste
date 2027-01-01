namespace Keypaste.Messages.Requests;

/// <summary>
/// The one refusal a program reads for what nothing has, what it can't see, what is set to Never and what the person denied, so it learns
/// of no name that it is right and has no reason to try another way. The activity log keeps which it was.
/// </summary>
public static class NothingGiven
{
    /// <summary>The method such a reply carries, whatever the log's says.</summary>
    public const AuditMethod Method = AuditMethod.OutOfScope;

    /// <summary>The reply.</summary>
    public const string Reason = "Nothing was given. Don't ask again or look for another way unless the person tells you to. Go on without it, or ask them here.";

    /// <summary>The reply to a program that isn't taken for the tool it says, which depends on that alone and so says nothing of what it asked for.</summary>
    /// <param name="whyNotRecognized">Why it isn't and what the person can do, or empty for any other program.</param>
    /// <returns>The reply.</returns>
    public static string ReasonFor(string whyNotRecognized) => string.IsNullOrEmpty(whyNotRecognized) ? Reason : $"{Reason} {whyNotRecognized}";

    /// <summary>Whether a refusal decided this way is told as this one.</summary>
    /// <param name="method">How it was decided.</param>
    /// <returns>Whether it is.</returns>
    public static bool Covers(AuditMethod method) => method is AuditMethod.Prompt or AuditMethod.Blocked or AuditMethod.OutOfScope;

    /// <summary>Whether a refusal's reason is this reply, to any program.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>Whether it is.</returns>
    public static bool Is(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return reason.StartsWith(Reason, StringComparison.Ordinal);
    }
}
