using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app starts, holds and ends its session authority, and says what agents meet as the authority
/// answering them says it, over the app's real endpoint.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AppAuthorityTests
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _absent = TimeSpan.FromMilliseconds(300);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_status_follows_the_authority_from_launch_through_lock_and_quit()
    {
        using var fixture = new TempVault();
        var authority = Launch(fixture);

        try
        {
            Assert.IsType<AuthorityStatus.Locked>(authority.Status);

            Unlock(authority.Session, fixture.Path_);
            var first = await AssertServedAsync(authority, fixture.Path_);

            authority.Session.Lock(VaultLockReason.Manual);
            Assert.IsType<AuthorityStatus.Locked>(authority.Status);
            await AssertAbsentAsync(first.Endpoint);
            AssertNobodyHolds(fixture);

            Unlock(authority.Session, fixture.Path_);
            var second = await AssertServedAsync(authority, fixture.Path_);
            Assert.NotEqual(first.Session, second.Session);

            authority.Dispose();
            Assert.IsType<AuthorityStatus.Locked>(authority.Status);
            await AssertAbsentAsync(second.Endpoint);
            AssertNobodyHolds(fixture);
        }
        finally
        {
            authority.Dispose();
        }
    }

    /// <summary>A request waiting for a reload counts in the line the app's locked vaults hold requests in, so one asker's limit spans both.</summary>
    [Fact]
    public void Each_unlock_serves_with_the_apps_one_line()
    {
        using var fixture = new TempVault();
        var line = new WaitingToUnlock(TimeProvider.System);
        SessionAuthority? serving = null;
#pragma warning disable CA2000 // The authority owns the session, as it does at launch.
        using var authority = new AppAuthority(
            new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home),
            null,
            () => new NobodyToAsk(),
            started: started => serving = started,
            line: line);
