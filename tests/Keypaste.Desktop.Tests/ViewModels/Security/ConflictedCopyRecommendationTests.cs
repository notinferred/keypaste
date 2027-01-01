using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

/// <summary>Recommendations lists a sync tool's conflicted copy to review and merge, and the session rescues what is open when the file is lost.</summary>
[Trait("Level", "Integration")]
public sealed class ConflictedCopyRecommendationTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private readonly SaidNotices _said = new();

    public ConflictedCopyRecommendationTests()
    {
        _fixture.Sees();
        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    private string Copy => Path.Combine(Path.GetDirectoryName(_fixture.Path_)!, $"{Path.GetFileNameWithoutExtension(_fixture.Path_)} (conflicted copy).kdbx");

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task A_conflicted_copy_its_owner_found_is_reviewed_then_merged_and_leaves_the_list()
    {
        File.Copy(_fixture.Path_, Copy);
        using var recommendations = new RecommendationsViewModel(_session, _fixture.Home);
        using var watch = new VaultFileWatch(_session);
        _clock.Advance(VaultFileWatch.Poll);
        var row = Assert.Single(recommendations.ConflictedCopies);
        Assert.False(recommendations.IsEmpty);

        await recommendations.ReviewAsync(row);
        Assert.True(row.IsReviewed);

        await recommendations.MergeAsync(row);

        Assert.Empty(recommendations.ConflictedCopies);
        Assert.False(File.Exists(Copy));
    }

    [Fact]
    public async Task An_item_kept_against_the_copys_deletion_is_named_before_and_after_the_merge()
    {
        const string kept = "Deleted in the copy but maybe changed since in this vault, so kept in Trash: work/deploy.";
        // Ahead of the real clock the fixture's vault is made on, so the item is the last change the two files share.
        var clock = new ManualClock(DateTimeOffset.UtcNow.AddHours(1));
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password, clock))
        {
            vault.AddEntry(new VaultEntry { Title = "deploy", GroupPath = "work", Password = "p" });
            vault.Save();
        }

        File.Copy(_fixture.Path_, Copy);
        clock.Advance(TimeSpan.FromHours(1));
        using (var copy = ClaimedVault.Open(Copy, TempVault.Password, clock))
        {
            Assert.Equal(DeletionOutcome.Recycled, copy.RemoveEntry(new EntryName("work", "deploy"), out var recycled));
            Assert.True(copy.PurgeRecycled(recycled));
            copy.Save();
        }

        using var recommendations = new RecommendationsViewModel(_session, _fixture.Home) { Toast = _said.Tell };
        var row = new ConflictedCopyRow(recommendations, Copy);

        await recommendations.ReviewAsync(row);
        Assert.Equal(kept, row.Review);

        await recommendations.MergeAsync(row);
        Assert.EndsWith(kept, _said.Last, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "Deleted in this vault, so left out: ")]
    [InlineData(false, "Deleted in the copy, so deleted here: ")]
    public async Task Every_item_a_merge_removes_is_named_before_and_after_it(bool deletedInVault, string said)
    {
        string[] titles = ["a", "b", "c", "d", "e"];
        var clock = new ManualClock(DateTimeOffset.UtcNow.AddHours(1));
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password, clock))
        {
            foreach (var title in titles)
            {
                vault.AddEntry(new VaultEntry { Title = title, GroupPath = "work", Password = "p" });
            }

            clock.Advance(TimeSpan.FromHours(1));
            vault.AddEntry(new VaultEntry { Title = "later", GroupPath = "work", Password = "p" });
            vault.Save();
        }

        File.Copy(_fixture.Path_, Copy);
        clock.Advance(TimeSpan.FromHours(1));
        using (var deleting = ClaimedVault.Open(deletedInVault ? _fixture.Path_ : Copy, TempVault.Password, clock))
        {
            foreach (var title in titles)
            {
                Assert.Equal(DeletionOutcome.Recycled, deleting.RemoveEntry(new EntryName("work", title)));
            }

            Assert.Equal(titles.Length, deleting.EmptyRecycleBin());
            deleting.Save();
        }

        said += "work/a, work/b, work/c, work/d and work/e.";
        using var recommendations = new RecommendationsViewModel(_session, _fixture.Home) { Toast = _said.Tell };
        var row = new ConflictedCopyRow(recommendations, Copy);

        await recommendations.ReviewAsync(row);
        Assert.Equal(said, row.Review);

        await recommendations.MergeAsync(row);
        Assert.EndsWith(said, _said.Last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_copy_whose_only_changes_are_a_move_and_a_saved_search_is_not_said_to_hold_nothing()
    {
        const string said = "Moved in the copy, so moved here: billing/deploy. Saved searches from the copy: mine.";
        var clock = new ManualClock(DateTimeOffset.UtcNow.AddHours(1));
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password, clock))
        {
            vault.AddEntry(new VaultEntry { Title = "deploy", GroupPath = "work", Password = "p" });
            Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "billing", out _));
            vault.Save();
        }

        File.Copy(_fixture.Path_, Copy);
        clock.Advance(TimeSpan.FromHours(1));
        using (var copy = ClaimedVault.Open(Copy, TempVault.Password, clock))
        {
            Assert.Equal(OrganizeOutcome.Moved, copy.MoveEntry(new EntryName("work", "deploy"), "billing", out _));
            copy.WriteSmartGroups([SmartGroups.New("mine", [new SmartCondition(SmartRule.TagIs, "mine")])]);
            copy.Save();
        }

        using var recommendations = new RecommendationsViewModel(_session, _fixture.Home) { Toast = _said.Tell };
        var row = new ConflictedCopyRow(recommendations, Copy);

        await recommendations.ReviewAsync(row);
        Assert.Equal(said, row.Review);

        await recommendations.MergeAsync(row);
        Assert.EndsWith(said, _said.Last, StringComparison.Ordinal);
    }

    /// <summary>A vault's settings, such as whether it uses Trash, are neither compared nor merged, so the review claims only what was compared.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_copy_with_nothing_to_bring_in_is_said_to_lack_only_what_was_compared(bool settingChanged)
    {
        File.Copy(_fixture.Path_, Copy);
        if (settingChanged)
        {
            using var copy = ClaimedVault.Open(Copy, TempVault.Password);
            copy.SetRecyclesDeletedEntries(false);
            copy.Save();
        }

        using var recommendations = new RecommendationsViewModel(_session, _fixture.Home);
        var row = new ConflictedCopyRow(recommendations, Copy);

        await recommendations.ReviewAsync(row);

        Assert.Equal("This copy has no item, folder or saved search your vault doesn't. Merging only moves it in with the backups.", row.Review);
    }

    [Fact]
    public void What_is_open_can_be_saved_back_when_the_file_is_gone()
    {
        File.Delete(_fixture.Path_);

        Assert.Null(_session.SaveOpenCopyOverFile(offered: null));

        Assert.True(File.Exists(_fixture.Path_));
    }
}
