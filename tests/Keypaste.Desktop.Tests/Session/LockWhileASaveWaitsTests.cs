using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Internal;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A lock does not wait for a save queued behind another save in this process: the queued save writes nothing and
/// its terminal edit is refused as locked, so the lock returns, its endpoint stopped, while the other still holds the
/// save gate.
/// </summary>
/// <remarks>Alone, because the save gate is the whole process's and these tests hold it.</remarks>
[Collection(nameof(SaveGateHeld))]
[Trait("Level", "Integration")]
public sealed class LockWhileASaveWaitsTests
{
    private const string _sentinel = "SENTINEL-QUEUED-SAVE-6d1f93";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_lock_refuses_a_terminal_edit_whose_save_waits_at_the_gate_and_returns_while_the_gate_is_held()
    {
        using var fixture = new TempVault();
#pragma warning disable CA2000 // The authority owns the session, as it does at launch.
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), null, () => new AllowsEdits());
#pragma warning restore CA2000

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }

        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _wait, Token);
        Assert.NotNull(client);
        var attached = await client.AttachAsync(new AttachRequest(fixture.Path_), Token);
        var edit = new EditRequest(new SetPassword(new EntryName(string.Empty, "example"), NewSecret.Of(_sentinel)))
        {
            Vault = fixture.Path_,
            Session = attached!.Session!,
        };

        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();

        void OnWaitingForGate(long holder)
        {
            if (holder == KeePassInterop.HeldByAFileOperation)
            {
                queued.TrySetResult();
            }
        }

        SaveClock.WaitingForGate += OnWaitingForGate;
        var holding = Task.Run(
            () => KeePassInterop.WhileNoSaveReplaces(() =>
            {
                held.SetResult();
                release.Wait(Token);
                return true;
            }),
            Token);

        try
        {
            await held.Task.WaitAsync(_wait, Token);
            var editing = client.EditAsync(edit, Token).AsTask();
            await queued.Task.WaitAsync(_wait, Token);

            await authority.Session.LockAsync(VaultLockReason.Manual).WaitAsync(_wait, Token);

            Assert.False(holding.IsCompleted, "the gate was given up before the lock returned");
            var reply = await editing.WaitAsync(_wait, Token);
            Assert.NotNull(reply);
            Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked), (reply.Decision, reply.Method));
        }
        finally
        {
            SaveClock.WaitingForGate -= OnWaitingForGate;
            release.Set();
            await holding;
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
    }

    /// <summary>
    /// With two vaults open, a change whose bytes were made before the lock is still refused, and named, when it reaches the gate while the
    /// other vault's save holds it; that other save finishes.
    /// </summary>
    [Fact]
    public async Task A_lock_refuses_a_change_already_made_ready_that_finds_another_vaults_save_at_the_gate()
    {
        using var fixture = new TempVault();
        using var elsewhere = new TempVault();
        using var session = Opened(fixture);
        using var other = Opened(elsewhere);
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, edit) => lost.Add(edit);
        var before = await File.ReadAllBytesAsync(fixture.Path_, Token);
        using var ready = LockDuringASaveTests.Held.At(session.Unlocked!, "making");
        var saving = session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        ready.WaitUntilReached();
        using var writing = LockDuringASaveTests.Held.At(other.Unlocked!, "writing");
        var otherSaving = other.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        writing.WaitUntilReached();

        await session.LockAsync(VaultLockReason.Idle).WaitAsync(_wait, Token);
        ready.Release();

        Assert.Equal(WriteOutcome.Locked, (await saving.WaitAsync(_wait, Token)).Outcome);
        Assert.False(otherSaving.IsCompleted, "the other vault's save had already left the gate");
        Assert.Single(lost);
        writing.Release();
        Assert.Equal(WriteOutcome.Saved, (await otherSaving.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.Path_, Token));
    }

    private static readonly EntryName _example = new(string.Empty, "example");

    private static AppVaultSession Opened(TempVault fixture)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        return session;
    }

    /// <summary>A person who allows every terminal edit at once.</summary>
    private sealed class AllowsEdits : IApprovalChannel
    {
        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ApprovalAnswer.NoChannel);

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
    }
}

[CollectionDefinition(nameof(SaveGateHeld), DisableParallelization = true)]
public sealed class SaveGateHeld;
