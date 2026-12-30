namespace Keypaste.Core.Audit;

/// <summary>
/// The values a terminal command logged and then failed to give: one more line under the same request says so, and that they may have been given
/// in part or whole. Whatever shows the log shows each value once, with what that line says.
/// </summary>
public static class FailedGivings
{
    /// <summary>The lines with each such request's last one told by the lines before it.</summary>
    /// <param name="lines">The lines, in file order.</param>
    /// <param name="marks">Line numbers shown with a mark, such as the unverified ones: lines marked differently stay apart, so no mark is lost.</param>
    /// <returns>The lines to show.</returns>
    public static IReadOnlyList<AuditEntry> Fold(IReadOnlyList<AuditEntry> lines, params IReadOnlyList<IReadOnlySet<int>> marks)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(marks);

        var failures = lines.Where(line => Is(line, AuditMethod.Failed)).ToList();

        if (failures.Count == 0)
        {
            return lines;
        }

        var given = lines.Where(line => Is(line, AuditMethod.MasterPassword)).ToLookup(line => line.Request, StringComparer.Ordinal);
        Dictionary<int, AuditEntry?> told = [];

        foreach (var failure in failures)
        {
            var values = given[failure.Request].Where(line => line.BelongsTo(failure.Vault, failure.VaultId)).ToList();

            if (values.Count > 0 && values.All(value => value.Line < failure.Line && marks.All(mark => mark.Contains(value.Line) == mark.Contains(failure.Line))))
            {
                told[failure.Line] = null;

                foreach (var value in values)
                {
                    told[value.Line] = value with { Method = failure.Method, Reason = $"{value.Reason}; {failure.Reason}" };
                }
            }
        }

        return [.. lines.Select(line => told.GetValueOrDefault(line.Line, line)).OfType<AuditEntry>()];
    }

    private static bool Is(AuditEntry line, AuditMethod method) =>
        line is { Granted: true, Tool: AuditTools.Credential, Actor: AuditActor.Terminal, Request.Length: > 0 }
        && string.Equals(line.Method, AuditLog.Wire(method), StringComparison.Ordinal);
}
