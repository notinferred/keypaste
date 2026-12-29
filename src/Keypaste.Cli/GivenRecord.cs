using Keypaste.Cli.Output;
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
    private readonly string _command;
    private readonly IReadOnlyList<IVaultValue> _values;
    private readonly IReadOnlyList<AuditRecord> _lines;

    private GivenRecord(CliContext context, string command, IReadOnlyList<IVaultValue> values, IReadOnlyList<AuditRecord> lines) =>
        (_context, _command, _values, _lines) = (context, command, values, lines);

    /// <summary>Records every value about to be given, all of them or none, or says why the command gives nothing.</summary>
    /// <param name="context">Where a refusal goes, and whose home holds the log.</param>
    /// <param name="command">The command, as <c>keypaste get</c>.</param>
    /// <param name="vault">The open vault.</param>
    /// <param name="to">Where the values go.</param>
    /// <param name="values">The values; none writes no line.</param>
    /// <returns>The record, or null when it could not be written: the caller then gives nothing and exits <see cref="ExitCode.InternalError"/>.</returns>
    internal static GivenRecord? Write(CliContext context, string command, Vault vault, string to, params IReadOnlyList<IVaultValue> values)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var lines = RequestRecords.TerminalReads(
            command,
            vault,
            [.. values.SelectMany(value => value.Fields).Select(field => (field.Item, field.Name, $"given {to}{field.More}", field.Source))],
            VaultIdentity.Of(home, vault.Path).Key);
        var record = new GivenRecord(context, command, values, lines);

        if (lines.Count == 0 || record.TryAppend(lines, out var error))
        {
            return record;
        }

        context.Refuse(
            $"{command}: nothing was given, because keypaste couldn't log it first: {error.TrimEnd('.')}. "
            + $"Run it again once that file can be written, or set {KeypasteHome.EnvironmentVariable} to a folder keypaste can write.");
        return null;
    }

    /// <summary>Whether its lines are of this value.</summary>
    internal bool Names(IVaultValue value) => _values.Contains(value);

    /// <summary>Writes the values to standard output, or records how far they got and says why the command fails.</summary>
    /// <param name="write">Writes them, to the writer it is given alone.</param>
    /// <returns><see cref="ExitCode.Success"/>, or <see cref="ExitCode.InternalError"/> once it failed.</returns>
    internal int Print(Action<TextWriter> write)
    {
        using var output = new StartedWriter(_context.Stdout);

        try
        {
            write(output);
            output.Flush();
            return ExitCode.Success;
        }
        catch (IOException failure)
        {
            if (output.HasStarted)
            {
                CutShort();
            }
            else
            {
                NotGiven();
            }

            _context.Refuse($"{_command}: could not write {(output.HasStarted ? "all of it " : string.Empty)}to standard output: {failure.Message}");
            return ExitCode.InternalError;
        }
    }

    /// <summary>Records that what the first lines say was given did not get out after all.</summary>
    internal void NotGiven() => Add(line => line with { Decision = AuditDecision.Denied, Method = AuditMethod.Failed, Reason = $"not {line.Reason}, which failed" });

    // Granted still: any of the values may have got out, so none is said not to have.
    private void CutShort() => Add(line => line with { Method = AuditMethod.Failed, Reason = $"{line.Reason}, which failed partway, so it may be cut short or missing" });

    private void Add(Func<AuditRecord, AuditRecord> said)
    {
        if (_lines.Count > 0 && !TryAppend([.. _lines.Select(said)], out var error))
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
