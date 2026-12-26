using System.Collections.Concurrent;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// The sidebar counts a vault once when the last save of it ends, however many edits the save held and however it ended, and at once for an
/// edit made outside a save, so its numbers are always the open vault's and an import leaves the window's thread free.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SidebarCountsTests : IDisposable
{
    private const int _edits = 20;

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly TempVault _fixture = new();
    private readonly AppAuthority _authority;
    private readonly ConcurrentQueue<Action> _window = new();
    private readonly ManualResetEventSlim _reached = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly ShellViewModel _shell;
    private readonly int _before;
    private int _counts;

    public SidebarCountsTests()
    {
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000
        _authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: _fixture.Home), null, () => new UnlockedScreens.NobodyAnswers());
#pragma warning restore CA2000
        Unlock();
        _shell = Shell(clock);
        RunWindow();
        _before = Counted;
        _shell.PropertyChanged += (_, change) => _counts += change.PropertyName == nameof(ShellViewModel.Projects) ? 1 : 0;
    }

    private AppVaultSession Session => _authority.Session;

    private int Counted => _shell.VaultInView.CountOf(ItemPlace.All);

    public void Dispose()
    {
        _release.Set();
        _shell.Dispose();
        _authority.Dispose();
        _fixture.Dispose();
        _reached.Dispose();
        _release.Dispose();
    }

    [Fact]
    public async Task A_save_of_many_edits_is_counted_once_when_it_ends()
    {
        var saving = Session.WriteAsync(vault => AddAndHold(vault, "NEW", _edits), added => added);
        WhileHeld();

        Assert.Equal((0, _before), (_counts, Counted));
        Assert.Equal(WriteOutcome.Saved, (await Ended(saving)).Outcome);

        Assert.Equal((1, _before + _edits), (_counts, Counted));
    }

    [Fact]
    public async Task A_failed_save_is_counted_once_and_shows_what_the_open_vault_keeps()
    {
        Session.Unlocked!.AddBeforeEachSave(_ => throw new VaultException("There is not enough space on the disk."));

        var saving = Session.WriteAsync(vault => AddAndHold(vault, "NEW", _edits), added => added);
        WhileHeld();
        Assert.Equal(WriteOutcome.Failed, (await Ended(saving)).Outcome);

        Assert.Equal((1, _before + _edits), (_counts, Counted));
        Assert.Equal(_before + _edits, CountedAfresh());
    }

    [Fact]
    public async Task A_save_taken_back_is_counted_once_and_shows_the_vault_as_it_was()
    {
        var saving = Session.WriteWholeAsync<bool>((vault, _) =>
        {
            var before = vault.Checkpoint();
            AddAndHold(vault, "NEW", _edits);
            vault.Restore(before);
            throw new VaultException("Nothing was imported.");
        });
        WhileHeld();
        Assert.Equal(WriteOutcome.Failed, (await Ended(saving)).Outcome);

        Assert.Equal((1, _before), (_counts, Counted));
    }

    [Fact]
    public async Task A_lock_during_a_save_leaves_no_count_and_the_next_unlock_counts_what_was_saved()
    {
        var saving = Session.WriteAsync(vault => AddAndHold(vault, "NEW", _edits), added => added);
        WhileHeld();
        Session.Lock(VaultLockReason.Manual);
        _shell.CountWhenAVaultChanged();
        RunWindow();
        Assert.Equal(0, Counted);

        Assert.Equal(WriteOutcome.Saved, (await Ended(saving)).Outcome);
        Assert.Equal(0, Counted);

        await Session.LockFinished.WaitAsync(_wait, Token);
        Unlock();
        _shell.CountWhenAVaultChanged();
        RunWindow();
        Assert.Equal(_before + _edits, Counted);

        Session.Unlocked!.AddEntry(Item("AFTER"));
        RunWindow();
        Assert.Equal(_before + _edits + 1, Counted);
    }

    [Fact]
    public async Task Another_programs_save_landing_in_a_save_is_counted_with_it()
    {
        var saving = Session.WriteAsync(vault => AddAndHold(vault, "NEW", _edits), added => added);
        WhileHeld();

        using (var other = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            other.AddEntry(Item("ELSEWHERE"));
            other.Save();
        }

        Assert.Equal(WriteOutcome.Saved, (await Ended(saving)).Outcome);

        Assert.Equal((1, _before + _edits + 1), (_counts, Counted));
    }

    [Fact]
    public async Task Overlapping_saves_are_counted_once_when_the_last_one_ends()
    {
        var first = Session.WriteAsync(vault => Add(vault, "FIRST", _edits), added => added);
        var second = Session.WriteAsync(vault => AddAndHold(vault, "SECOND", _edits), added => added);
        WhileHeld();
        await first.WaitAsync(_wait, Token);
        RunWindow();
        Assert.Equal((0, _before), (_counts, Counted));

        await Ended(second);

        Assert.Equal((1, _before + (2 * _edits)), (_counts, Counted));
    }

    [Fact]
    public async Task A_save_started_within_a_save_is_counted_once_when_the_last_one_ends()
    {
        Task<WriteResult<bool>>? inner = null;
        var outer = Session.WriteAsync(
            vault =>
            {
                inner = Session.WriteAsync(again => Add(again, "INNER", _edits), added => added);
                return AddAndHold(vault, "OUTER", _edits);
            },
            added => added);
        WhileHeld();
        Assert.Equal((0, _before), (_counts, Counted));

        _release.Set();
        await outer.WaitAsync(_wait, Token);
        await inner!.WaitAsync(_wait, Token);
        RunWindow();

        Assert.Equal((1, _before + (2 * _edits)), (_counts, Counted));
    }

    [Fact]
    public void An_edit_outside_a_save_is_counted_at_once()
    {
        Session.Unlocked!.AddEntry(Item("ONE"));
        RunWindow();
        Assert.Equal((1, _before + 1), (_counts, Counted));

        Session.Unlocked.AddEntry(Item("TWO"));
        RunWindow();
        Assert.Equal((2, _before + 2), (_counts, Counted));
    }

    [Fact]
    public async Task An_edit_heard_only_after_its_save_ended_is_counted_once()
    {
        var saving = Session.WriteAsync(vault => Add(vault, "NEW", _edits), added => added);
        await saving.WaitAsync(_wait, Token);
        Assert.Equal(0, _counts);

        RunWindow();

        Assert.Equal((1, _before + _edits), (_counts, Counted));
    }

    [Fact]
    public async Task A_window_opened_during_a_save_counts_what_the_save_left()
    {
        var saving = Session.WriteAsync(vault => AddAndHold(vault, "NEW", _edits), added => added);
        Assert.True(_reached.Wait(_wait, Token), "the edit never ran");
        using var opened = Shell(new ManualClock(AppClock.Start));

        await Ended(saving);

        Assert.Equal(_before + _edits, opened.VaultInView.CountOf(ItemPlace.All));
    }

    private static VaultEntry Item(string title) => new() { GroupPath = "services", Title = title, Password = "made-up" };

    private static bool Add(Vault vault, string title, int count)
    {
        for (var index = 0; index < count; index++)
        {
            vault.AddEntry(Item($"{title}{index}"));
        }

        return true;
    }

    private bool AddAndHold(Vault vault, string title, int count)
    {
        Add(vault, title, count);
        _reached.Set();
        _release.Wait(_wait);
        return true;
    }

    /// <summary>Lets the window do all it was asked while the save is held after its edits.</summary>
    private void WhileHeld()
    {
        Assert.True(_reached.Wait(_wait, Token), "the edit never ran");
        RunWindow();
    }

    private async Task<WriteResult<T>> Ended<T>(Task<WriteResult<T>> saving)
    {
        _release.Set();
        var written = await saving.WaitAsync(_wait, Token);
        RunWindow();
        return written;
    }

    private void RunWindow()
    {
        while (_window.TryDequeue(out var action))
        {
            action();
        }
    }

    private int CountedAfresh()
    {
        var section = new VaultSection(Session);
        section.Count();
        return section.CountOf(ItemPlace.All);
    }

    private ShellViewModel Shell(ManualClock clock) => new(Session, _fixture.Home, _authority, clock: clock, post: _window.Enqueue);

    private void Unlock()
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(_fixture.Path_, master.Value));
    }
}
