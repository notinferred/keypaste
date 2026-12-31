using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// The titlebar says whether the file holds what is open, another program's save is merged and named in the notice or,
/// refused, offered for Reload, and the MCP card counts the distinct clients attached to the live session;
/// Lock gives the window back before the endpoint has stopped.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShellStatusTests
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _absent = TimeSpan.FromMilliseconds(300);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Titlebar_SaysSavedUnsavedChangedOnDisk()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        Assert.Equal("saved", shell.VaultSaveWords);
        Assert.True(shell.VaultStatusOk);
        Assert.StartsWith("Saved ", shell.VaultStatusDetail, StringComparison.Ordinal);

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "NEW", Password = "x" });
        Assert.Equal("unsaved changes", shell.VaultSaveWords);
        Assert.Equal(StatusTone.Pending, shell.VaultStatusTone);

        session.Unlocked.Save();
        Assert.Equal("saved", shell.VaultSaveWords);

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "ELSEWHERE", Password = "y" });
            other.Save();
        }

        for (var tick = 0; tick < 5; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal("changed on disk", shell.VaultSaveWords);
        Assert.True(shell.VaultStatusDanger);
    }

    [Fact]
    public void AnotherProgramsSave_OffersReload_WhichLoadsTheFileAndDiscardsWhatWasNotWritten()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);
        var name = Path.GetFileName(fixture.Path_);
        Assert.False(shell.HasVaultChanged);

        SaveElsewhere(fixture, "ELSEWHERE");

        for (var tick = 0; tick < 5; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal($"Another program saved {name}; agents wait until you reload.", shell.VaultChanged);

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "z" });
        Assert.Throws<VaultChangedOnDiskException>(session.Unlocked.Save);

        Assert.Equal("changed on disk", shell.VaultSaveWords);
        Assert.EndsWith(" Your change to env/app/MINE was not saved, and reloading discards it.", shell.VaultChanged, StringComparison.Ordinal);

        var before = shell.Content;
        shell.ReloadCommand.Press();

        Assert.False(shell.HasVaultChanged);
        Assert.Equal("saved", shell.VaultSaveWords);
        Assert.NotSame(before, shell.Content);
        var titles = session.Unlocked!.ReadEntries().Select(entry => entry.Title).ToList();
        Assert.Contains("ELSEWHERE", titles);
        Assert.DoesNotContain("MINE", titles);
    }

    /// <summary>The notice names every item a reload would discard, by name and never by value, and a save that wrote them forgets them.</summary>
    [Fact]
    public void TheReloadNotice_NamesEachItemItWouldDiscard()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "SAVED", Password = "s" });
        session.Unlocked.Save();
        Assert.Empty(session.Unsaved);

        SaveElsewhere(fixture, "ELSEWHERE");
        session.Unlocked.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "FIRST", Password = "secret-first" });
        session.Unlocked.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "SECOND", Password = "secret-second" });

        Assert.EndsWith(" Your changes to env/app/FIRST and env/app/SECOND were not saved, and reloading discards them.", shell.VaultChanged, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-", shell.VaultChanged, StringComparison.Ordinal);

        shell.ReloadCommand.Press();

        Assert.Empty(session.Unsaved);
        Assert.False(shell.HasVaultChanged);
    }

    /// <summary>
    /// Another program's save, written beside the vault and renamed over it, is noticed from the vault's
    /// folder before the five-second poll would have read the file.
    /// </summary>
    [Fact]
    public async Task AnotherProgramsSave_IsNoticedBeforeThePollReadsTheFile()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);
        Assert.False(shell.HasVaultChanged);

        SaveElsewhere(fixture, "ELSEWHERE");

        // Short of the fifth status tick, which is when the poll hashes the file.
        var step = TimeSpan.FromMilliseconds(50);
        var advanced = TimeSpan.Zero;

        while (!shell.HasVaultChanged && advanced + step < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(100, Token);
            clock.Advance(step);
            advanced += step;
        }

        Assert.True(shell.HasVaultChanged, "the save was noticed only by the poll, or not at all");
        Assert.Equal("changed on disk", shell.VaultSaveWords);
    }

    [Fact]
    public void AReload_AfterAnotherProgramChangedThePassword_LocksSoTheNewOneIsAsked()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);
        var locked = new List<VaultLockReason>();
        session.Locked += (_, reason) => locked.Add(reason);

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            const string next = "a different horse battery staple";
            Assert.Equal(
                VaultAccessOutcome.Changed,
                other.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), next, next).Outcome);
        }

        shell.ReloadCommand.Press();

        Assert.Equal([VaultLockReason.ReloadRefused], locked);
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public async Task TheAgentsRow_CountsDistinctConnectedClients()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);

        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        Assert.Equal("none connected", shell.AgentsDetail);

        var endpoint = Assert.IsType<AuthorityStatus.Serving>(authority.Status).Endpoint;
        List<ApproverClient> clients = [];

        foreach (var identity in new AttachClient?[] { new("claude", "1", "cc"), new("claude", "1", "cc"), new("cursor", "1", null), null })
        {
            var client = await ApproverClient.TryConnectAsync(endpoint, _connect, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = identity }, Token))!.Attached);
            clients.Add(client);
        }

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("2 connected", shell.AgentsDetail);

        foreach (var client in clients)
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task TheAgentsRow_KeepsTheClientCountWhileARequestWaits()
    {
        using var fixture = new TempVault();
        fixture.Sees("cc");
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock, new NeverAnswers());

        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        List<ApproverClient> clients = [];

        foreach (var identity in new AttachClient[] { new("claude", "1", "cc"), new("cursor", "1", null) })
        {
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = identity }, Token))!.Attached);
            clients.Add(client);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var waiting = clients[0].RequestAsync(
            new CredentialRequest
            {
                Entry = "example",
                Field = "password",
                Reason = "run the tests",
                Exposure = ["**"],
                ClientName = "claude",
                ClientLabel = "cc",
                Vault = fixture.Path_,
                Session = serving.Session,
            },
            stop.Token);

        await Eventually.HoldsAsync(() => authority.Activity.Waiting.Count > 0, TimeSpan.FromSeconds(10), "the request never waited");

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("1 waiting · 2 connected", shell.AgentsDetail);
        Assert.Equal("Agents, Answering agents, 1 waiting", shell.FootPlaces.Single(place => place.Destination.Kind == Navigation.DestinationKind.AgentActivity).RailName);

        await stop.CancelAsync();
        await waiting;

        foreach (var client in clients)
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>An Always allow chosen on a card that keypaste can't keep, as while it isn't using the vault's agent rules, is said in the app with why.</summary>
    [Fact]
    public async Task AnAlwaysAllowThatIsNotKept_IsSaidOnScreen()
    {
        using var fixture = new TempVault();

        using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.True(vault.SetFields(new EntryName(string.Empty, "example"), [new FieldWrite("TOKEN", "made up")]));
            Assert.True(vault.AddTag(new EntryName(string.Empty, "example"), "env:app"));
            vault.Save();
        }

        fixture.Sees("cc");

        // The rules are then sealed once more, and the vault goes back to before that.
        var older = fixture.Path_ + ".older";
        File.Copy(fixture.Path_, older);
        fixture.Sees("cc");
        File.Move(older, fixture.Path_, overwrite: true);
        using var authority = Opened(fixture, new ManualClock(AppClock.Start), new AlwaysAllows());
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority);
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude", "1", "cc") }, Token))!.Attached);

        var reply = await client.ReleaseRunAsync(
            new RunRequest
            {
                Program = Path.Combine(fixture.Home, "deploy"),
                Command = ["deploy"],
                Directory = fixture.Home,
                Project = "app",
                Reason = "run the tests",
                Exposure = ["**"],
                ClientName = "claude",
                ClientLabel = "cc",
                Vault = fixture.Path_,
                Session = serving.Session,
            },
            Token);

        Assert.Equal(EnvOutcome.Resolved, reply?.Set.Outcome);
        await Eventually.HoldsAsync(
            () => shell.Toasts.Shown.Any(toast => toast.Message.Contains("Always allow wasn't kept", StringComparison.Ordinal)
                && toast.Message.Contains(Core.Agents.SealedAgentRules.NewerText, StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10),
            "nothing said it wasn't kept");
    }

    /// <summary>
    /// Agents counts every request waiting for the person, the one asked now and those behind it in the line, as its cards' "n of N" does.
    /// A request joins the line at once but is shown only once its turn has begun on the thread pool, so the test holds that start, sees all
    /// three in line with none shown yet, and counts only once one is shown.
    /// </summary>
    [Fact]
    public async Task TheAgentsRow_CountsEveryRequestInTheWaitingLine()
    {
        using var fixture = new TempVault();
        fixture.Sees("cc-1", "cc-2", "cc-3");
        var clock = new ManualClock(AppClock.Start);
        using var turnStart = new HoldsTheTurnsStart(clock);
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, turnStart, home: fixture.Home), null, () => new NeverAnswers());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture);

        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        List<ApproverClient> clients = [];
        List<Task<CredentialReply?>> asked = [];

        // One connection carries one exchange at a time, so each request comes over its own.
        foreach (var label in new[] { "cc-1", "cc-2", "cc-3" })
        {
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude", "1", label) }, Token))!.Attached);
            clients.Add(client);
            asked.Add(client.RequestAsync(
                new CredentialRequest
                {
                    Entry = "example",
                    Field = "password",
                    Reason = "run the tests",
                    Exposure = ["**"],
                    ClientName = "claude",
                    ClientLabel = label,
                    Vault = fixture.Path_,
                    Session = serving.Session,
                },
                stop.Token).AsTask());
        }

        // All three are in line while the first's turn has not yet shown it: the gap an immediate count fell into.
        await Eventually.HoldsAsync(() => authority.Activity.InLine == 3, TimeSpan.FromSeconds(10), "three requests never waited in the line");
        await Eventually.HoldsAsync(() => turnStart.IsHolding, TimeSpan.FromSeconds(10), "the first request's turn never began");
        Assert.Empty(authority.Activity.Waiting);

        turnStart.Release();
        await Eventually.HoldsAsync(() => authority.Activity.Waiting.Count == 1, TimeSpan.FromSeconds(10), "the first request was never shown");

        clock.Advance(TimeSpan.FromSeconds(1));

        var agents = shell.FootPlaces.Single(place => place.Destination.Kind == Navigation.DestinationKind.AgentActivity);
        Assert.Equal("3", agents.Count);
        Assert.Equal("Agents, Answering agents, 3 waiting", agents.RailName);

        await stop.CancelAsync();
        await Task.WhenAll(asked);

        foreach (var client in clients)
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// Lock returns to its caller, the window, at once, and completes only once the endpoint has stopped, which waits
    /// here for a prompt that comes down after its withdrawal, since the thread pool can make any delivery wait.
    /// </summary>
    [Fact]
    public async Task Lock_GivesTheWindowBackBeforeTheEndpointHasStopped()
    {
        using var fixture = new TempVault();
        fixture.Sees("cc");
        var clock = new ManualClock(AppClock.Start);
        var prompt = new ComesDownWhenTold();
        using var authority = Opened(fixture, clock, prompt);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);

        await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new("claude", "1", "cc") }, Token))!.Attached);
        var pending = client.RequestAsync(
            new CredentialRequest
            {
                Entry = "example",
                Field = "password",
                Reason = "run the tests",
                Exposure = ["**"],
                ClientName = "claude",
                ClientLabel = "cc",
                Vault = fixture.Path_,
                Session = serving.Session,
            },
            Token).AsTask();
        await prompt.Asked.WaitAsync(_connect, Token);

        Task locking;

        // Down on every way out: a prompt left up holds the endpoint's stop, and the authority's disposal behind it, for good.
        try
        {
            var returned = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() => returned.SetResult(shell.LockCommand.PressAsync()), Token);
            locking = await returned.Task.WaitAsync(_connect, Token);
            await prompt.Withdrawn.WaitAsync(_connect, Token);

            Assert.False(authority.Session.IsUnlocked);
            Assert.False(locking.IsCompleted, "Lock finished before the endpoint could have stopped");
        }
        finally
        {
            prompt.ComeDown();
        }

        await locking.WaitAsync(_connect, Token);
        var reply = await pending.WaitAsync(_connect, Token);
        await using var afterLock = await ApproverClient.TryConnectAsync(serving.Endpoint, _absent, Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditMethod.VaultLocked, reply.Method);
        Assert.Null(reply.Value);
        Assert.Null(afterLock);
    }

    /// <summary>The idle warning counts the seconds left, rounded up, from the deadline the shell keeps, and is announced once.</summary>
    [Fact]
    public void TheIdleWarning_CountsDownEachSecond_AndIsAnnouncedOnce()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, TimeSpan.FromMinutes(5), home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);
        var announced = 0;
        shell.PropertyChanged += (_, e) => announced += e.PropertyName == nameof(ShellViewModel.CountdownAnnouncement) ? 1 : 0;

        clock.Advance(TimeSpan.FromMinutes(5) - AppVaultSession.WarningWindow + TimeSpan.FromMilliseconds(100));
        Assert.Equal("Locking in 30 seconds", shell.Countdown);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Locking in 29 seconds", shell.Countdown);

        for (var tick = 0; tick < 28; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal("Locking in 1 second", shell.Countdown);
        Assert.True(session.IsUnlocked);
        Assert.Equal("Locking in 30 seconds", shell.CountdownAnnouncement);
        Assert.Equal(1, announced);
    }

    [Fact]
    public void ActivityClearsTheIdleWarning_AndTheNextOneCountsFromItsOwnDeadline()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, TimeSpan.FromMinutes(5), home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        clock.Advance(TimeSpan.FromMinutes(5) - AppVaultSession.WarningWindow + TimeSpan.FromMilliseconds(100));
        Assert.True(shell.HasCountdown);

        session.Touch();
        shell.ClearCountdown();
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.False(shell.HasCountdown);
        Assert.Equal(string.Empty, shell.CountdownAnnouncement);

        clock.Advance(TimeSpan.FromMinutes(5) - AppVaultSession.WarningWindow - TimeSpan.FromSeconds(1));

        Assert.Equal("Locking in 30 seconds", shell.Countdown);
        Assert.Equal("Locking in 30 seconds", shell.CountdownAnnouncement);
    }

    /// <summary>A warning the session withdrew for activity this shell did not see goes at its deadline, rather than staying at one second.</summary>
    [Fact]
    public void AWarningTheSessionWithdrew_GoesAtItsDeadline()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, TimeSpan.FromMinutes(5), home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        clock.Advance(TimeSpan.FromMinutes(5) - AppVaultSession.WarningWindow + TimeSpan.FromMilliseconds(100));
        session.Touch();

        for (var tick = 0; tick < 30; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.False(shell.HasCountdown);
        Assert.True(session.IsUnlocked);
    }

    /// <summary>
    /// The app's edit whose save another program's refused is merged with that save and saved once, and the notice says so
    /// without a value.
    /// </summary>
    [Fact]
    public async Task AnotherProgramsSave_IsMergedWithTheEditItRefused_AndTheNoticeSaysSo()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);
        var name = Path.GetFileName(fixture.Path_);

        SaveElsewhere(fixture, "ELSEWHERE");
        var write = session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
                return true;
            },
            added => added);
        await shell.Merging.WaitAsync(_connect, Token);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.False(shell.HasVaultChanged);
        Assert.Equal("saved", shell.VaultSaveWords);
        Assert.Equal("Merged another program's save.", shell.Notice);
        Assert.DoesNotContain("secret-", shell.Notice, StringComparison.Ordinal);

        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.NotNull(file.Find("env/app/ELSEWHERE"));
        Assert.Equal("secret-mine", file.Find("env/app/MINE")!.Password);
    }

    /// <summary>The save that leaves out another program's data says once where the copy holding it is, and the notice stays until dismissed.</summary>
    [Fact]
    public void ASaveLeavingOutAnotherProgramsData_SaysWhereTheCopyIs_Once()
    {
        using var fixture = new TempVault();
        ForeignXml.AddTo(fixture.Path_, TempVault.Password);
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "FIRST", Password = "x" });
        session.Unlocked.Save();

        var kept = VaultBackups.List(fixture.Path_)[0];
        var told = new VaultLeftBehind(kept, OtherProgramsData: true, OldFormat: false).Text;
        Assert.Equal(told, shell.Notice);
        Assert.Contains("four weeks", told, StringComparison.Ordinal);
        Assert.True(ForeignXml.Holds(kept.Path, TempVault.Password));

        session.Unlocked.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "SECOND", Password = "y" });
        session.Unlocked.Save();

        Assert.Equal(told, shell.Notice);
    }

    /// <summary>A KDBX 3.1 vault's first save says once that it wrote the current format and where the old file is, and the notice stays until dismissed.</summary>
    [Fact]
    public void AKdbx31VaultsFirstSave_SaysWhereTheOldFileIs_Once()
    {
        using var fixture = new TempVault();
        Kdbx31.SaveAs(fixture.Path_, TempVault.Password);
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "FIRST", Password = "x" });
        session.Unlocked.Save();

        var kept = VaultBackups.List(fixture.Path_)[0];
        var told = new VaultLeftBehind(kept, OtherProgramsData: false, OldFormat: true).Text;
        Assert.Equal(told, shell.Notice);
        Assert.Equal(3, KdbxHeader.Read(kept.Path).FormatMajorVersion);
        Assert.Null(session.TakeLeftBehind());
    }

    /// <summary>A save whose folder the system did not flush says so in the notice, and a later save that flushed it says nothing.</summary>
    [Fact]
    public void ASaveWhoseFolderIsNotFlushed_SaysSo()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);

        session.Unlocked!.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "FIRST", Password = "x" });
        using (UnflushableFolder.Stage(Path.GetDirectoryName(fixture.Path_)!))
        {
            session.Unlocked.Save();
        }

        Assert.Equal(Vault.UnflushedText, shell.Notice);
        Assert.False(session.TakeUnflushedSave());
    }

    /// <summary>A merge whose save leaves out data another program's save added says so after what the merge did.</summary>
    [Fact]
    public async Task AMergeLeavingOutAnotherProgramsData_SaysWhereTheCopyIs()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);
        var name = Path.GetFileName(fixture.Path_);

        ForeignXml.AddTo(fixture.Path_, TempVault.Password);
        var write = session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
                return true;
            },
            added => added);
        await shell.Merging.WaitAsync(_connect, Token);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        var kept = VaultBackups.List(fixture.Path_)[0];
        Assert.Equal(
            $"Merged another program's save. {new VaultLeftBehind(kept, OtherProgramsData: true, OldFormat: false).Text}",
            shell.Notice);
        Assert.True(ForeignXml.Holds(kept.Path, TempVault.Password));
    }

    /// <summary>
    /// A merge or a reload that takes nothing from the open copy still writes the file when opening it gave a field its type: it says where the
    /// copy of the file it replaced is, as any save does.
    /// </summary>
    [Theory]
    [InlineData("merge", false)]
    [InlineData("merge", true)]
    [InlineData("reload", false)]
    [InlineData("reload", true)]
    public async Task WhatOpeningTheFileSaved_SaysWhereTheCopyIs(string how, bool alsoUnflushed)
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);
        AddUntypedField(fixture);
        ForeignXml.AddTo(fixture.Path_, TempVault.Password);

        using (alsoUnflushed ? UnflushableFolder.Stage(Path.GetDirectoryName(fixture.Path_)!) : null)
        {
            if (how == "merge")
            {
                await MergedByThePoll(shell, clock);
            }
            else
            {
                shell.ReloadCommand.Press();
            }
        }

        var kept = VaultBackups.List(fixture.Path_)[0];
        var told = new VaultLeftBehind(kept, OtherProgramsData: true, OldFormat: false).Text;
        Assert.Equal(alsoUnflushed ? $"{told} {Vault.UnflushedText}" : told, shell.Notice);
        Assert.True(ForeignXml.Holds(kept.Path, TempVault.Password));
        Assert.False(ForeignXml.Holds(fixture.Path_, TempVault.Password));
        Assert.Equal(VaultSaveStatus.Saved, session.Unlocked!.SaveState().Status);
        Assert.Null(session.TakeLeftBehind());
        Assert.False(session.TakeUnflushedSave());
    }

    /// <summary>A reload of a file another program saved as KDBX 3.1 writes the current format, and says so and where the old file is.</summary>
    [Fact]
    public void AReloadOfAKdbx31File_SaysWhereTheOldFileIs()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);
        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: clock);
        AddUntypedField(fixture);
        Kdbx31.SaveAs(fixture.Path_, TempVault.Password);

        shell.ReloadCommand.Press();

        var kept = VaultBackups.List(fixture.Path_)[0];
        Assert.Equal(new VaultLeftBehind(kept, OtherProgramsData: false, OldFormat: true).Text, shell.Notice);
        Assert.Equal(3, KdbxHeader.Read(kept.Path).FormatMajorVersion);
        Assert.Equal(4, KdbxHeader.Read(fixture.Path_).FormatMajorVersion);
    }

    /// <summary>
    /// The item open in the pane is purged by another program while it is edited: the merge keeps the change in Trash, so
    /// the save succeeded and the pane closes with no claim that the item could not be read.
    /// </summary>
    [Fact]
    public async Task AnEditOfAnItemAnotherProgramPurged_IsSavedInTrash_AndThePaneClosesWithoutAnError()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);
        using var countdown = new ClipboardCountdown(new FakeClipboard(), clock);
        using var entries = new EntriesViewModel(session, countdown);

        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        detail.NewNotes.Replace("mine");

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.Equal(DeletionOutcome.Recycled, other.RemoveEntry(new EntryName(string.Empty, "example"), out var recycled));
            Assert.True(other.PurgeRecycled(recycled));
            other.Save();
        }

        detail.SaveCommand.Press();
        await shell.Merging.WaitAsync(_connect, Token);

        Assert.Null(entries.Error);
        Assert.False(detail.IsEditing);
        Assert.Null(entries.Selected);
        Assert.Null(entries.Detail);
        Assert.Contains("It is in Trash.", shell.Notice, StringComparison.Ordinal);

        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Null(file.Find("example"));
        Assert.Contains(file.ReadRecycled(), item => item.Title == "example");
    }

    /// <summary>
    /// An item both programs changed is named in the notice, which a later merge adds to and which stays until it is
    /// dismissed, while the item's History holds the other program's version.
    /// </summary>
    [Fact]
    public async Task AConflict_StaysInTheNoticeUntilDismissed()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);
        var name = Path.GetFileName(fixture.Path_);

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.True(other.UpdateEntry(other.Find("example")! with { Password = "theirs-example" }));
            other.Save();
        }

        var write = session.Write(vault => vault.UpdateEntry(vault.Find("example")! with { Password = "mine-example" }), changed => changed);
        await shell.Merging.WaitAsync(_connect, Token);

        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        var conflict = "Merged another program's save. example's older copy is in its History.";
        Assert.Equal(conflict, shell.Notice);

        // Both may fall in one second, where the versions' content says which is current.
        var kept = session.Unlocked!.ReadHistory(new EntryName(string.Empty, "example"))!.Select(revision => revision.Fields.Password).Append(session.Unlocked.Find("example")!.Password).ToHashSet();
        Assert.Superset(new HashSet<string> { "theirs-example", "mine-example" }, kept);

        SaveElsewhere(fixture, "LATER");
        await MergedByThePoll(shell, clock);

        Assert.StartsWith("updated ", shell.VaultSaveWords, StringComparison.Ordinal);
        Assert.True(shell.ShowsVaultStatus);
        Assert.Equal(conflict, shell.Notice);

        SaveElsewhere(fixture, "LATEST");
        Assert.Equal(WriteOutcome.Saved, session.Write(vault => vault.UpdateEntry(vault.Find("env/app/LATER")! with { Password = "mine-later" }), changed => changed).Outcome);
        await shell.Merging.WaitAsync(_connect, Token);

        Assert.Equal(conflict + " Merged another program's save.", shell.Notice);

        shell.DismissNoticeCommand.Press();

        Assert.False(shell.HasNotice);
    }

    /// <summary>
    /// A file that now holds another vault is not merged: the notice says why and offers Reload, the poll does not merge the
    /// same bytes again, and Reload opens what the file holds.
    /// </summary>
    [Fact]
    public async Task AFileHoldingAnotherVault_IsNotMerged_AndReloadIsOffered()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);
        var name = Path.GetFileName(fixture.Path_);
        var merges = 0;
        session.Merged += (_, _) => Interlocked.Increment(ref merges);

        var other = Path.Combine(fixture.Home, "other.kdbx");

        using (var vault = ClaimedVault.Create(other, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "OTHER", Password = "o" });
            vault.Save();
        }

        File.Copy(other, fixture.Path_, overwrite: true);
        await MergedByThePoll(shell, clock);

        Assert.Equal("Couldn’t merge: the file now holds another vault.", shell.VaultChanged);
        Assert.Equal($"Another program saved {name}; agents wait until you reload.", shell.VaultChangedDetail);
        Assert.Equal("changed on disk", shell.VaultSaveWords);
        Assert.Equal(1, merges);

        for (var tick = 0; tick < 5; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        await shell.Merging.WaitAsync(_connect, Token);
        Assert.Equal(1, merges);

        shell.ReloadCommand.Press();

        Assert.False(shell.HasVaultChanged);
        Assert.NotNull(session.Unlocked!.Find("env/app/OTHER"));
    }

    /// <summary>The title bar shows the status because another program's save was taken in, not because of how the status reads.</summary>
    [Fact]
    public async Task TheStatus_IsShownForAMergedSave_WhateverItsWords()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var words = typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.VaultSaveWords), BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.False(shell.ShowsVaultStatus);
        words.SetValue(shell, "updated by nobody");
        Assert.False(shell.ShowsVaultStatus);

        SaveElsewhere(fixture, "ELSEWHERE");
        await MergedByThePoll(shell, clock);
        words.SetValue(shell, "said some other way");

        Assert.True(shell.ShowsVaultStatus);
    }

    /// <summary>An item open for editing when the poll merges another program's save is left as typed, and its save writes into the merged copy.</summary>
    [Fact]
    public async Task AnItemOpenForEditing_IsLeftAsTyped_AndItsSaveWritesToTheMergedCopy()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var shell = new ShellViewModel(session, fixture.Home, authority, clock: clock);

        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        detail.NewNotes.Replace("typed before the merge");

        SaveElsewhere(fixture, "ELSEWHERE");
        await MergedByThePoll(shell, clock);

        Assert.StartsWith("updated ", shell.VaultSaveWords, StringComparison.Ordinal);
        Assert.Same(entries, shell.Content);
        Assert.Same(detail, entries.Detail);
        Assert.True(detail.IsEditing);
        Assert.Equal("typed before the merge", detail.NewNotes.Compose());

        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing, entries.Error);

        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Equal("typed before the merge", file.Find("example")!.Notes);
        Assert.NotNull(file.Find("env/app/ELSEWHERE"));
    }

    /// <summary>The item open in the pane shows what another program's save merged into it, in the same pane, its open history included.</summary>
    [Fact]
    public async Task AMerge_ReadsTheOpenItemAgain_InTheSamePane()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        var detail = entries.Detail!;
        detail.History.ToggleCommand.Press();
        var revisions = detail.History.Rows.Count;

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            var name = new EntryName(string.Empty, "example");
            Assert.True(other.UpdateEntry(other.Find("example")! with { Username = "merged-user", Url = "https://merged.example", Notes = "merged notes", Password = "twelve-chars" }));
            Assert.True(other.AddField(name, new FieldWrite("MERGED_FIELD", "plain", Protect: false)));
            Assert.True(other.AddTag(name, "merged-tag"));
            other.Save();
        }

        await MergedByThePoll(shell, clock);

        Assert.Same(detail, entries.Detail);
        Assert.Equal("merged-user", detail.Username);
        Assert.Equal("https://merged.example", detail.Url);
        Assert.Equal("merged notes", detail.Notes);
        Assert.Equal("twelve-chars".Length, detail.PasswordLength);
        Assert.Contains(detail.Fields, field => field.Name == "MERGED_FIELD");
        Assert.Contains(detail.Tags, chip => chip.Tag == "merged-tag");
        Assert.True(detail.History.Rows.Count > revisions);
    }

    /// <summary>A form holding what was typed keeps it through a merge, and the pane it is on is not read again.</summary>
    [Fact]
    public async Task AMerge_LeavesTheOpenItemAlone_WhileAFormOnItHoldsADraft()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        var detail = entries.Detail!;
        var username = detail.Username;
        detail.BeginAddFieldCommand.Press();
        detail.EditedFields[^1].Name = "HALF_TYPED";

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.True(other.UpdateEntry(other.Find("example")! with { Username = "merged-user" }));
            other.Save();
        }

        await MergedByThePoll(shell, clock);

        Assert.Same(detail, entries.Detail);
        Assert.True(detail.IsEditing);
        Assert.Equal("HALF_TYPED", detail.EditedFields[^1].Name);
        Assert.Equal(username, detail.Username);
    }

    /// <summary>A merge that moved the open item leaves the pane on it, where it now is.</summary>
    [Fact]
    public async Task AMerge_ThatMovedTheOpenItem_ShowsItWhereItIsNow()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "ELSEWHERE", Password = "y" });
            Assert.Equal(OrganizeOutcome.Moved, other.MoveEntry(new EntryName(string.Empty, "example"), "env/app", out _));
            other.Save();
        }

        await MergedByThePoll(shell, clock);

        Assert.Null(entries.Error);
        Assert.Equal("env/app", entries.Detail!.GroupPath);
        Assert.Equal("example", entries.Detail.Title);
        Assert.Equal("env/app", entries.Selected!.GroupPath);
    }

    /// <summary>A merge that took the open item away closes its pane, and does not say the item could not be read.</summary>
    [Fact]
    public async Task AMerge_ThatRemovedTheOpenItem_ClosesThePaneWithoutAnError()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.Equal(DeletionOutcome.Recycled, other.RemoveEntry(new EntryName(string.Empty, "example"), out var recycled));
            Assert.True(other.PurgeRecycled(recycled));
            other.Save();
        }

        await MergedByThePoll(shell, clock);

        Assert.Null(entries.Error);
        Assert.Null(entries.Selected);
        Assert.Null(entries.Detail);
    }

    /// <summary>
    /// The list read over and over while merges on their own thread replace the open copy, as the window opening or any
    /// screen reading does when another program saves, reads each merged copy and never the one a merge closed under it.
    /// </summary>
    [Fact]
    public async Task TheList_ReadWhileMergesReplaceTheOpenCopy_ShowsTheMergedCopy()
    {
        const int saves = 20;
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        using var countdown = new ClipboardCountdown(new FakeClipboard(), clock);
        using var entries = new EntriesViewModel(session, countdown);

        var merging = Task.Factory.StartNew(
            () =>
            {
                for (var save = 0; save < saves; save++)
                {
                    SaveElsewhere(fixture, $"ELSEWHERE{save}");
                    Assert.True(session.Merge()?.Merged);
                }
            },
            Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        while (!merging.IsCompleted)
        {
            entries.Reload();
        }

        await merging;
        entries.Reload();
        Assert.Contains(entries.Rows, row => row.Title == $"ELSEWHERE{saves - 1}");
    }

    /// <summary>An edit opened before a merge writes only what the person changed, so the field another device changed stays as it made it.</summary>
    [Fact]
    public async Task AnEditSavedAcrossAMerge_KeepsTheFieldItDidNotTouch()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);
        detail.EditCommand.Press();
        detail.NewNotes.Replace("mine");

        Elsewhere(fixture, other => Assert.True(other.UpdateEntry(other.Find("example")! with { Username = "theirs" })));
        await MergedByThePoll(shell, clock);
        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Equal("theirs", file.Find("example")!.Username);
        Assert.Equal("mine", file.Find("example")!.Notes);
    }

    /// <summary>
    /// Edits kept across a merge, a new title and then a new field, each write one revision, and keep what the other device changed.
    /// </summary>
    [Fact]
    public async Task EditsKeptAcrossAMerge_KeepTheOtherDevicesChange_OneRevisionEach()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);
        detail.EditCommand.Press();
        detail.DraftTitle = "example-renamed";

        Elsewhere(fixture, other => Assert.True(other.UpdateEntry(other.Find("example")! with { Username = "theirs" })));
        await MergedByThePoll(shell, clock);
        int revisions;
        using (var merged = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            revisions = merged.ReadHistory(new EntryName(string.Empty, "example"))!.Count;
        }

        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing, entries.Error);

        // The list holds the renamed item where the person is, in a pane of its own.
        detail = entries.Detail!;
        Assert.Equal("example-renamed", detail.Title);
        detail.BeginAddFieldCommand.Press();
        detail.AddedFields[^1].Name = "ADDED";
        detail.AddedFields[^1].Value.Type('v');
        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        var renamed = new EntryName(string.Empty, "example-renamed");
        Assert.Equal("theirs", file.Find(renamed)!.Username);
        Assert.Equal("v", file.ReadField(renamed, "ADDED"));
        Assert.Equal(revisions + 2, file.ReadHistory(renamed)!.Count);
    }

    /// <summary>A field both sides changed takes the person's Save, and the item's history keeps the other device's value.</summary>
    [Fact]
    public async Task AnEditSavedAcrossAMerge_WinsTheFieldBothChanged_AndHistoryKeepsTheOther()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);
        detail.EditCommand.Press();
        detail.NewNotes.Replace("mine");

        Elsewhere(fixture, other => Assert.True(other.UpdateEntry(other.Find("example")! with { Notes = "theirs" })));
        await MergedByThePoll(shell, clock);
        detail.SaveCommand.Press();

        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.Equal("mine", file.Find("example")!.Notes);
        Assert.Contains(file.ReadHistory(new EntryName(string.Empty, "example"))!, revision => revision.Fields.Notes == "theirs");
    }

    /// <summary>A new title typed before a merge is saved where the item is now, so a group another device moved the item to stays.</summary>
    [Fact]
    public async Task ARenameSavedAcrossAMerge_KeepsTheGroupItDidNotTouch()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        OpenExample(shell);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftTitle = "renamed";

        Elsewhere(fixture, other =>
        {
            other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "ELSEWHERE", Password = "y" });
            Assert.Equal(OrganizeOutcome.Moved, other.MoveEntry(new EntryName(string.Empty, "example"), "env/app", out _));
        });
        await MergedByThePoll(shell, clock);
        entries.Detail!.SaveCommand.Press();

        Assert.Null(entries.Error);
        using var file = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.NotNull(file.Find("env/app/renamed"));
    }

    /// <summary>A merge an edit held off is shown once Esc restores the edit, on the same pane.</summary>
    [Fact]
    public async Task AMergeAFormHeldOff_IsShownOnceTheFormIsCancelled()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);

        detail.EditCommand.Press();
        detail.NewNotes.Replace("typed");

        Elsewhere(fixture, other => Assert.True(other.UpdateEntry(other.Find("example")! with { Username = "theirs" })));
        await MergedByThePoll(shell, clock);
        Assert.NotEqual("theirs", detail.Username);

        detail.CancelCommand.Press();

        // Esc restores what the item holds without asking, even over a changed edit.
        Assert.False(shell.HasDiscardPrompt);

        Assert.Same(detail, Assert.IsType<EntriesViewModel>(shell.Content).Detail);
        Assert.Equal("theirs", detail.Username);
    }

    /// <summary>A cancel with no merge behind it leaves the pane as it was.</summary>
    [Fact]
    public void ACancelWithNoMergeBehindIt_DoesNotReadThePaneAgain()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);
        var fields = detail.Fields;

        detail.EditCommand.Press();
        detail.NewNotes.Replace("typed");
        detail.CancelCommand.Press();

        Assert.Same(fields, detail.Fields);
    }

    /// <summary>A merge an edit held off is shown once the edit is saved, what the pane's own reload does not read, such as an expiry, included.</summary>
    [Fact]
    public async Task AMergeAnEditHeldOff_IsShownOnceTheEditIsSaved()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);
        detail.EditCommand.Press();
        detail.NewNotes.Replace("typed");

        Elsewhere(fixture, other =>
        {
            Assert.True(other.UpdateEntry(other.Find("example")! with { Username = "theirs" }));
            other.SetExpiryUnchecked(new EntryName(string.Empty, "example"), new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero));
        });
        await MergedByThePoll(shell, clock);
        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing);
        Assert.Equal("typed", detail.Notes);
        Assert.Equal("theirs", detail.Username);
        Assert.True(detail.HasExpiry);
    }

    /// <summary>A terminal's edit reaches the item open in the pane.</summary>
    [Fact]
    public async Task ATerminalEdit_ReachesTheOpenItem()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock, new AllowsEdits());
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);

        await EditFromATerminal(authority, fixture, "seventeen-letters");

        Assert.Equal("seventeen-letters".Length, detail.PasswordLength);
    }

    /// <summary>A terminal's edit a field being added held off is shown once Esc drops the field, which asks nothing.</summary>
    [Fact]
    public async Task ATerminalEditAFormHeldOff_IsShownOnceTheFormIsCancelled()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock, new AllowsEdits());
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        var detail = OpenExample(shell);
        detail.BeginAddFieldCommand.Press();
        detail.EditedFields[^1].Name = "HALF_TYPED";

        await EditFromATerminal(authority, fixture, "seventeen-letters");
        Assert.NotEqual("seventeen-letters".Length, detail.PasswordLength);
        Assert.Equal("HALF_TYPED", detail.EditedFields[^1].Name);

        detail.CancelCommand.Press();
        Assert.False(shell.HasDiscardPrompt);

        Assert.Equal("seventeen-letters".Length, detail.PasswordLength);
    }

    private static AppAuthority Opened(TempVault fixture, ManualClock clock, IApprovalChannel? channel = null)
    {
#pragma warning disable CA2000
        var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => channel ?? new NobodyAnswers());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture);
        return authority;
    }

    private static EntryDetailViewModel OpenExample(ShellViewModel shell)
    {
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        return entries.Detail!;
    }

    private static void Elsewhere(TempVault fixture, Action<Vault> change)
    {
        using var other = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        change(other);
        other.Save();
    }

    private static async Task EditFromATerminal(AppAuthority authority, TempVault fixture, string password)
    {
        var edited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        authority.TerminalEdited += (_, _) => edited.TrySetResult();
        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        await using var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
        Assert.NotNull(client);
        var attached = await client.AttachAsync(new AttachRequest(fixture.Path_), Token);
        var edit = new EditRequest(new SetPassword(new EntryName(string.Empty, "example"), NewSecret.Of(password))) { Vault = fixture.Path_, Session = attached!.Session! };

        Assert.NotNull(await client.EditAsync(edit, Token));
        await edited.Task.WaitAsync(_connect, Token);
    }

    /// <summary>Advances the clock a second at a time until the poll or the folder watch has started a merge, then waits for it.</summary>
    [Fact]
    public async Task AMerge_LeavesAScreenHoldingADraftAsTyped()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        using var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock);
        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
        projects.BeginAddCommand.Press();
        projects.NewProject = "half-typed";

        SaveElsewhere(fixture, "ELSEWHERE");
        await MergedByThePoll(shell, clock);

        Assert.Same(projects, shell.Content);
        Assert.Equal("half-typed", projects.NewProject);
    }

    private static async Task MergedByThePoll(ShellViewModel shell, ManualClock clock)
    {
        // A merge that started is a new task, which may already have finished when the loop looks.
        var before = shell.Merging;

        for (var tick = 0; tick < 5 && ReferenceEquals(shell.Merging, before); tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.False(ReferenceEquals(shell.Merging, before), "the watch did not start a merge within five seconds");
        await shell.Merging.WaitAsync(_connect, Token);
    }

    private static void Unlock(AppVaultSession session, TempVault fixture)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
    }

    private static void AddUntypedField(TempVault fixture) =>
        ForeignEdit.InFile(fixture.Path_, TempVault.Password, database =>
        {
            var item = database.RootGroup.GetEntries(true).First();
            item.CreateBackup(null);
            item.Strings.Set("Region", new KeePassLib.Security.ProtectedString(false, "eu-west-1"));
            item.LastModificationTime = item.LastModificationTime.AddMinutes(1);
        });

    private static void SaveElsewhere(TempVault fixture, string title)
    {
        using var other = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = title, Password = "y" });
        other.Save();
    }

    /// <summary>
    /// The session's clock, holding the moment a request's turn begins, when the gate starts its window and shows it, until released: the one
    /// read of the clock from the gate's asking, so the line and the request shown can be seen apart.
    /// </summary>
    private sealed class HoldsTheTurnsStart(ManualClock clock) : TimeProvider, IDisposable
    {
        private readonly ManualResetEventSlim _released = new(false);
        private volatile bool _holding;

        /// <summary>Whether a turn's start is being held now.</summary>
        internal bool IsHolding => _holding;

        internal void Release() => _released.Set();

        public void Dispose()
        {
            _released.Set();
            _released.Dispose();
        }

        public override TimeZoneInfo LocalTimeZone => clock.LocalTimeZone;

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => clock.CreateTimer(callback, state, dueTime, period);

        public override DateTimeOffset GetUtcNow()
        {
            if (!_released.IsSet && FromTheGatesAsking())
            {
                _holding = true;
                _released.Wait(TimeSpan.FromSeconds(30));
                _holding = false;
            }

            return clock.GetUtcNow();
        }

        // Read by the gate's asking itself, which it does only once a request's turn has come: its state machine is the first that isn't the clock's or a deadline's.
        private static bool FromTheGatesAsking() =>
            new System.Diagnostics.StackTrace().GetFrames().Select(frame => frame.GetMethod()?.DeclaringType)
                .FirstOrDefault(type => type is not null && type != typeof(HoldsTheTurnsStart) && type != typeof(Deadline))?.Name.Contains("AskThroughAsync", StringComparison.Ordinal) == true;
    }

    private sealed class NeverAnswers : IApprovalChannel
    {
        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new CardAnswer(ApprovalAnswer.Denied);
        }
    }

    private sealed class AlwaysAllows : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AgentCardSample.AlwaysAllow(question));
    }

    private sealed class AllowsEdits : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => ValueTask.FromResult(new CardAnswer(ApprovalAnswer.Denied));

        public ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) => ValueTask.FromResult(ApprovalAnswer.ApprovedOnce);
    }

    private sealed class NobodyAnswers : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new CardAnswer(ApprovalAnswer.Denied));
    }

    /// <summary>A prompt that comes down only when the test says, however long after its withdrawal.</summary>
    private sealed class ComesDownWhenTold : IApprovalChannel
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _withdrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _down = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Asked => _asked.Task;

        internal Task Withdrawn => _withdrawn.Task;

        internal void ComeDown() => _down.TrySetResult();

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            using var withdrawal = cancellationToken.Register(() => _withdrawn.TrySetResult());
            _asked.TrySetResult();
            await _down.Task.ConfigureAwait(false);
            return new CardAnswer(ApprovalAnswer.Denied);
        }
    }
}
