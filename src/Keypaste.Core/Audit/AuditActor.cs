namespace Keypaste.Core.Audit;

/// <summary>What kind of party a line of the log records as having acted.</summary>
/// <remarks>
/// Set by whichever part of keypaste took the request, from the kind of request it was or from the app's own command, and never
/// from a name a client gave itself (SECURITY.md law 3, THREATS.md T-3). A line naming none was written before lines did.
/// Adding a member means adding a word to <see cref="AuditActors"/>.
/// </remarks>
public enum AuditActor
{
    /// <summary>An agent, through its bridge.</summary>
    Agent = 0,

    /// <summary>The person, in the keypaste app.</summary>
    Person = 1,

    /// <summary>A <c>keypaste</c> command, which any program that can run one could have typed.</summary>
    Terminal = 2,

    /// <summary>The shell hook versions before 1.1.0 had, loading a folder's stage.</summary>
    Hook = 3,

    /// <summary>A browser, through keypaste's extension.</summary>
    Browser = 4,

    /// <summary>keypaste itself, with nobody asking: a lock, a merge, the log's own upkeep.</summary>
    Keypaste = 5,
}

/// <summary>The word a line's <c>actor</c> holds for each <see cref="AuditActor"/>.</summary>
public static class AuditActors
{
    /// <summary>The word for a kind of party.</summary>
    /// <param name="actor">The kind.</param>
    /// <returns>The word, or <c>unknown</c> for a kind added without one, which a reader takes for no kind.</returns>
    public static string Wire(AuditActor actor) => actor switch
    {
        AuditActor.Agent => "agent",
        AuditActor.Person => "person",
        AuditActor.Terminal => "terminal",
        AuditActor.Hook => "hook",
        AuditActor.Browser => "browser",
        AuditActor.Keypaste => "keypaste",
        _ => "unknown",
    };

    /// <summary>The kind of party a word names, or null when it is none this keypaste knows.</summary>
    /// <param name="word">The line's <c>actor</c>.</param>
    /// <returns>The kind, or null.</returns>
    internal static AuditActor? Of(string word) => word switch
    {
        "agent" => AuditActor.Agent,
        "person" => AuditActor.Person,
        "terminal" => AuditActor.Terminal,
        "hook" => AuditActor.Hook,
        "browser" => AuditActor.Browser,
        "keypaste" => AuditActor.Keypaste,
        _ => null,
    };
}
