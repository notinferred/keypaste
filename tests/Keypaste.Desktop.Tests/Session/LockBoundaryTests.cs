using System.IO.Pipes;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Every kind of lock the app takes is the one transition that withdraws what an agent has waiting,
/// zeroes its grants and refuses what has not been released, over the app's real endpoint.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LockBoundaryTests
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _absent = TimeSpan.FromMilliseconds(300);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Quitting is AppAuthorityTests', through the composition launch runs.
    public static TheoryData<string> Locks => ["manual", "slept", "screen locked", "idle"];

    [Theory]
    [MemberData(nameof(Locks))]
    public async Task A_request_waiting_for_a_person_is_denied_as_locked_by_every_kind_of_lock(string kind)
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var clock = new ManualClock(AppClock.Start);
        var prompt = new ScriptedPrompt { Hold = true };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var host = new SessionHost(session, approverOverride: null, () => prompt);
        Unlock(session, fixture.Path_);

        await using var client = await ConnectAsync(host);
        var attached = await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token);
        var pending = client.RequestAsync(Request(fixture.Path_, attached!.Session!), Token).AsTask();
        await prompt.Waiting.WaitAsync(_connect, Token);

        switch (kind)
        {
            case "manual":
                session.Lock(VaultLockReason.Manual);
                break;
            case "slept":
                session.Lock(VaultLockReason.Slept);
                break;
            case "screen locked":
                session.Lock(VaultLockReason.ScreenLocked);
                break;
            case "idle":
                clock.Advance(AppVaultSession.DefaultIdleTimeout);
                break;
        }

        var reply = await pending.WaitAsync(_connect, Token);

        Assert.False(session.IsUnlocked);
        Assert.NotNull(reply);
        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal(AuditMethod.VaultLocked, reply.Method);
        Assert.Equal(attached.Session, reply.Session);
        Assert.Null(reply.Value);
        Assert.True(prompt.Withdrawn);
    }

    [Fact]
    public async Task A_lock_answers_a_request_whose_prompt_comes_down_late_before_the_endpoint_stops()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var prompt = new ScriptedPrompt { Hold = true, ComesDownAfter = TimeSpan.FromSeconds(3) };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var host = new SessionHost(session, approverOverride: null, () => prompt);
        Unlock(session, fixture.Path_);
        var endpoint = host.Endpoint!;

        await using var client = await ConnectAsync(host);
        var attached = await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token);
        var pending = client.RequestAsync(Request(fixture.Path_, attached!.Session!), Token).AsTask();
        await prompt.Waiting.WaitAsync(_connect, Token);

        session.Lock(VaultLockReason.Manual);
        await using var afterLock = await ApproverClient.TryConnectAsync(endpoint, _absent, Token);
        var reply = await pending.WaitAsync(_connect, Token);

        Assert.Null(afterLock);
        Assert.NotNull(reply);
        Assert.Equal(AuditMethod.VaultLocked, reply.Method);
        Assert.True(prompt.Withdrawn);
    }

    [Fact]
    public async Task A_lock_does_not_wait_for_a_client_that_neither_reads_nor_hangs_up()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var prompt = new ScriptedPrompt { Hold = true };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
#pragma warning disable CA2000 // Disposed only once the lock has returned, because disposing waits for a lock still running.
        var host = new SessionHost(session, approverOverride: null, () => prompt);
