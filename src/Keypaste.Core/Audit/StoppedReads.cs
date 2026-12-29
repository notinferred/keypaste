namespace Keypaste.Core.Audit;

/// <summary>
/// The reads and runs the log grants and then says were not given: a lock or a reload came after the first line, or a set's lines, so one more, under
/// the same request, denies it. Whatever counts or words what an agent received leaves the granted ones out.
/// </summary>
public static class StoppedReads
{
    /// <summary>The requests among these lines whose values were granted and never given.</summary>
    /// <param name="lines">The lines, holding all of each request's.</param>
    /// <returns>Their request IDs.</returns>
    public static IReadOnlySet<string> In(IEnumerable<AuditEntry> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        return lines.Where(IsStop).Select(line => line.Request).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Whether a line may be the last of such a request.</summary>
    /// <param name="line">The line.</param>
    /// <returns>True for an agent's read of a value or a set, or its run, denied by a lock or a reload.</returns>
    public static bool IsStop(AuditEntry line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return !line.Granted
            && line.Request.Length > 0
            && line.Tool is AuditTools.Credential or AuditTools.Set or AuditTools.Run
            && (string.Equals(line.Method, AuditLog.Wire(AuditMethod.VaultLocked), StringComparison.Ordinal)
                || string.Equals(line.Method, AuditLog.Wire(AuditMethod.VaultChanged), StringComparison.Ordinal));
    }
}