#pragma warning restore CA2000

        Unlock(authority.Session, fixture.Path_);

        Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        Assert.Same(line, serving!.Line);
    }

    /// <summary>
    /// An item an agent holds until the vault locks is named on Agents whatever case its ID is spelled in: the held answer keeps it in
    /// lower case, the vault only in upper case.
    /// </summary>
    [Fact]
    public void An_item_is_named_by_its_id_in_either_case()
    {
        using var fixture = new TempVault();
        using var authority = Launch(fixture);
        Unlock(authority.Session, fixture.Path_);
        Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        string id;
        string title;

        using (var read = authority.Session.Read())
        {
            var entry = read.Vault!.ReadEntries()[0];
            id = entry.Uuid!;
            title = entry.Title;
        }

        Assert.EndsWith(title, authority.ItemShown(id.ToLowerInvariant()), StringComparison.Ordinal);
        Assert.Equal(authority.ItemShown(id), authority.ItemShown(id.ToLowerInvariant()));
    }

    [Fact]
    public void Past_the_idle_deadline_the_status_is_not_serving_although_the_listener_is_up()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Launch(fixture, clock);
        Unlock(authority.Session, fixture.Path_);
        Assert.IsType<AuthorityStatus.Serving>(authority.Status);

        clock.AdvanceWallOnly(AppVaultSession.DefaultIdleTimeout + TimeSpan.FromMinutes(1));

        Assert.IsNotType<AuthorityStatus.Serving>(authority.Status);
    }

    [Fact]
    public void An_endpoint_that_cannot_be_named_is_reported_while_the_vault_is_unlocked()
    {
        using var fixture = new TempVault();
        using var authority = Launch(fixture, approverOverride: "not/a/pipe");
        Unlock(authority.Session, fixture.Path_);

        var status = Assert.IsType<AuthorityStatus.NotServing>(authority.Status);
        Assert.Contains("cannot name a pipe", status.Reason, StringComparison.Ordinal);
        Assert.StartsWith("Agents cannot reach this vault:", AgentActivityViewModel.Describe(status), StringComparison.Ordinal);
    }

    /// <summary>
    /// On macOS each unlock serves the app's own Runs on its launch endpoint, though agents cannot reach
    /// the vault, a lock ends it and the next unlock serves the same name again; elsewhere the
    /// app's launches need none, so none is served.
    /// </summary>
    [Fact]
    public async Task On_macOS_each_unlock_serves_the_launch_endpoint_whatever_agents_meet_and_a_lock_ends_it()
    {
        using var fixture = new TempVault();
        using var authority = Launch(fixture, approverOverride: "not/a/pipe");
        Unlock(authority.Session, fixture.Path_);
        Assert.IsType<AuthorityStatus.NotServing>(authority.Status);
        var claim = new LaunchClaim(
            "dev", EnvProfileNames.Default, fixture.Home, ["/bin/sh", "-c", TerminalLaunch.RunScript, "keypaste", "make"], new EnvPreview("dev", []));
        var unlock = authority.Session.Lifetime!.Id;

        if (!OperatingSystem.IsMacOS())
        {
            Assert.Null(authority.IssueLaunch(claim, unlock));
            return;
        }

        Assert.Null(authority.LaunchFailure);
        var first = authority.IssueLaunch(claim, unlock)?.Endpoint ?? throw new InvalidOperationException("no pass was issued");
        Assert.StartsWith(LaunchEndpoint.Prefix, first, StringComparison.Ordinal);

        await using (var client = await ApproverClient.TryConnectAsync(first, _connect, Token))
        {
            Assert.NotNull(client);
            Assert.Equal(unlock, (await client.AttachAsync(new AttachRequest(fixture.Path_), Token))?.Session);
        }

        authority.Session.Lock(VaultLockReason.Manual);
        Assert.Null(authority.IssueLaunch(claim, unlock));
        await AssertAbsentAsync(first);

        Unlock(authority.Session, fixture.Path_);
        Assert.Equal(first, authority.IssueLaunch(claim, authority.Session.Lifetime!.Id)?.Endpoint);

        await using var again = await ApproverClient.TryConnectAsync(first, _connect, Token);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task A_vault_a_keypaste_command_has_open_is_refused_and_the_status_names_it()
    {
        using var fixture = new TempVault();
        using var authority = Launch(fixture);
        var command = $"a keypaste command (process {Environment.ProcessId})";
        var unlocked = 0;
        using var model = new UnlockViewModel(authority.Session, fixture.Home, new FakeVaultFilePicker(), () => unlocked++);
        Assert.True(model.Offer(fixture.Path_));

        Assert.True(VaultClaim.TryAcquire(fixture.Home, fixture.Path_, OwnerKind.CommandLine, out var claim, out _));

        using (claim)
        {
            Type(model, TempVault.Password);
            await model.UnlockAsync();

            Assert.Equal(0, unlocked);
            Assert.Contains(command, model.Message, StringComparison.Ordinal);
            Assert.Equal($"A keypaste command (process {Environment.ProcessId}) has this vault open.", model.Owner);

            var held = Assert.IsType<AuthorityStatus.HeldBy>(authority.Status);
            Assert.Equal(OwnerKind.CommandLine, held.Owner.Kind);
            Assert.Equal($"A keypaste command (process {Environment.ProcessId}) has this vault open, so agents can't reach it here.", AgentActivityViewModel.Describe(held));

            Type(model, "x");
            Assert.False(model.HasMessage);
            Assert.True(model.HasOwner);
        }

        model.ClearPassword();
        Type(model, TempVault.Password);
        await model.UnlockAsync();

        Assert.Equal(1, unlocked);
        Assert.False(model.HasOwner);
        Assert.IsType<AuthorityStatus.Serving>(authority.Status);
    }

    /// <summary>The owner line, the refusal naming the holder and the status say who holds the vault only while it is held, with nothing typed or pressed (F04).</summary>
    [Fact]
    public async Task Once_the_holder_lets_the_vault_go_the_owner_line_and_the_status_clear()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Launch(fixture, clock);
        using var model = new UnlockViewModel(authority.Session, fixture.Home, new FakeVaultFilePicker(), () => { });
        Assert.True(model.Offer(fixture.Path_));

        Assert.True(VaultClaim.TryAcquire(fixture.Home, fixture.Path_, OwnerKind.CommandLine, out var claim, out _));

        using (claim)
        {
            Type(model, TempVault.Password);
            await model.UnlockAsync();
            Assert.True(model.HasOwner);
            Assert.Contains("a keypaste command", model.Message, StringComparison.Ordinal);

            clock.Advance(AppVaultSession.HolderCheck);

            Assert.True(model.HasOwner, "the owner line went while the holder still held the vault");
            Assert.True(model.HasMessage, "the refusal went while the holder still held the vault");
            Assert.IsType<AuthorityStatus.HeldBy>(authority.Status);
        }

        clock.Advance(AppVaultSession.HolderCheck);

        Assert.False(model.HasOwner);
        Assert.False(model.HasMessage, "the refusal still names a holder that has gone");
        Assert.IsType<AuthorityStatus.Locked>(authority.Status);
        Assert.False(authority.Session.IsUnlocked);
        AssertNobodyHolds(fixture);
    }

    [Fact]
    public async Task Quitting_answers_a_waiting_request_as_locked_before_the_endpoint_stops()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var prompt = new HeldPrompt();
        var authority = Launch(fixture, prompt: () => prompt);

        try
        {
            Unlock(authority.Session, fixture.Path_);
            var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);

            await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(client);
            var attached = await client.AttachAsync(new AttachRequest(fixture.Path_), Token);
            var pending = client.RequestAsync(Request(fixture.Path_, attached!.Session!), Token).AsTask();
            await prompt.Waiting.WaitAsync(_connect, Token);

            authority.Dispose();
            var reply = await pending.WaitAsync(_connect, Token);

            Assert.NotNull(reply);
            Assert.Equal(AuditDecision.Denied, reply.Decision);
            Assert.Equal(AuditMethod.VaultLocked, reply.Method);
            Assert.Equal(serving.Session, reply.Session);
            Assert.Null(reply.Value);
        }
        finally
        {
            authority.Dispose();
        }
    }

    /// <summary>Composes the authority as launch does, around a session on <paramref name="fixture"/>'s home.</summary>
    private static AppAuthority Launch(
        TempVault fixture,
        ManualClock? clock = null,
        string? approverOverride = null,
        Func<IApprovalChannel>? prompt = null)
    {
        // The authority owns the session, as it does at launch.
#pragma warning disable CA2000
        return new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock ?? new ManualClock(AppClock.Start), home: fixture.Home), approverOverride, prompt ?? (() => new NobodyToAsk()));
