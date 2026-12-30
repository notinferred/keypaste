using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A person's own copies counted as use of the item (GL-098): never a save per copy, one save at the lock, which refuses requests
/// and hides values before it, and nothing at a lock with nothing used; an agent's release counts nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class PersonUseTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static readonly EntryName _example = new(string.Empty, "example");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Copies_AreCountedInTheFile_SavedOnceAtTheLock_AndNeverLogged()
    {
        await using var app = await App.StartAsync();
        var vault = app.Session.Unlocked!;
        var saves = 0;
        vault.Saved += (_, _) => saves++;
        var before = File.ReadAllBytes(app.Fixture.Path_);
        var modified = vault.ReadModifiedTimes()[vault.EntryUuid(_example)!];

        using (var screen = app.Screen())
        {
            screen.Entries.Selected = screen.Entries.Rows.Single(row => row.Path == "example");
            var detail = screen.Entries.Detail!;
            await detail.CopyPasswordCommand.ExecuteAsync(null);
            app.Clock.Advance(TimeSpan.FromMinutes(1));
            await detail.CopyPasswordCommand.ExecuteAsync(null);
            await detail.CopyNotesCommand.ExecuteAsync(null);

            Assert.Equal(app.Clock.GetUtcNow().UtcTicks, screen.Entries.Rows.Single(row => row.Path == "example").CopiedTicks);
        }

        Assert.Equal(0, saves);
        Assert.Equal(before, File.ReadAllBytes(app.Fixture.Path_));
        Assert.True(vault.UsesPending);

        await app.Session.LockAsync(VaultLockReason.Manual);
        await app.Session.LockFinished.WaitAsync(_wait, Token);

        Assert.Equal(1, saves);
        var (use, changed) = Saved(app);
        Assert.Equal(new PersonUse(app.Clock.GetUtcNow(), 3), use);
        Assert.Equal(modified, changed);
        var log = KeypasteHome.AuditPath(app.Fixture.Home);
        Assert.False(File.Exists(log) && File.ReadAllText(log).Contains(TempVault.ExamplePassword, StringComparison.Ordinal));
    }

    /// <summary>The search's copy runs the item pane's own command, so it counts as the pane's does, and ranks the item at once.</summary>
    [Fact]
    public async Task ASearchCopy_IsCounted()
    {
        await using var app = await App.StartAsync();
        using var shell = new ShellViewModel(app.Session, app.Fixture.Home, app.Authority, clipboard: new FakeClipboard(), clock: app.Clock, post: run => run());
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        Assert.DoesNotContain(bar.Suggestions.OfType<SearchSuggestion>(), row => row.Kind == SuggestionKind.Item);

        bar.Text = "example";
        bar.MoveActive(1);
        await bar.ReturnAsync(command: true);

        Assert.Equal(1UL, app.Session.Unlocked!.ReadUses().Values.Single().Count);
        bar.Text = string.Empty;
        bar.IsFocused = false;
        bar.IsFocused = true;
        Assert.Equal("example", bar.Suggestions.OfType<SearchSuggestion>().Single(row => row.Kind == SuggestionKind.Item).Text);
    }

    /// <summary>
    /// The title bar's search ranks by the person's own copies (GL-098), not by what agents were given: empty, its top items are those
    /// copied from last, then favorites; typing ranks by the last copy.
    /// </summary>
    [Fact]
    public async Task SearchTopItems_AreThoseCopiedFromLastThenFavorites_AndTypingRanksByLastCopy()
    {
        await using var app = await App.StartAsync();
        Assert.True(app.Session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "alpha days" });
                vault.AddEntry(new VaultEntry { Title = "alpha minutes" });
                vault.AddEntry(new VaultEntry { Title = "starred" });
                vault.AddEntry(new VaultEntry { Title = "alpha changed last" });
                return vault.AddTag(new EntryName(string.Empty, "starred"), Favorites.Tag);
            },
            _ => true).Problem("add them") is null);
        Copied("alpha days");
        Copied("alpha minutes");

        // An agent's release is in the audit log, not a use of the person's.
        app.Person.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.NotNull((await app.TryRequestAsync())?.Value);

        using var shell = new ShellViewModel(app.Session, app.Fixture.Home, app.Authority, clipboard: new FakeClipboard(), clock: app.Clock, post: run => run());
        var bar = shell.SearchBar;
        bar.IsFocused = true;
        Assert.Equal(["alpha minutes", "alpha days", "starred"], Items(bar));

        // A third item copied from fills the three places, so the favorite gives way; a copy moves an item without reading the vault again.
        Copied("example");
        Copied("alpha days");
        bar.IsFocused = false;
        bar.IsFocused = true;
        Assert.Equal(["alpha days", "example", "alpha minutes"], Items(bar));

        bar.Text = "alpha";
        Assert.Equal(["alpha days", "alpha minutes", "alpha changed last"], Items(bar));

        void Copied(string title)
        {
            app.Clock.Advance(TimeSpan.FromMinutes(1));
            Assert.True(app.Session.CountUse(new EntryName(string.Empty, title)));
        }

        static List<string> Items(SearchBarViewModel bar) =>
            [.. bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind == SuggestionKind.Item).Select(row => row.Text)];
    }

    [Fact]
    public async Task NothingUsed_TheLockSavesNothing()
    {
        await using var app = await App.StartAsync();
        var saves = 0;
        app.Session.Unlocked!.Saved += (_, _) => saves++;
        var before = File.ReadAllBytes(app.Fixture.Path_);

        await app.Session.LockAsync(VaultLockReason.Manual);
        await app.Session.LockFinished.WaitAsync(_wait, Token);

        Assert.Equal(0, saves);
        Assert.Equal(before, File.ReadAllBytes(app.Fixture.Path_));
    }

    /// <summary>The lock refuses at once while the save of the uses is held writing; the key is dropped only once it has finished.</summary>
    [Fact]
    public async Task ALockWithASlowSave_RefusesReleasesAtOnce_AndSavesAfter()
    {
        await using var app = await App.StartAsync();
        app.Person.Answer = ApprovalAnswer.ApprovedOnce;
        var vault = app.Session.Unlocked!;
        Assert.True(app.Session.CountUse(_example));
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        vault.WhileWriting = _ =>
        {
            writing.Set();
            release.Wait(Token);
        };

        try
        {
            var locking = app.Session.LockAsync(VaultLockReason.Idle);
            Assert.True(writing.Wait(_wait, Token), "the lock never saved the uses");
            await locking.WaitAsync(_wait, Token);

            Assert.False(app.Session.IsUnlocked);
            Assert.False(app.Session.LockFinished.IsCompleted);
            Assert.Null((await app.TryRequestAsync())?.Value);
        }
        finally
        {
            release.Set();
        }

        await app.Session.LockFinished.WaitAsync(_wait, Token);
        Assert.Equal(1UL, Saved(app).Use!.Count);
        Assert.Throws<ObjectDisposedException>(() => vault.ReadUses());
    }

    /// <summary>A save still writing after the bounded wait holds up neither an unlock nor a quit; the unlock goes on without its uses and says so once.</summary>
    [Fact]
    public async Task AStalledLockSave_HoldsUpNeitherAnUnlockNorAQuit()
    {
        await using var app = await App.StartAsync(usesSaveWait: TimeSpan.FromMilliseconds(200));
        Assert.True(app.Session.CountUse(_example));
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var again = new ManualResetEventSlim();
        app.Session.Unlocked!.WhileWriting = _ =>
        {
            writing.Set();
            release.Wait(Token);
        };

        try
        {
            await app.Session.LockAsync(VaultLockReason.Manual);

            // Past the point where the unlock's cancel would drop the save unwritten, so the unlock meets one still writing.
            Assert.True(writing.Wait(_wait, Token), "the lock never saved the uses");
            var unlocking = Task.Run(app.Unlock, Token);

            Assert.Equal(UnlockOutcome.Opened, await unlocking.WaitAsync(_wait, Token));
            Assert.False(app.Session.LockFinished.IsCompleted);
            Assert.True(app.Session.TakeUsesNotSaved());
            Assert.False(app.Session.TakeUsesNotSaved());

            // A second stall, at quit.
            Assert.True(app.Session.CountUse(_example));
            app.Session.Unlocked!.WhileWriting = _ => again.Wait(Token);
            var quitting = Task.Run(app.Session.Dispose, Token);
            await quitting.WaitAsync(_wait / 2, Token);
        }
        finally
        {
            release.Set();
            again.Set();
        }
    }

    /// <summary>A reload discards the open copy, so its uses are saved first while the file is still the one it read.</summary>
    [Fact]
    public async Task AReload_SavesPendingUsesFirst()
    {
        await using var app = await App.StartAsync();
        Assert.True(app.Session.CountUse(_example));

        Assert.Equal(ReloadOutcome.Reloaded, app.Session.Reload().Outcome);

        Assert.Equal(1UL, Saved(app).Use!.Count);
        Assert.False(app.Session.Unlocked!.UsesPending);
    }

    /// <summary>A copy of a revision's password is a copy of the item's value too.</summary>
    [Fact]
    public async Task AHistoryCopy_IsCounted()
    {
        await using var app = await App.StartAsync();
        Assert.True(app.Session.Write(vault => vault.UpdateEntry(new VaultEntry { Title = "example", Password = "next" }), changed => changed).Problem("edit it") is null);

        using var screen = app.Screen();
        screen.Entries.Selected = screen.Entries.Rows.Single(row => row.Path == "example");
        var history = screen.Entries.Detail!.History;
        history.Load();
        await history.Copy(history.Rows[0]);

        Assert.Equal(1UL, app.Session.Unlocked!.ReadUses().Values.Single().Count);
    }

    [Fact]
    public async Task AnAgentsRelease_CountsNothing()
    {
        await using var app = await App.StartAsync();
        app.Person.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await app.TryRequestAsync();

        Assert.Equal(TempVault.ExamplePassword, reply?.Value);
        Assert.False(app.Session.Unlocked!.UsesPending);
        Assert.Empty(app.Session.Unlocked.ReadUses());
    }

    /// <summary>The item's use and modification time as the file holds them.</summary>
    private static (PersonUse? Use, DateTimeOffset Modified) Saved(App app)
    {
        using var read = Vault.OpenReadOnly(app.Fixture.Path_, TempVault.Password);
        var uuid = read.EntryUuid(_example)!;
        return (read.ReadUses().GetValueOrDefault(uuid), read.ReadModifiedTimes()[uuid]);
    }

    private sealed class Screen(ClipboardCountdown countdown, EntriesViewModel entries) : IDisposable
    {
        internal EntriesViewModel Entries { get; } = entries;

        public void Dispose()
        {
            Entries.Dispose();
            countdown.Dispose();
        }
    }

    private sealed class App : IAsyncDisposable
    {
        private readonly ApproverClient _client;
        private readonly string _session;

        private App(TempVault fixture, ManualClock clock, Person person, AppAuthority authority, ApproverClient client, string session)
        {
            Fixture = fixture;
            Clock = clock;
            Person = person;
            Authority = authority;
            _client = client;
            _session = session;
        }

        internal TempVault Fixture { get; }

        internal ManualClock Clock { get; }

        internal Person Person { get; }

        internal AppAuthority Authority { get; }

        internal AppVaultSession Session => Authority.Session;

        internal static async Task<App> StartAsync(TimeSpan? usesSaveWait = null)
        {
            var clock = new ManualClock(AppClock.Start);
            var fixture = new TempVault(clock);
            fixture.Sees();
            // After the fixture's item was made, as a copy is.
            clock.Advance(TimeSpan.FromHours(1));
            var person = new Person();
#pragma warning disable CA2000
            var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home) { LockSaveWait = usesSaveWait ?? TimeSpan.FromSeconds(10) }, null, () => person);
