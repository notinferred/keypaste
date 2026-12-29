namespace Keypaste.Core.Audit;

/// <summary>
/// The reads the log grants and then says were not given: a lock or a reload came after the first line, so a second one, under the same
/// request, denies it. Whatever counts or words what an agent received leaves the first one out.
/// </summary>
public static class StoppedReads
{
    /// <summary>The requests among these lines whose value was granted and never given.</summary>
    /// <param name="lines">The lines, holding both of each request's.</param>
    /// <returns>Their request IDs.</returns>
    public static IReadOnlySet<string> In(IEnumerable<AuditEntry> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        return lines.Where(IsStop).Select(line => line.Request).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Whether a line may be the second of such a request.</summary>
    /// <param name="line">The line.</param>
    /// <returns>True for one agent's read of one value, denied by a lock or a reload.</returns>
    public static bool IsStop(AuditEntry line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return !line.Granted
            && line.Request.Length > 0
            && string.Equals(line.Tool, AuditTools.Credential, StringComparison.Ordinal)
            && (string.Equals(line.Method, AuditLog.Wire(AuditMethod.VaultLocked), StringComparison.Ordinal)
                || string.Equals(line.Method, AuditLog.Wire(AuditMethod.VaultChanged), StringComparison.Ordinal));
    }
}
