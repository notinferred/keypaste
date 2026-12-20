using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels;

/// <summary>
/// A save from the item pane or New item runs off the window's thread, so what it writes is read before it leaves, and a
/// pane closed or a form cancelled meanwhile neither changes nor loses it (D.6).
/// </summary>
[Trait("Level", "Integration")]
public sealed class SavesOffTheWindowTests : IDisposable
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

    private readonly TempVault _fixture = new();
    private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
    private readonly ClipboardCountdown _countdown = new(new FakeClipboard(), new ManualClock(AppClock.Start));
    private readonly ManualResetEventSlim _held = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly EntriesViewModel _entries;

    public SavesOffTheWindowTests()
    {
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        _entries = new EntriesViewModel(_session, _countdown);
    }

    public void Dispose()
    {
        _release.Set();
        _entries.Dispose();
        _countdown.Dispose();
        _session.Dispose();
        _fixture.Dispose();
        _held.Dispose();
        _release.Dispose();
    }

    [Fact]
    public async Task A_change_queued_behind_another_save_writes_to_its_item_after_the_pane_closes()
    {
        var row = _entries.Rows.Single();
        var name = new EntryName(row.GroupPath, row.Title);
        _entries.Selected = row;
        var detail = _entries.Detail!;
        var holding = HoldTheQueue();

        var leaving = detail.ToggleChecksCommand.ExecuteAsync(null);
        detail.Dispose();
        _release.Set();
        await holding;
        await leaving;

        Assert.True(_session.Read(vault => vault.ReadExclusions(name)!.LeftOutOfChecks, false), "the change did not reach its item once the pane closed");
    }

    [Fact]
    public async Task A_change_whose_save_fails_after_its_pane_closed_still_says_why()
    {
        _entries.Selected = _entries.Rows.Single();
        var detail = _entries.Detail!;
        var holding = HoldTheQueue();

        var leaving = detail.ToggleChecksCommand.ExecuteAsync(null);
        detail.Dispose();
        _session.Lock(VaultLockReason.Manual);
        _release.Set();
        await holding;
        await leaving;

        Assert.Equal("The vault is locked. Unlock it, then try again.", _entries.Error);
    }

    /// <summary>The star and the item's marks show their new state the moment they are pressed, while the save runs behind them, and stay once it lands.</summary>
    [Fact]
    public async Task The_star_and_the_marks_change_at_once_and_their_saves_land()
    {
        _entries.Selected = _entries.Rows.Single();
        var detail = _entries.Detail!;
        var name = detail.Name;
        Assert.False(detail.IsFavorite);
        var holding = HoldTheQueue();

        var starring = detail.ToggleFavoriteCommand.ExecuteAsync(null);
        Assert.True(detail.IsFavorite, "the star waited for its save");
        Assert.False(_session.Read(vault => Favorites.AreFavorite(vault.Tags(name) ?? []), true), "the star's save landed before the queue let it");

        _release.Set();
        await holding;
        await starring;
        Assert.True(detail.IsFavorite);
        Assert.True(_session.Read(vault => Favorites.AreFavorite(vault.Tags(name) ?? []), false));

        _release.Reset();
        holding = HoldTheQueue();
        var leaving = detail.ToggleChecksCommand.ExecuteAsync(null);
        Assert.True(detail.Exclusions.LeftOutOfChecks, "the mark waited for its save");
        _release.Set();
        await holding;
        await leaving;
        Assert.True(_session.Read(vault => vault.ReadExclusions(name)?.LeftOutOfChecks, false));
    }

    /// <summary>A star or a mark whose save fails goes back to what the item holds, and the pane says why.</summary>
    [Fact]
    public async Task A_star_or_a_mark_whose_save_fails_goes_back_and_says_why()
    {
        _entries.Selected = _entries.Rows.Single();
        var detail = _entries.Detail!;
        var holding = HoldTheQueue();

        var starring = detail.ToggleFavoriteCommand.ExecuteAsync(null);
        var hiding = detail.ToggleChecksCommand.ExecuteAsync(null);
        Assert.True(detail.IsFavorite);
        Assert.True(detail.Exclusions.LeftOutOfChecks);

        _session.Lock(VaultLockReason.Manual);
        _release.Set();
        await holding;
        await starring;
        await hiding;

        Assert.False(detail.IsFavorite, "the star stayed on after its save failed");
        Assert.False(detail.Exclusions.LeftOutOfChecks, "the mark stayed on after its save failed");
        Assert.Equal("The vault is locked. Unlock it, then try again.", _entries.Error);
    }

    [Fact]
    public async Task An_edit_being_saved_asks_nothing_about_leaving_and_lands()
    {
        _entries.Selected = _entries.Rows.Single();
        var detail = _entries.Detail!;
        detail.EditPartCommand.Press(ItemParts.Notes);
        detail.DraftNotes = "saved while leaving";
        Assert.NotNull(detail.UnsavedDraft);
        var holding = HoldTheQueue();

        var saving = detail.KeepCommand.ExecuteAsync(null);

        Eventually.Holds(() => detail.IsSaving, _patience, "the edit never began saving");
        Assert.Null(detail.UnsavedDraft);
        Assert.Null(_entries.UnsavedDraft);
        _release.Set();
        await holding;
        await saving;

        Assert.Equal("saved while leaving", _session.Read(vault => vault.ReadEntries().Single().Notes, string.Empty));
    }

    [Fact]
    public async Task New_item_cannot_be_cancelled_while_it_saves_and_its_generated_password_is_kept()
    {
        var form = NewItemForm.Open(_entries, "while-saving");
        var holding = HoldTheQueue();

        var saving = _entries.ConfirmAddCommand.ExecuteAsync(null);

        Eventually.Holds(() => form.IsSaving, _patience, "the form never began saving");
        Assert.False(_entries.CancelAddCommand.CanExecute(null), "Cancel could close a form while it was being saved");
        _release.Set();
        await holding;
        await saving;

        Assert.False(_entries.IsAdding);
        Assert.Null(_entries.Error);
        Assert.Contains(_entries.Rows, row => row.Title == "while-saving");
    }

    /// <summary>A generated value is kept in the generator history through the queue, after the save ahead of it, from a copy the popover's closing cannot clear (D.6).</summary>
    [Fact]
    public async Task A_generated_value_is_kept_through_the_queue_from_its_own_copy()
    {
        var holding = HoldTheQueue();
        var value = new SecretField(_countdown);

        foreach (var c in "kept-after-the-queue")
        {
            value.Type(c);
        }

        var keeping = GeneratorHistoryViewModel.KeepAsync(_session, value, null);
        value.Dispose();

        Assert.False(keeping.IsCompleted, "the value was kept before the save ahead of it finished");
        _release.Set();
        await holding;

        Assert.Null(await keeping);
        Assert.Single(_session.Read(vault => vault.ReadGeneratorHistory(), []));
    }

    /// <summary>Holds the session's queue of window writes until <see cref="_release"/> is set, so a write started next waits behind it.</summary>
    private Task<WriteResult<bool>> HoldTheQueue()
    {
        var holding = _session.WriteAsync(
            _ =>
            {
                _held.Set();
                _release.Wait(_patience, TestContext.Current.CancellationToken);
                return false;
            },
            changed => changed);
        Assert.True(_held.Wait(_patience, TestContext.Current.CancellationToken), "the holding write never ran");
        return holding;
    }
}