#pragma warning restore CA2000
    }

    private static async Task<AuthorityStatus.Serving> AssertServedAsync(AppAuthority authority, string vault)
    {
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        Assert.Equal(authority.Session.SessionId, serving.Session);
        Assert.Equal(OwnerKind.DesktopApp, serving.Owner.Kind);
        Assert.Equal(Environment.ProcessId, serving.Owner.ProcessId);
        Assert.Empty(AgentActivityViewModel.Describe(serving));

        await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
        Assert.NotNull(client);
        var attached = await client.AttachAsync(new AttachRequest(vault), Token);
        Assert.NotNull(attached);
        Assert.Equal(serving.Session, attached.Session);
        return serving;
    }

    private static async Task AssertAbsentAsync(string endpoint)
    {
        await using var client = await ApproverClient.TryConnectAsync(endpoint, _absent, Token);
        Assert.Null(client);
    }

    private static void AssertNobodyHolds(TempVault fixture)
    {
        Assert.True(VaultClaim.TryAcquire(fixture.Home, fixture.Path_, OwnerKind.CommandLine, out var claim, out var refusal), refusal);
        claim.Dispose();
    }

    private static void Unlock(AppVaultSession session, string path)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
    }

    private static void Type(UnlockViewModel model, string text)
    {
        foreach (var c in text)
        {
            model.Type(c);
        }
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

    /// <summary>A person in front of the prompt who never answers.</summary>
    private sealed class HeldPrompt : IApprovalChannel
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Waiting => _waiting.Task;

        public async ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            _waiting.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Withdrawn, which is what the test is waiting to see answered.
            }

            return ApprovalAnswer.Denied;
        }
    }
}
