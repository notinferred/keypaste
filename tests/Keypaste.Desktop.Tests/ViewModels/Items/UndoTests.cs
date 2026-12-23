using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>Edit › Undo: each change it reverses returns the vault, as the file holds it, to its state before.</summary>
[Trait("Level", "Integration")]
public sealed class UndoTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;
    private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
    private readonly ClipboardCountdown _countdown;
    private readonly EntriesViewModel _entries;

    public UndoTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-undo-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers/live", Username = "root", Password = "p1" });
            vault.AddEntry(new VaultEntry { Title = "staging", GroupPath = "servers", Password = "p2" });
            vault.AddEntry(new VaultEntry { Title = "spare", GroupPath = "other", Password = "p3" });
            Assert.Equal(GroupOutcome.Created, vault.CreateGroup("servers", "empty", out _));
            vault.Save();
        }

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vaultPath, master.Value));
        }

        _countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        _entries = new EntriesViewModel(_session, _countdown);
    }

    public void Dispose()
    {
        _entries.Dispose();
        _countdown.Dispose();
        _session.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    public static TheoryData<string> Changes =>
    [
        "delete item", "duplicate item",
    ];

    [Theory]
    [MemberData(nameof(Changes))]
    public void Undo_returns_the_vault_to_its_state_before(string change)
    {
        var before = VaultState();

        Make(change);
        Assert.Null(_entries.Error);
        Assert.NotEqual(before, VaultState());
        Assert.True(_entries.CanUndo);

        _entries.UndoCommand.Press();

        Assert.Null(_entries.Error);
        Assert.False(_entries.CanUndo);
        Assert.Equal(before, VaultState());
    }

    [Fact]
    public void Undoing_a_delete_shows_the_item_again_in_the_pane()
    {
        Make("delete item");
        Assert.Null(_entries.Detail);

        _entries.UndoCommand.Press();

        Assert.NotNull(_entries.Selected);
        Assert.NotNull(_entries.Detail);
    }

    [Theory]
    [InlineData("delete item", true)]
    [InlineData("duplicate item", false)]
    public void The_Restore_link_is_offered_for_a_delete_alone(string change, bool offered)
    {
        Make(change);

        Assert.Equal(offered, _entries.OffersRestore);
    }

    [Fact]
    public void A_delete_that_goes_to_the_bin_does_not_ask()
    {
        Select("servers/staging");
        _entries.DeleteCommand.Press();

        Assert.False(_entries.IsConfirmingDelete);
        Assert.DoesNotContain(_entries.Rows, row => row.Path == "servers/staging");
    }

    [Fact]
    public void Undoing_a_duplicate_deletes_it_as_any_delete_does()
    {
        Make("duplicate item");
        _entries.UndoCommand.Press();

        Assert.Single(_session.Unlocked!.ReadRecycled());
    }

    [Fact]
    public void A_later_write_from_anywhere_ends_the_undo_and_the_vault_keeps_it()
    {
        Make("duplicate item");
        Assert.True(_entries.CanUndo);

        var write = _session.Write(vault => vault.RemoveEntry(new EntryName("other", "spare"), out _), _ => true);
        Assert.Equal(WriteOutcome.Saved, write.Outcome);
        Assert.False(_entries.CanUndo);
        Assert.False(_entries.UndoCommand.CanExecute(null));

        using var reopened = ClaimedVault.Open(_vaultPath, _master);
        Assert.NotNull(reopened.Find("servers/staging (copy)"));
    }

    [Fact]
    public void A_group_is_not_restored_over_one_that_took_its_name()
    {
        var vault = _session.Unlocked!;
        Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("other", out var deleted));
        Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "other", out _));

        Assert.Equal(GroupOutcome.DestinationOccupied, vault.RestoreDeletedGroup(deleted!));
    }

    private void Make(string change)
    {
        switch (change)
        {
            case "delete item":
                Select("servers/staging");
                _entries.DeleteCommand.Press();
                break;

            case "duplicate item":
                Select("servers/staging");
                _entries.DuplicateCommand.Press();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "no such change");
        }
    }

    private void Select(string path) => _entries.Selected = _entries.Rows.Single(row => row.Path == path);

    /// <summary>Every live item's place and values and every group, read back from the file.</summary>
    private string VaultState()
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        var items = vault.ReadEntries()
            .Select(entry => $"{entry.GroupPath}|{entry.Title}|{entry.Username}|{entry.Password}")
            .Order(StringComparer.Ordinal);

        return string.Join("\n", items.Concat(vault.ReadGroupPaths().Order(StringComparer.Ordinal)));
    }
}
