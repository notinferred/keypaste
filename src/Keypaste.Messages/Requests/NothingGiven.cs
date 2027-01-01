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

    /// <summary>Whether a refusal decided this way is told as this one.</summary>
    /// <param name="method">How it was decided.</param>
    /// <returns>Whether it is.</returns>
    public static bool Covers(AuditMethod method) => method is AuditMethod.Prompt or AuditMethod.Blocked or AuditMethod.OutOfScope;

    /// <summary>Whether a refusal's reason is this reply.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>Whether it is.</returns>
    public static bool Is(string reason) => string.Equals(reason, Reason, StringComparison.Ordinal);
}
