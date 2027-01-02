using System.Collections.Concurrent;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// What the screens read once a save ended, held back here as a large vault's would be: none of it on the window's thread, and the save over
/// meanwhile for a lock, a quit, an edit and an Undo.
/// </summary>
[Trait("Level", "UI")]
public sealed class ReadingsAfterASaveTests
{
    private const string _first = "made-up-first";
    private const string _second = "made-up-second";
    private const string _third = "made-up-third";

    [Fact]
    public Task A_save_from_the_table_has_the_window_read_nothing() => On(async window =>
    {
        window.Table.Type("API_KEY", "dev", _second);
        window.Table.EndEdit();
        window.WatchReads();

        Assert.True(await window.Table.SaveAllAsync());
        await Until(() => !window.Session.IsReadingDue);
        await window.DrainAsync();

        Assert.NotEmpty(window.ReadOn);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, window.ReadOn);
        Assert.Equal(_second, window.Table.Find("API_KEY")!["dev"].Read());
    });

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public Task Saves_from_outside_have_the_window_count_nothing(int writes) => On(async window =>
    {
        window.ShowItems();
        window.WatchReads();
        var lifetime = window.Session.Lifetime!;

        for (var write = 0; write < writes; write++)
        {
            var title = $"from outside {write}";
            Assert.Equal(WriteOutcome.Saved, await Task.Run(() => window.Session.WriteFromOutside(lifetime, vault => { vault.AddEntry(new VaultEntry { Title = title }); return true; }).Outcome, Token));
        }

        await window.DrainAsync();

        Assert.NotEmpty(window.ReadOn);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, window.ReadOn);
        Assert.Equal(1 + writes, window.Shell.Account.Vaults.Single().CountOf(ItemPlace.All));
        Assert.Contains(window.Items.Rows, row => row.Title == "from outside 0");
    });

    /// <summary>The second save lands between the window finding the first one read and taking what it read, and has ended by then or is still read.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public Task A_save_that_lands_as_the_window_takes_the_last_ones_reading_leaves_it_nothing_to_read(int taking, bool hasEnded) => On(async window =>
    {
        window.ShowItems();
        window.WatchReads();
        var lifetime = window.Session.Lifetime!;
        Task<WriteOutcome> Write(string title) => Task.Run(() => window.Session.WriteFromOutside(lifetime, vault => { vault.AddEntry(new VaultEntry { Title = title }); return true; }).Outcome, Token);
        Held? held = null;
        var second = Task.FromResult(WriteOutcome.Failed);
        window.Session.BeforeTaking = () =>
        {
            if (--taking != 0)
            {
                return;
            }

            held = hasEnded ? null : window.HoldReadings();
            second = Write("two");
            Assert.True(SpinWait.SpinUntil(() => held?.Reached.IsSet ?? second.IsCompleted, _wait));
        };

        Assert.Equal(WriteOutcome.Saved, await Write("one"));
        await Until(() => taking <= 0);
        using (held)
        {
            Assert.Equal(!hasEnded, window.Session.IsReadingDue);
        }

        Assert.Equal(WriteOutcome.Saved, await second);
        await window.DrainAsync();

        Assert.DoesNotContain(Environment.CurrentManagedThreadId, window.ReadOn);
        Assert.Equal(3, window.Shell.Account.Vaults.Single().CountOf(ItemPlace.All));
        Assert.Equal(["Login", "one", "two"], window.Items.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task Two_writes_that_end_before_the_window_sees_either_leave_it_nothing_to_read() => On(async window =>
    {
        window.ShowItems();
        window.WatchReads();
        var writes = new[] { "one", "two" }.Select(title => window.Session.WriteAsync(vault => { vault.AddEntry(new VaultEntry { Title = title }); return true; }, added => added)).ToArray();

        // Both end, and are read, with the window busy.
        Assert.True(SpinWait.SpinUntil(() => !window.Session.IsReadingDue, _wait));
        await Task.WhenAll(writes);
        await window.DrainAsync();

        Assert.DoesNotContain(Environment.CurrentManagedThreadId, window.ReadOn);
        Assert.Equal(3, window.Shell.Account.Vaults.Single().CountOf(ItemPlace.All));
    });

    [Fact]
    public Task A_save_is_over_for_a_quit_while_its_readings_run() => On(async window =>
    {
        using var held = window.HoldReadings();
        window.Table.Type("API_KEY", "dev", _second);
        var saving = window.Table.SaveAllAsync();
        await held.ReachedAsync();
        await Until(() => !window.Table.IsSaving);

        Assert.False(saving.IsCompleted);
        Assert.False(window.Session.IsWriting);
        Assert.False(window.Table.HasChanges);
        Assert.True(window.Table.CanChange);
        Assert.Equal("saved", window.Shell.VaultSaveWords);
        Assert.Null(window.Shell.SavesUnderWay);
        Assert.False(window.Shell.AsksBeforeDroppingForm(() => { }));

        held.Release();
        Assert.True(await saving);
    });

    [Fact]
    public Task An_items_save_is_over_for_a_quit_while_the_list_is_read() => On(async window =>
    {
        window.ShowItems();
        window.Items.Selected = window.Items.Rows.Single();
        var pane = window.Items.Detail!;
        pane.EditCommand.Execute(null);
        pane.DraftUsername = "changed";
        using var held = window.HoldReadings();
        pane.SaveCommand.Execute(null);
        await held.ReachedAsync();
        await Until(() => !pane.IsWriting);

        Assert.True(pane.WriteEnded.IsCompleted);
        Assert.Equal(Keypaste.Desktop.Resources.Strings.Saved, pane.SaveWords);
        Assert.Null(window.Shell.SavesUnderWay);
        Assert.False(window.Shell.AsksBeforeDroppingForm(() => { }, saving: true));

        held.Release();
        await Until(() => !pane.IsEditing);
        Assert.Equal("changed", window.Items.Rows.Single().Username);
    });

    [Fact]
    public Task A_field_added_to_an_item_is_not_told_as_lost_while_the_list_is_read() => On(async window =>
    {
        window.ShowItems();
        window.Items.Selected = window.Items.Rows.Single();
        var pane = window.Items.Detail!;
        pane.EditCommand.Execute(null);
        pane.AddEditedFieldCommand.Execute(null);
        var added = pane.EditedFields.Single(row => row.IsNew);
        added.Name = "Access key";
        added.Value.TypeOver("made-up");
        Assert.True(pane.HoldsUnsaved);
        using var held = window.HoldReadings();
        pane.SaveCommand.Execute(null);
        await held.ReachedAsync();
        await Until(() => !pane.IsWriting);

        Assert.False(pane.HoldsUnsaved);

        held.Release();
        await Until(() => !pane.IsEditing);
        Assert.Equal("made-up", window.Session.Read(vault => vault.ReadField(new EntryName(string.Empty, "Login"), "Access key"), null));
    });

    [Fact]
    public Task A_key_just_added_can_be_marked_while_the_readings_run() => On(async window =>
    {
        window.Table.AddKey("PORT");
        window.Table.NewKey!.Value.TypeOver("8080");
        Assert.True(window.Table.FinishNewKey());
        using var held = window.HoldReadings();
        var saving = window.Table.SaveAllAsync();
        await held.ReachedAsync();
        await Until(() => !window.Table.IsSaving);
        var row = window.Table.Find("PORT")!;
        Assert.True(row.IsNew);

        var marking = window.Table.SetNotSecretAsync(row, true);
        held.Release();
        await marking;
        await saving;

        Assert.True(window.Table.Find("PORT")!.IsNotSecret);
    });

    [Fact]
    public Task An_earlier_reading_that_came_to_nothing_leaves_a_later_one() => On(async window =>
    {
        var change = 0;
        window.Table.Type("API_KEY", "dev", _second);
        window.Table.EndEdit();

        // The table's own reading finds the vault changed under it, with a later one already kept.
        var vault = window.Session.Unlocked!;
        var ahead = window.Table.ReadsAhead();
        ahead(vault);
        vault.BeforeTurns = () =>
        {
            if (change++ == 0)
            {
                vault.BeforeTurns = null;
                vault.AddTag(new EntryName(string.Empty, "Login"), "changed");
                ahead(vault);
            }
        };
        ahead(vault);
        var before = vault.WholeReads;

        window.Table.Reload();

        Assert.Equal(before, vault.WholeReads);
        await window.DrainAsync();
    });

    [Fact]
    public Task A_new_items_save_is_over_for_a_quit_while_the_list_is_read() => On(async window =>
    {
        window.ShowItems();
        window.Items.BeginAddCommand.Execute(null);
        var form = window.Items.NewItem!;
        form.Title = "Made";
        using var held = window.HoldReadings();
        window.Items.ConfirmAddCommand.Execute(null);
        await held.ReachedAsync();
        await Until(() => !form.IsWriting);

        Assert.Null(window.Shell.SavesUnderWay);
        Assert.False(window.Shell.AsksBeforeDroppingForm(() => { }, saving: true));

        held.Release();
        await Until(() => window.Items.Rows.Any(row => row.Title == "Made"));
    });

    [Fact]
    public Task A_quit_that_saves_first_goes_on_once_the_save_is_over() => On(async window =>
    {
        using var held = window.HoldReadings();
        window.Table.Type("API_KEY", "dev", _second);
        var left = false;
        Assert.True(window.Shell.AsksBeforeDroppingForm(() => left = true));

        window.Shell.SaveDraftCommand.Execute(null);
        await Until(() => left);

        Assert.Equal(_second, window.Value());
        Assert.False(window.Shell.HasDiscardPrompt);
        held.Release();
    });

    [Fact]
    public Task A_lock_while_the_readings_run_loses_nothing_and_shows_nothing() => On(async window =>
    {
        using var held = window.HoldReadings();
        var lost = 0;
        window.Session.NotSavedAtLock += (_, _) => lost++;
        window.Table.Type("API_KEY", "dev", _second);
        var saving = window.Table.SaveAllAsync();
        await held.ReachedAsync();
        await Until(() => !window.Table.IsSaving);

        window.Session.Lock(VaultLockReason.Manual);
        await window.Session.LockFinished.WaitAsync(_wait, Token);
        Assert.Null(window.Session.Unlocked);
        window.Table.Dispose();
        held.Release();
        await saving.WaitAsync(_wait, Token);
        await window.DrainAsync();

        Assert.Equal(0, lost);
        Assert.Empty(window.Table.Rows);
        window.Unlock();
        Assert.Equal(_second, window.Value());
    });

    [Theory]
    [InlineData(_third)]
    [InlineData(_first)]
    public Task A_value_typed_while_the_readings_run_is_made_over_what_was_saved(string typed) => On(async window =>
    {
        using var held = window.HoldReadings();
        window.Table.Type("API_KEY", "dev", _second);
        var saving = window.Table.SaveAllAsync();
        await held.ReachedAsync();
        await Until(() => !window.Table.IsSaving);

        window.Table.Type("API_KEY", "dev", typed);
        Assert.Equal(1, window.Table.ChangeCount);
        var again = window.Table.SaveAllAsync();
        Assert.NotSame(saving, again);
        held.Release();

        await saving;
        Assert.True(await again);
        Assert.Equal(typed, window.Value());
        Assert.Equal(typed, window.Table.Find("API_KEY")!["dev"].Read());
        Assert.False(window.Table.HasChanges);
        Assert.False(window.Table.IsSaving);
    });

    [Fact]
    public Task An_Undo_while_the_readings_of_the_next_save_run_takes_back_its_own_save_alone() => On(async window =>
    {
        window.Table.Type("API_KEY", "dev", _second);
        Assert.True(await window.Table.SaveAllAsync());
        var undo = window.Shell.Toasts.Shown.Select(toast => toast.Content.Offer).OfType<ToastAction>().Single();
        using var held = window.HoldReadings();
        window.Table.Type("OTHER", "dev", _third);
        var saving = window.Table.SaveAllAsync();
        await held.ReachedAsync();
        await Until(() => !window.Table.IsSaving);

        undo.Run();
        await Until(() => window.Value() == _first);
        held.Release();
        await saving;
        await Until(() => !window.Session.IsReadingDue);
        await window.DrainAsync();

        Assert.Equal(_first, window.Table.Find("API_KEY")!["dev"].Read());
        Assert.Equal(_third, window.Table.Find("OTHER")!["dev"].Read());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_write_that_saves_nothing_has_no_screen_read(bool refused) => On(async window =>
    {
        window.ShowItems();
        List<bool> told = [];
        window.Session.WriteEnded += (_, saved) => told.Add(saved);
        var before = window.Session.Unlocked!.WholeReads;

        var written = await window.Session.WriteAsync(vault => { vault.RemoveEntry(new EntryName(string.Empty, refused ? "Login" : "absent")); return refused ? throw new VaultException("made up") : false; }, changed => changed);
        await window.DrainAsync();

        Assert.Equal(refused ? WriteOutcome.Failed : WriteOutcome.NothingToSave, written.Outcome);
        Assert.Equal([false], told);
        // The count alone follows what was refused, since the vault held it until it was taken back.
        Assert.Equal(refused ? 1 : 0, window.Session.Unlocked!.WholeReads.Items - before.Items);
    });

    [Fact]
    public Task A_project_page_that_closed_is_not_read() => On(async window =>
    {
        using var held = window.HoldWrite();
        window.Table.Type("API_KEY", "dev", _second);
        var saving = window.Table.SaveAllAsync();
        window.Table.Dispose();
        held.Release();
        await saving;
        var written = window.Session.Unlocked!.WholeReads.Projects - held.ProjectsBefore;

        // As the edit found it and as it left it.
        Assert.Equal(2, written);
    });

    [Fact]
    public Task A_screen_that_fails_is_reported_and_leaves_the_others_their_readings() => On(
        async window =>
        {
            window.ShowItems();
            window.WatchReads();

            await window.Session.WriteAsync(vault => { vault.AddEntry(new VaultEntry { Title = "one" }); return true; }, added => added);
            await window.DrainAsync();

            Assert.Equal(CrashSites.ReadingSite, Assert.Single(window.Failures).Site);
            Assert.DoesNotContain(Environment.CurrentManagedThreadId, window.ReadOn);
            Assert.Equal(2, window.Shell.Account.Vaults.Single().CountOf(ItemPlace.All));
        },
        fails: true);

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task On(Func<Window, Task> test, bool fails = false) => HeadlessSession.On(async () =>
    {
        using Window window = new(fails);
        await window.DrainAsync();
        await test(window);
    });

    private static async Task Until(Func<bool> holds)
    {
        var until = DateTime.UtcNow + _wait;

        while (!holds())
        {
            Assert.True(DateTime.UtcNow < until, "it never came");
            await Task.Delay(5, Token);
        }
    }

    private sealed class Held(Action release) : IDisposable
    {
        internal ManualResetEventSlim Reached { get; } = new();

        internal int ProjectsBefore { get; init; }

        internal Task ReachedAsync() => Until(() => Reached.IsSet);

        internal void Release() => release();

        public void Dispose()
        {
            release();
            Reached.Dispose();
        }
    }

    private sealed class Window : IDisposable
    {
        private readonly TempVault _fixture = new();
        private readonly ManualResetEventSlim _readings = new(true);
        private readonly ManualResetEventSlim _write = new();
        private Held? _held;

        internal Window(bool fails)
        {
            using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
            {
                foreach (var entry in vault.ReadEntries())
                {
                    vault.RemoveEntry(EntryName.Of(entry) with { Uuid = entry.Uuid });
                }

                vault.AddEntry(new VaultEntry { Title = "Login", Password = "made-up" });
                new EnvStore(vault).Set("shop", "dev", "API_KEY", _first);
                new EnvStore(vault).Set("shop", "dev", "OTHER", _first);
                vault.Save();
            }

            Session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home) { Unexpected = (failure, site) => Failures.Add((failure, site)) };
            Unlock();

            // Before the screens', as another screen's would be.
            Session.WriteEnded += (_, _) =>
            {
                if (fails)
                {
                    throw new InvalidOperationException("made up");
                }

                _held?.Reached.Set();
                _readings.Wait(_wait);
            };
            Shell = new ShellViewModel(Session, _fixture.Home, authority: null, clock: Session.Clock, post: UiThread.Post);
            Shell.OpenProjectCommand.Execute("shop");
            Table = Assert.IsType<EnvSetsViewModel>(Shell.Content).OpenProject!.Table;
        }

        internal AppVaultSession Session { get; }

        internal ShellViewModel Shell { get; }

        internal ProjectTableViewModel Table { get; }

        internal EntriesViewModel Items => Assert.IsType<EntriesViewModel>(Shell.Content);

        internal ConcurrentBag<(Exception Failure, string Site)> Failures { get; } = [];

        internal ConcurrentBag<int> ReadOn { get; } = [];

        internal void ShowItems() => Shell.SelectedSidebarRow = Shell.SidebarRows.OfType<PlaceRow>().First(row => row.Place == ItemPlace.All);

        internal void WatchReads() => Session.Unlocked!.BeforeTurns = () => ReadOn.Add(Environment.CurrentManagedThreadId);

        internal string? Value() => Session.Read(vault => Keypaste.Core.Projects.ProjectTable.ReadValue(vault, "shop", "API_KEY", "dev"), null);

        internal Held HoldReadings()
        {
            _readings.Reset();
            return _held = new Held(_readings.Set);
        }

        internal Held HoldWrite()
        {
            _ = Session.WritingAsync(() => _write.Wait(_wait));
            return new Held(_write.Set) { ProjectsBefore = Session.Unlocked!.WholeReads.Projects };
        }

        internal void Unlock()
        {
            using var master = TempVault.Secret(TempVault.Password);
            Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(_fixture.Path_, master.Value));
        }

        internal async Task DrainAsync()
        {
            await Until(() => !Session.IsReadingDue);
            await Shell.Recommendations.Checking;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            _readings.Set();
            _write.Set();
            Shell.Dispose();
            Session.Dispose();
            _fixture.Dispose();
            _readings.Dispose();
            _write.Dispose();
        }
    }
}