#pragma warning restore CA2000
        Unlock(session, fixture.Path_);
        var endpoint = host.Endpoint!;

        await using var pipe = new NamedPipeClientStream(
            ".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(_connect, Token);
        using var framer = new MessageFramer(pipe, ownsStream: false);
        await framer.WriteAsync(ApproverProtocol.Encode(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }), Token);
        Assert.NotNull(await framer.ReadAsync(Token));
        await framer.WriteAsync(ApproverProtocol.Encode(Request(fixture.Path_, session.SessionId!)), Token);
        await prompt.Waiting.WaitAsync(_connect, Token);

        var locking = Task.Run(() => session.Lock(VaultLockReason.Manual), Token);
        await locking.WaitAsync(_connect, Token);
        host.Dispose();
        await using var afterLock = await ApproverClient.TryConnectAsync(endpoint, _absent, Token);

        Assert.Null(afterLock);
        Assert.True(prompt.Withdrawn);
    }

    [Fact]
    public async Task A_request_after_sleeping_past_the_deadline_is_refused_and_locks_the_vault()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var clock = new ManualClock(AppClock.Start);
        var prompt = new ScriptedPrompt { Answer = ApprovalAnswer.ApprovedOnce };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var host = new SessionHost(session, approverOverride: null, () => prompt);
        Unlock(session, fixture.Path_);

        await using var client = await ConnectAsync(host);
        var attached = await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token);

        clock.AdvanceWallOnly(AppVaultSession.DefaultIdleTimeout + TimeSpan.FromMinutes(1));
        var reply = await client.RequestAsync(Request(fixture.Path_, attached!.Session!), Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditMethod.VaultLocked, reply.Method);
        Assert.Null(reply.Value);
        Assert.Equal(0, prompt.Asked);
        await WaitUntilAsync(() => !session.IsUnlocked);
    }

    [Fact]
    public async Task Agent_requests_do_not_move_the_idle_deadline()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var host = new SessionHost(session, approverOverride: null, () => new NobodyToAsk());
        Unlock(session, fixture.Path_);

        await using var client = await ConnectAsync(host);
        var attached = await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token);
        var id = attached!.Session!;

        for (var minute = 1; minute < AppVaultSession.DefaultIdleTimeout.TotalMinutes; minute++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));

            var listing = await client.ListAsync(new NamesRequest(["**"]) { ClientLabel = TempVault.Agent, Vault = fixture.Path_, Session = id }, Token);
            var refused = await client.RequestAsync(Request(fixture.Path_, id), Token);

            Assert.True(listing!.VaultUnlocked);
            Assert.Equal(AuditMethod.NoApprover, refused!.Method);
        }

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void A_lifetime_that_ended_cannot_reach_the_vault_a_later_unlock_opened()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(session, fixture.Path_);
        var before = session.Lifetime!;

        session.Lock(VaultLockReason.Manual);
        Unlock(session, fixture.Path_);

        Assert.False(before.IsLive);
        Assert.Null(session.UnlockedFor(before));
        Assert.NotNull(session.UnlockedFor(session.Lifetime!));
    }

    private static CredentialRequest Request(string vault, string session) => new()
    {
        Entry = "example",
        Field = "password",
        Reason = "deploy",
        Exposure = ["**"],
        ClientLabel = TempVault.Agent,
        Vault = vault,
        Session = session,
    };

    private static void Unlock(AppVaultSession session, string path)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
    }

    private static async Task<ApproverClient> ConnectAsync(SessionHost host)
    {
        Assert.NotNull(host.Endpoint);
        var client = await ApproverClient.TryConnectAsync(host.Endpoint, _connect, Token);
        Assert.NotNull(client);
        return client;
    }

    private static Task WaitUntilAsync(Func<bool> condition) =>
        Eventually.HoldsAsync(condition, _connect, "the condition never held");

    /// <summary>A person who answers as told, or who has not answered yet.</summary>
    private sealed class ScriptedPrompt : IApprovalChannel
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        internal bool Hold { get; init; }

        internal TimeSpan ComesDownAfter { get; init; }

        internal int Asked { get; private set; }

        internal bool Withdrawn { get; private set; }

        internal Task Waiting => _waiting.Task;

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            Asked++;

            if (!Hold)
            {
                return new CardAnswer(Answer);
            }

            _waiting.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Withdrawn = true;
            }

            await Task.Delay(ComesDownAfter, Token).ConfigureAwait(false);
            return new CardAnswer(ApprovalAnswer.Denied);
        }
    }
}