#pragma warning restore CA2000

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
            }

            var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _wait, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(fixture.Path_) { Client = new AttachClient("claude-code", null, TempVault.Agent) }, Token))!.Attached);

            return new App(fixture, clock, person, authority, client, serving.Session);
        }

        internal Screen Screen()
        {
#pragma warning disable CA2000
            var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
            return new Screen(countdown, new EntriesViewModel(Session, countdown));
#pragma warning restore CA2000
        }

        /// <summary>An agent's request for the item's password, or null when the owner no longer answers it.</summary>
        internal async Task<CredentialReply?> TryRequestAsync()
        {
            try
            {
                return await _client.RequestAsync(
                    new CredentialRequest
                    {
                        Entry = "example",
                        Field = "password",
                        Reason = "deploy",
                        Exposure = ["**"],
                        ClientName = "claude-code",
                        ClientLabel = TempVault.Agent,
                        Vault = Fixture.Path_,
                        Session = _session,
                    },
                    Token);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return null;
            }
        }

        internal UnlockOutcome Unlock()
        {
            using var master = TempVault.Secret(TempVault.Password);
            return Session.TryUnlock(Fixture.Path_, master.Value);
        }

        public async ValueTask DisposeAsync()
        {
            await _client.DisposeAsync();
            Authority.Dispose();
            Fixture.Dispose();
        }
    }

    private sealed class Person : IApprovalChannel
    {
        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new CardAnswer(Answer));
    }
}
