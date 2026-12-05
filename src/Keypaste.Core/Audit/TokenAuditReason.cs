using System.Diagnostics.CodeAnalysis;

namespace Keypaste.Core.Audit;

/// <summary>
/// The token's name in the reason of a line 1.0.0's scoped tokens wrote, <c>token &lt;id&gt; '&lt;name&gt;': &lt;said&gt;</c>.
/// </summary>
/// <remarks>Tokens were removed in 1.0.1 and write no line, but the log is append-only, so an old line still reads as it was written.</remarks>
public static class TokenAuditReason
{
    private const string _prefix = "token ";

    /// <summary>The token's name in a token line's reason.</summary>
    /// <param name="reason">A line's reason.</param>
    /// <param name="name">The name, when the reason has one.</param>
    /// <returns>Whether it did.</returns>
    public static bool TryName(string reason, [NotNullWhen(true)] out string? name)
    {
        ArgumentNullException.ThrowIfNull(reason);

        name = null;

        if (!reason.StartsWith(_prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var open = reason.IndexOf(" '", StringComparison.Ordinal);
        var close = reason.IndexOf("': ", StringComparison.Ordinal);

        if (open < 0 || close <= open + 2)
        {
            return false;
        }

        name = reason[(open + 2)..close];
        return true;
    }
}
