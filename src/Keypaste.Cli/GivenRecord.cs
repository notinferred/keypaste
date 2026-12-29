using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;

namespace Keypaste.Cli;

/// <summary>
/// The audit lines of what a command gives out of a vault it opened itself, written before any of it reaches the output, the clipboard or a file.
/// </summary>
/// <remarks>
/// A command asks nobody and answers no request, so it writes its lines itself, as the vault's owner does for an agent. Written while the
/// vault is open, they are signed with its key (<see cref="VaultAuditSigning"/>).
/// </remarks>
internal sealed class GivenRecord
{
    internal const string ToOutput = "to standard output";
    internal const string ToClipboard = "to the clipboard";
    internal const string ToFile = "to a file";

    private readonly CliContext _context;
    private readonly IReadOnlyList<AuditRecord> _lines;

    private GivenRecord(CliContext context, IReadOnlyList<AuditRecord> lines) => (_context, _lines) = (context, lines);

    /// <summary>Records every field about to be given, all of them or none, or says why the command gives nothing.</summary>
    /// <param name="context">Where a refusal goes, and whose home holds the log.</param>
    /// <param name="command">The command, as <c>keypaste get</c>.</param>
    /// <param name="vault">The open vault.</param>
    /// <param name="to">Where the values go.</param>
    /// <param name="fields">Each field, with anything more keypaste says of it; none writes no line.</param>
    /// <returns>The record, or null when it could not be written: the caller then gives nothing and exits <see cref="ExitCode.InternalError"/>.</returns>
    internal static GivenRecord? Write(CliContext context, string command, Vault vault, string to, IEnumerable<(EntryName Item, string Field, string? More)> fields)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var lines = RequestRecords.TerminalReads(
            command,
            vault,
            [.. fields.Select(field => (field.Item, field.Field, $"given {to}{field.More}"))],
            VaultIdentity.Of(home, vault.Path).Key);
        var record = new GivenRecord(context, lines);

        if (lines.Count == 0 || record.TryAppend(lines, out var error))
        {
            return record;
        }

        context.Refuse(
            $"{command}: nothing was given, because keypaste couldn't log it first: {error.TrimEnd('.')}. "
            + $"Run it again once that file can be written, or set {KeypasteHome.EnvironmentVariable} to a folder keypaste can write.");
        return null;
    }

    /// <summary>Records that what the first lines say was given did not get out after all.</summary>
    internal void NotGiven()
    {
        if (!TryAppend([.. _lines.Select(line => line with { Decision = AuditDecision.Denied, Method = AuditMethod.Failed, Reason = $"not {line.Reason}, which failed" })], out var error))
        {
            _context.Stderr.WriteLine($"keypaste: the audit log still says it was given: {error}");
        }
    }

    private bool TryAppend(IReadOnlyList<AuditRecord> lines, out string error)
    {
        if (!AuditLog.TryOpen(KeypasteHome.AuditPath(_context.Environment.Get(KeypasteHome.EnvironmentVariable)), _context.Clock, out var log, out error))
        {
            return false;
        }

        using (log)
        {
            return log.TryAppendAll(lines, out error);
        }
    }
}
