using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Model;
using Xunit;

namespace Keypaste.Processes.Tests;

/// <summary>Built commands that open the vault themselves write to one log beside each other and beside its owner.</summary>
[Trait("Level", "Process")]
public sealed class TerminalReadLogTests : IDisposable
{
    private const string _entry = "work/GitHub";
    private const string _secret = "terminal-log-value-6b3e";

    private readonly Workspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    /// <summary>
    /// Every command is running, and waits for its master password, before any gets it, and the owner writes until the last has exited.
    /// The log is still one chain, and the vault's key vouches for every line.
    /// </summary>
    [Fact]
    public async Task Commands_reading_at_once_beside_the_owner_leave_one_signed_chain()
    {
        const int Commands = 5;
        _workspace.Add(_entry, _secret);
        var identity = VaultIdentity.Of(_workspace.Home, _workspace.Vault);

        using (var claimed = ClaimedVault.Open(_workspace.Vault, Workspace.Master))
        {
            AuditCheckpoint.WriteNewKey(claimed);
            claimed.Save();
        }

        using var vault = Vault.OpenReadOnly(_workspace.Vault, Workspace.Master);
        using var signing = VaultAuditSigning.WhileOpen(_workspace.OwnerLog, vault, identity);
        Assert.True(AuditLog.TryOpen(_workspace.OwnerLog, TimeProvider.System, out var owner, out var opened), opened);
        List<RunningProcess> gets = [];

        try
        {
            for (var i = 0; i < Commands; i++)
            {
                gets.Add(RunningProcess.Start(Built.Keypaste, _workspace.Environment, "get", _entry, "--reveal", "--vault", _workspace.Vault));
            }

            gets.ForEach(get => get.WaitForError("waiting for the master password"));

            using var done = new CancellationTokenSource();
            var writing = Task.Run(() => WriteUntil(owner, identity.Key, done.Token), TestContext.Current.CancellationToken);
            gets.ForEach(get => get.Send(Workspace.Master));
            var exits = gets.ConvertAll(get => get.WaitForExit());
            await done.CancelAsync();
            var ownersLines = await writing;

            Assert.All(exits, exit => Assert.Equal(0, exit));
            Assert.All(gets, get => Assert.Equal([_secret], get.Output));
            Assert.True(AuditReader.TryRead(_workspace.OwnerLog, out var lines, out _, out var error), error);
            Assert.Equal(Commands, lines.Count(line => line.Method == "master-password"));
            Assert.InRange(ownersLines, 1, int.MaxValue);

            var report = AuditChainVerifier.Verify(_workspace.OwnerLog, null, [AuditCheckpointKey.Read(vault, identity)!]);
            Assert.Equal((AuditChainVerdict.Intact, Commands + ownersLines, 0), (report.Verdict, report.SignedRecords, report.UnsignedRecords));
        }
        finally
        {
            gets.ForEach(get => get.Dispose());
            owner.Dispose();
        }
    }

    private static int WriteUntil(AuditLog owner, string vault, CancellationToken done)
    {
        var written = 0;

        while (!done.IsCancellationRequested)
        {
            var line = new AuditRecord
            {
                Tool = AuditTools.List,
                Client = new AuditClient(AuditActor.Agent, "claude-code", "1.0", null),
                Decision = AuditDecision.Denied,
                Method = AuditMethod.VaultLocked,
                Reason = "the owner's own line",
                Vault = vault,
            };
            Assert.True(owner.TryAppend(line, out var error), error);
            written++;
            Thread.Sleep(1);
        }

        return written;
    }
}
