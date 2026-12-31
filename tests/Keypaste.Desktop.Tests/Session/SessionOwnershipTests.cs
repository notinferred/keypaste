using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app owns the vault it unlocks: a second owner is refused by name before the password is
/// tried, and the unlocked vault is served to <c>keypaste mcp</c> on its endpoint.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionOwnershipTests
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void A_vault_another_session_holds_is_refused_before_the_password_is_tried()
    {
        using var fixture = new TempVault();
        using var first = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var second = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);

        Assert.Equal(UnlockOutcome.Opened, Unlock(first, fixture.Path_, TempVault.Password));

        Assert.Equal(UnlockOutcome.HeldElsewhere, Unlock(second, fixture.Path_, "not-the-password"));
        Assert.Equal(UnlockOutcome.HeldElsewhere, Unlock(second, fixture.Path_, TempVault.Password));
        Assert.False(second.IsUnlocked);
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"the keypaste desktop app (process {Environment.ProcessId})"),
            second.HeldElsewhere,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Locking_gives_the_vault_up_and_the_next_unlock_is_a_new_session()
    {
        using var fixture = new TempVault();
        using var first = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var second = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);

        Unlock(first, fixture.Path_, TempVault.Password);
        var before = first.SessionId;
        first.Lock(VaultLockReason.Manual);

        Assert.Null(first.SessionId);
        Assert.Equal(UnlockOutcome.Opened, Unlock(second, fixture.Path_, TempVault.Password));
        Assert.NotNull(second.SessionId);
        Assert.NotEqual(before, second.SessionId);
    }

    [Fact]
    public void A_wrong_password_does_not_keep_the_vault_held()
    {
        using var fixture = new TempVault();
        using var first = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var second = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);

        Assert.Equal(UnlockOutcome.WrongPassword, Unlock(first, fixture.Path_, "not-the-password"));
        Assert.Equal(UnlockOutcome.Opened, Unlock(second, fixture.Path_, TempVault.Password));
    }

    [Fact]
    public async Task The_unlock_screen_names_the_process_holding_the_vault()
    {
        using var fixture = new TempVault();
        using var first = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var second = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        Unlock(first, fixture.Path_, TempVault.Password);

        var unlocked = 0;
        using var model = new UnlockViewModel(second, fixture.Home, new FakeVaultFilePicker(), () => unlocked++);
        Assert.True(model.Offer(fixture.Path_));

        foreach (var c in TempVault.Password)
        {
            model.Type(c);
        }

        await model.UnlockAsync();

        Assert.Equal(0, unlocked);
        Assert.StartsWith("This vault is already unlocked in the keypaste desktop app (process", model.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_unlocked_vault_is_served_on_its_endpoint_and_stops_being_served_on_lock()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        PutInProject(fixture);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var host = new SessionHost(session, approverOverride: null, () => new NobodyToAsk());

        Assert.Null(host.Endpoint);
        Unlock(session, fixture.Path_, TempVault.Password);
        var endpoint = host.Endpoint;
        Assert.NotNull(endpoint);

        await using (var client = await ApproverClient.TryConnectAsync(endpoint, _connect, Token))
        {
            Assert.NotNull(client);

            var attached = await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token);
            Assert.NotNull(attached);
            Assert.Equal(session.SessionId, attached.Session);

            var listing = await client.ListAsync(Listing(fixture.Path_, attached.Session!), Token);
            Assert.NotNull(listing);
            Assert.Equal([new EntryName(string.Empty, "example")], listing.Names.Select(entry => entry.Name));
            Assert.Equal(session.SessionId, listing.Session);
        }

        session.Lock(VaultLockReason.Manual);

        Assert.Null(host.Endpoint);
        await using var afterLock = await ApproverClient.TryConnectAsync(endpoint, TimeSpan.FromMilliseconds(300), Token);
        Assert.Null(afterLock);
    }

    /// <summary>
    /// The app records every request it answers in its home's log. One it cannot open refuses what it
    /// would have released, and the next request tries it again, so mending the file needs no new unlock.
    /// </summary>
    [Fact]
    public async Task A_log_that_could_not_be_opened_is_tried_again_on_the_next_request()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        PutInProject(fixture);
        var log = KeypasteHome.AuditPath(fixture.Home);
        Directory.CreateDirectory(log);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home);
        using var host = new SessionHost(session, approverOverride: null, () => new NobodyToAsk());
        Unlock(session, fixture.Path_, TempVault.Password);

        await using var client = await ApproverClient.TryConnectAsync(host.Endpoint!, _connect, Token);
        Assert.NotNull(client);
        var attached = (await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token))?.Session;
        Assert.NotNull(attached);

        var refused = await client.ListAsync(Listing(fixture.Path_, attached), Token);
        Directory.Delete(log);
        var listed = await client.ListAsync(Listing(fixture.Path_, attached), Token);

        Assert.NotNull(refused);
        Assert.False(refused.Recorded);
        Assert.Empty(refused.Names);
        Assert.NotNull(listed);
        Assert.True(listed.Recorded);
        Assert.Equal([new EntryName(string.Empty, "example")], listed.Names.Select(entry => entry.Name));
        Assert.Contains("\"tool\":\"list_entry_names\"", Assert.Single(ReadShared(log)), StringComparison.Ordinal);
    }

    /// <summary>
    /// While the log will not open, Agents and the sidebar say every request is refused, read from the
    /// last refusal, and the sidebar's Agents dot shows danger rather than ok: an unlock alone creates no
    /// log and says nothing, and a mended log clears it at the next request.
    /// </summary>
    [Fact]
    public async Task Agents_says_when_the_log_could_not_be_opened_and_an_unlock_alone_opens_none()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var log = KeypasteHome.AuditPath(fixture.Home);
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture.Path_, TempVault.Password);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var dot = shell.FootPlaces.Single(item => item.HasDot);

        Assert.False(File.Exists(log));
        Assert.Null(authority.LastAuditFailure);
        Assert.Equal((true, false), (dot.DotLive, dot.DotDanger));

        using VaultAgents agents = new(authority, log, clock, action => action());
        Assert.Null(agents.Refusal);

        Directory.CreateDirectory(log);
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
        Assert.NotNull(client);
        var attached = (await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token))?.Session;
        Assert.NotNull(attached);
        var refused = await client.ListAsync(Listing(fixture.Path_, attached), Token);
        Assert.NotNull(refused);
        Assert.False(refused.Recorded);

        clock.Advance(TimeSpan.FromSeconds(1));

        var failure = authority.LastAuditFailure;
        Assert.NotNull(failure);
        Assert.Equal("the audit log won't open", shell.AgentsDetail);
        Assert.Equal((false, true), (dot.DotLive, dot.DotDanger));
        agents.Refresh();
        Assert.Equal(new AgentsRefusal(IsLog: true, failure), agents.Refusal);

        Directory.Delete(log);
        var listed = await client.ListAsync(Listing(fixture.Path_, attached), Token);
        Assert.NotNull(listed);
        Assert.True(listed.Recorded);

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(authority.LastAuditFailure);
        agents.Refresh();
        Assert.Null(agents.Refusal);
        Assert.StartsWith("Agents · Answering agents", dot.RailTip, StringComparison.Ordinal);
        Assert.Equal((true, false), (dot.DotLive, dot.DotDanger));
    }

    /// <summary>
    /// The pop-up is once per failure: agents retrying, a timed-out toast and a lock and unlock with the
    /// log still broken raise nothing further.
    /// </summary>
    [Fact]
    public async Task A_log_that_will_not_open_pops_up_once_however_often_agents_retry_or_the_vault_relocks()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var log = KeypasteHome.AuditPath(fixture.Home);
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Directory.CreateDirectory(log);
        Unlock(authority.Session, fixture.Path_, TempVault.Password);

        using (var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock))
        {
            Assert.Empty(shell.Toasts.Shown);

            for (var retry = 0; retry < 3; retry++)
            {
                await RefusedRequestAsync(authority, fixture.Path_);
                clock.Advance(TimeSpan.FromSeconds(1));
                var shown = Assert.Single(shell.Toasts.Shown);
                Assert.True(shown.IsWarning);
                Assert.Contains("audit log won't open", shown.Message, StringComparison.Ordinal);
                Assert.Contains("Fix the log file", shown.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(fixture.Home, shown.Message, StringComparison.Ordinal);
            }

            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Empty(shell.Toasts.Shown);

            await RefusedRequestAsync(authority, fixture.Path_);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Empty(shell.Toasts.Shown);
        }

        authority.Session.Lock(VaultLockReason.Manual);
        Unlock(authority.Session, fixture.Path_, TempVault.Password);

        using var after = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        await RefusedRequestAsync(authority, fixture.Path_);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.NotNull(authority.LastAuditFailure);
        Assert.Empty(after.Toasts.Shown);
    }

    /// <summary>
    /// A log that opened and later fails again is a new failure. An open log stays open until the lock,
    /// so that is the only way one can come back.
    /// </summary>
    [Fact]
    public async Task A_log_that_opened_and_fails_again_pops_up_again()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var log = KeypasteHome.AuditPath(fixture.Home);
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Directory.CreateDirectory(log);
        Unlock(authority.Session, fixture.Path_, TempVault.Password);

        using (var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock))
        {
            await RefusedRequestAsync(authority, fixture.Path_);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Single(shell.Toasts.Shown);

            Directory.Delete(log);
            await ListedRequestAsync(authority, fixture.Path_);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Null(authority.LastAuditFailure);
            Assert.Single(shell.Toasts.Shown);
        }

        authority.Session.Lock(VaultLockReason.Manual);
        File.Delete(log);
        Directory.CreateDirectory(log);
        Unlock(authority.Session, fixture.Path_, TempVault.Password);

        using var after = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        Assert.Empty(after.Toasts.Shown);

        await RefusedRequestAsync(authority, fixture.Path_);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Contains("audit log won't open", Assert.Single(after.Toasts.Shown).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A log that opened and later cannot be written refuses each release and tells the person once, with its own
    /// reason, until a line is written.
    /// </summary>
    [Fact]
    public async Task A_log_that_stops_being_written_pops_up_once_and_stays_on_Agents_until_a_write_succeeds()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var writeLock = KeypasteHome.AuditPath(fixture.Home) + ".lock";
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture.Path_, TempVault.Password);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var dot = shell.FootPlaces.Single(item => item.HasDot);

        await ListedRequestAsync(authority, fixture.Path_);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(authority.LastAuditFailure);
        Assert.Empty(shell.Toasts.Shown);

        using (new FileStream(writeLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            for (var retry = 0; retry < 2; retry++)
            {
                await RefusedRequestAsync(authority, fixture.Path_);
                clock.Advance(TimeSpan.FromSeconds(1));
                var shown = Assert.Single(shell.Toasts.Shown);
                Assert.True(shown.IsWarning);
                Assert.Contains("can't write its audit log", shown.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(fixture.Home, shown.Message, StringComparison.Ordinal);
            }

            clock.Advance(TimeSpan.FromSeconds(1));

            var failure = authority.LastAuditFailure;
            Assert.NotNull(failure);
            Assert.Contains("locked by another keypaste process", failure, StringComparison.Ordinal);
            using VaultAgents agents = new(authority, KeypasteHome.AuditPath(fixture.Home), clock, action => action());
            Assert.Equal(new AgentsRefusal(IsLog: true, failure), agents.Refusal);
            Assert.Equal("the audit log can't be written", shell.AgentsDetail);
            Assert.Equal((false, true), (dot.DotLive, dot.DotDanger));
        }

        await ListedRequestAsync(authority, fixture.Path_);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(authority.LastAuditFailure);
        Assert.StartsWith("Agents · Answering agents", dot.RailTip, StringComparison.Ordinal);
        Assert.Equal((true, false), (dot.DotLive, dot.DotDanger));
    }

    /// <summary>A write that succeeded ends the failure, so the next failure is told again.</summary>
    [Fact]
    public async Task A_log_that_fails_to_write_again_after_a_write_succeeded_pops_up_again()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var writeLock = KeypasteHome.AuditPath(fixture.Home) + ".lock";
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture.Path_, TempVault.Password);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        await ListedRequestAsync(authority, fixture.Path_);

        using (new FileStream(writeLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await RefusedRequestAsync(authority, fixture.Path_);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Single(shell.Toasts.Shown);
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(shell.Toasts.Shown);
        await ListedRequestAsync(authority, fixture.Path_);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(shell.Toasts.Shown);

        using (new FileStream(writeLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await RefusedRequestAsync(authority, fixture.Path_);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Contains("can't write its audit log", Assert.Single(shell.Toasts.Shown).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A change to the rules holds though its line can't be written, so the person is told each time: also when a line written right
    /// after ends the failure before the app looks, and when the failure was told already.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rule_change_whose_line_cannot_be_written_is_told_each_time(bool toldBefore)
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var log = KeypasteHome.AuditPath(fixture.Home);
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture.Path_, TempVault.Password);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        using VaultAgents agents = new(authority, log, clock, action => action());
        await ListedRequestAsync(authority, fixture.Path_);

        using (new FileStream(log + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            if (toldBefore)
            {
                await RefusedRequestAsync(authority, fixture.Path_);
                clock.Advance(TimeSpan.FromMinutes(1));
                clock.Advance(TimeSpan.FromMinutes(1));
                Assert.Empty(shell.Toasts.Shown);
            }

            Assert.Null(await agents.SaveAsync(access => access.Sentences with { Together = [] }));
        }

        await ListedRequestAsync(authority, fixture.Path_);
        clock.Advance(TimeSpan.FromSeconds(1));

        var shown = Assert.Single(shell.Toasts.Shown);
        Assert.True(shown.IsWarning);
        Assert.Contains("can't write its audit log", shown.Message, StringComparison.Ordinal);
    }

    /// <summary>A lock and unlock while the log still cannot be written is the same failure, told once.</summary>
    [Fact]
    public async Task A_log_that_still_cannot_be_written_after_a_relock_does_not_pop_up_again()
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var writeLock = KeypasteHome.AuditPath(fixture.Home) + ".lock";
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), approverOverride: null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture.Path_, TempVault.Password);
        await ListedRequestAsync(authority, fixture.Path_);

        using (new FileStream(writeLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            using (var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock))
            {
                await RefusedRequestAsync(authority, fixture.Path_);
                clock.Advance(TimeSpan.FromSeconds(1));
                Assert.Single(shell.Toasts.Shown);
            }

            authority.Session.Lock(VaultLockReason.Manual);
            Unlock(authority.Session, fixture.Path_, TempVault.Password);

            using var after = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
            await RefusedRequestAsync(authority, fixture.Path_);
            clock.Advance(TimeSpan.FromSeconds(1));

            Assert.NotNull(authority.LastAuditFailure);
            Assert.Empty(after.Toasts.Shown);
        }
    }

    /// <summary>
    /// Nothing unlocks across the endpoint: every byte of an attachment, a listing and a credential
    /// request, both ways, carries neither the master password nor the keyfile.
    /// </summary>
    [Fact]
    public async Task The_endpoint_traffic_carries_no_master_password_or_keyfile()
    {
        using var home = new TempHome();
        var vault = Path.Combine(home.Path, "keyed.kdbx");
        var keyfile = Path.Combine(home.Path, "vault.key");
        var keyBytes = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(keyfile, keyBytes);
        const string master = "a master password nobody should see on a pipe";

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home.Path);
        using (var password = TempVault.Secret(master))
        {
            Assert.Equal(
                VaultCreationOutcome.Created,
                session.TryCreate(vault, password.Value, password.Value, keyfile));
        }

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/dev", Title = "STRIPE_KEY", Password = "entry-secret" });
        session.Unlocked.Save();
        TempVault.Sees(session.Unlocked, home.Path, [TempVault.Agent]);

        using var host = new SessionHost(session, approverOverride: null, () => new NobodyToAsk());
        Assert.NotNull(host.Endpoint);

        var front = "keypaste-relay-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        using var recorded = new MemoryStream();
        var relay = RelayAsync(front, host.Endpoint, recorded);

        await using (var client = await ApproverClient.TryConnectAsync(front, _connect, Token))
        {
            Assert.NotNull(client);
            var attached = await client.AttachAsync(new AttachRequest(vault) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token);
            Assert.NotNull(attached);
            Assert.True(attached.Attached);

            var listing = await client.ListAsync(Listing(vault, attached.Session!), Token);
            Assert.NotNull(listing);
            Assert.True(listing.VaultUnlocked);

            var reply = await client.RequestAsync(
                new CredentialRequest
                {
                    Entry = "env/dev/STRIPE_KEY",
                    Field = "password",
                    Reason = "deploy",
                    Exposure = ["env/**"],
                    ClientLabel = TempVault.Agent,
                    Vault = vault,
                    Session = attached.Session!,
                },
                Token);

            Assert.NotNull(reply);
            Assert.Equal(AuditDecision.Denied, reply.Decision);
            Assert.Equal(session.SessionId, reply.Session);
        }

        await relay.WaitAsync(_connect, Token);

        var bytes = recorded.ToArray();
        Assert.Contains("\"attach\"", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(master)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(master)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(keyBytes.AsSpan(0, 16)));
        Assert.DoesNotContain(Convert.ToHexString(keyBytes, 0, 16), Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(keyBytes, 0, 15), Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    internal static async Task RefusedRequestAsync(AppAuthority authority, string vault)
    {
        await using var agent = await AttachedAgentAsync(authority, vault);
        var refused = await agent.Client.ListAsync(Listing(vault, agent.Session), Token);
        Assert.NotNull(refused);
        Assert.False(refused.Recorded);
    }

    internal static async Task ListedRequestAsync(AppAuthority authority, string vault)
    {
        await using var agent = await AttachedAgentAsync(authority, vault);
        var listed = await agent.Client.ListAsync(Listing(vault, agent.Session), Token);
        Assert.NotNull(listed);
        Assert.True(listed.Recorded);
    }

    private static async Task<AttachedAgent> AttachedAgentAsync(AppAuthority authority, string vault)
    {
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
        Assert.NotNull(client);
        var attached = (await client.AttachAsync(new AttachRequest(vault) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token))?.Session;
        Assert.NotNull(attached);
        return new AttachedAgent(client, attached);
    }

    private sealed record AttachedAgent(ApproverClient Client, string Session) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    // A listing holds only what is in projects.
    private static void PutInProject(TempVault fixture)
    {
        using var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.True(vault.AddTag(new EntryName(string.Empty, "example"), "env:app:dev"));
        vault.Save();
    }

    private static NamesRequest Listing(string vault, string session) =>
        new(["**"]) { ClientLabel = TempVault.Agent, Vault = vault, Session = session };

    /// <summary>A log's lines, read as a reader must while the app holds it open.</summary>
    private static string[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static UnlockOutcome Unlock(AppVaultSession session, string path, string password)
    {
        using var master = TempVault.Secret(password);
        return session.TryUnlock(path, master.Value);
    }

    /// <summary>Forwards one connection from <paramref name="front"/> to <paramref name="back"/>, keeping every byte.</summary>
    private static async Task RelayAsync(string front, string back, MemoryStream recorded)
    {
        await using var server = new NamedPipeServerStream(
            front, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(Token);

        await using var client = new NamedPipeClientStream(
            ".", back, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(Token);

        await Task.WhenAll(PumpAsync(server, client, recorded), PumpAsync(client, server, recorded));
    }

    private static async Task PumpAsync(Stream from, Stream to, MemoryStream recorded)
    {
        var buffer = new byte[4096];

        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, Token)) > 0)
            {
                lock (recorded)
                {
                    recorded.Write(buffer, 0, read);
                }

                await to.WriteAsync(buffer.AsMemory(0, read), Token);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The other side went away, which is how a relay finishes.
        }
        finally
        {
            // Closing this direction's destination ends the pump reading from it.
            to.Close();
        }
    }
}
