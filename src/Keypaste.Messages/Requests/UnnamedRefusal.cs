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
}
