using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// A temporary <c>KEYPASTE_HOME</c>, with a real audit log written into it the way the bridge
/// writes one.
/// </summary>
/// <remarks>
/// A real log rather than a hand-written file, because what the activity view is judged on is
/// whether it says the same thing as <c>keypaste log</c> about the same bytes — and a fixture whose
/// hash chain was faked would be a fixture that cannot be verified, which is the state this view is
/// supposed to be able to tell apart from an intact one.
/// </remarks>
internal sealed class TempAuditHome : IDisposable
{
    /// <summary>The reason keypaste records against every fixture record.</summary>
    /// <remarks>
    /// Named because <see cref="Alter"/> edits it: it is text the log carries verbatim, so changing
    /// it changes the bytes the record's hash covers without changing anything else.
    /// </remarks>
    internal const string Reason = "approved by the person at the keyboard";

    internal TempAuditHome() =>
        Home = Directory.CreateTempSubdirectory("keypaste-app-log-tests-").FullName;

    /// <summary>The directory <c>KEYPASTE_HOME</c> would name.</summary>
    internal string Home { get; }

    /// <summary>Where the log is, resolved the way the app resolves it.</summary>
    internal string LogPath => KeypasteHome.AuditPath(Home);

    /// <summary>Appends one granted record per entry named.</summary>
    internal void Append(params string[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(AppClock.Start), out var log, out var error), error);

        using (log)
        {
            foreach (var entry in entries)
            {
                Assert.True(log.TryAppend(Record(entry), out var failure), failure);
            }
        }
    }

    /// <summary>Appends one granted record with the clock reading <paramref name="at"/>, which may be behind the last.</summary>
    internal void AppendAt(DateTimeOffset at, string entry)
    {
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(at), out var log, out var error), error);

        using (log)
        {
            Assert.True(log.TryAppend(Record(entry), out var failure), failure);
        }
    }

    /// <summary>Appends the records given, in order, through the real writer.</summary>
    internal void Write(params AuditRecord[] records)
    {
        ArgumentNullException.ThrowIfNull(records);
        Assert.True(AuditLog.TryOpen(LogPath, new ManualClock(AppClock.Start), out var log, out var error), error);

        using (log)
        {
            foreach (var record in records)
            {
                Assert.True(log.TryAppend(record, out var failure), failure);
            }
        }
    }

    /// <summary>Appends one granted record per entry named, as keypaste 1.0.0 wrote them, with no signature.</summary>
    internal void AppendReleased(params string[] entries) =>
        ReleasedAuditLog.Append(LogPath, [.. entries.Select(Record)]);

    /// <summary>Appends a 1.0.0 checkpoint signed with <paramref name="key"/>, as that release's owner wrote one.</summary>
    internal void Checkpoint(AuditCheckpointKey key) => ReleasedAuditLog.Checkpoint(LogPath, key);

    /// <summary>Appends one granted record per entry named, about the key's vault, signed with <paramref name="key"/> as its unlocked owner signs.</summary>
    internal void AppendSigned(AuditCheckpointKey key, params string[] entries)
    {
        using var signing = AuditSigners.Register(LogPath, key.Vault, () => key with { Key = (byte[])key.Key.Clone() });
        Write([.. entries.Select(entry => Record(entry) with { Vault = key.Vault })]);
    }

    /// <summary>
    /// Changes the first record's text without touching its hash — a careless edit, which is the
    /// thing the chain exists to detect.
    /// </summary>
    /// <remarks>
    /// The line endings are rewritten by hand rather than left to
    /// <see cref="File.WriteAllLines(string, string[])"/>, which would use CRLF on Windows and have
    /// the file reported as re-saved as well as edited.
    /// </remarks>
    internal void Alter()
    {
        var lines = File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        lines[0] = lines[0].Replace(Reason, Reason + ".", StringComparison.Ordinal);

        File.WriteAllText(LogPath, string.Join('\n', lines) + '\n');
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Home, recursive: true);
        }
        catch (IOException)
        {
            // A test that cannot clean up its temporary directory has still made its point.
        }
    }

    private static AuditRecord Record(string entry) => new()
    {
        Tool = "get_credential",
        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.2.3", "work-laptop"),
        Args = AuditArgs.ForCredentialRequest(entry, "password", "deploying the staging site"),
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Prompt,
        Reason = Reason,
        Exposure = ["env/**"],
    };
}
