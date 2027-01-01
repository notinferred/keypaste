using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>What the shell says of a real merge of another program's save.</summary>
[Trait("Level", "Integration")]
public sealed class MergeNoticeTests
{
    private const string _agent = "claude-code";
    private const string _changed = """{"acaf":1,"mode":"ask"}""";

    /// <summary>The strip says why another program's save wasn't merged, and for an older format the one thing to do (A19, merge-refused).</summary>
    [Theory]
    [InlineData(VaultMergeSaveOutcome.BelowKdbx4, "Couldn’t merge: save Personal.kdbx as KDBX 4 in KeePassXC.")]
    [InlineData(VaultMergeSaveOutcome.AnotherVault, "Couldn’t merge: the file now holds another vault.")]
    [InlineData(VaultMergeSaveOutcome.KeyRefused, "Couldn’t merge: the password or key you unlocked with no longer opens the file.")]
    [InlineData(VaultMergeSaveOutcome.SaveFailed, "Couldn’t merge: the merged vault could not be saved: the disk is full.")]
    [InlineData(VaultMergeSaveOutcome.NotConverted, "keypaste couldn’t take in what another program saved. The file wasn’t changed, and what’s open here stays open.")]
    [InlineData(VaultMergeSaveOutcome.FormatTooNew, "A newer keypaste saved this vault, and this version can’t take that in. The file wasn’t changed, and what’s open here stays open. Update keypaste.")]
    public void A_refused_merge_says_why(VaultMergeSaveOutcome outcome, string said) =>
        Assert.Equal(said, MergeNotice.NotMerged(new MergeResult(outcome, "the disk is full.", null, [], false, AppClock.Start), "Personal.kdbx"));

    [Fact]
    public void A_merge_changing_a_retired_agent_record_carries_it_and_says_nothing_of_settings()
    {
        using var fixture = new TempVault();
        var retired = new EntryName(ReservedGroups.Agents, _agent);
        using var open = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        Assert.True(open.WriteRecord(retired, AcafIds.Agent, "acaf", """{"acaf":1,"mode":"automatic"}"""));
        open.Save();

        using (var other = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            Assert.True(other.WriteRecord(retired, AcafIds.Agent, "acaf", _changed));
            other.Save();
        }

        open.AddEntry(new VaultEntry { Title = "mine", Password = TempVault.ExamplePassword });
        var merged = open.MergeAnotherSave();
        using var copy = merged.Copy;

        Assert.Equal(VaultMergeSaveOutcome.Saved, merged.Outcome);
        Assert.Contains(_changed, copy!.ReadRecords(ReservedGroups.Agents, "acaf").Select(record => record.Value));

        var said = MergeNotice.Saved(new MergeResult(VaultMergeSaveOutcome.Saved, string.Empty, merged.Report, [], true, DateTimeOffset.UnixEpoch));

        Assert.DoesNotContain("settings", said, StringComparison.Ordinal);
        Assert.DoesNotContain(_agent, said, StringComparison.Ordinal);
    }

    /// <summary>Each thing a merge could not keep both of is one sentence, three at most before the rest are counted, and the vault is named only when it is not the one on screen.</summary>
    [Fact]
    public void Each_change_both_copies_made_is_one_sentence()
    {
        static EntryName Item(string title) => new(string.Empty, title);
        MergeResult Merged(VaultMergeReport report) => new(VaultMergeSaveOutcome.Saved, string.Empty, report, [Item("mine")], true, DateTimeOffset.UnixEpoch);

        Assert.Equal("Merged another program's save.", MergeNotice.Saved(Merged(new VaultMergeReport(true, [], [], []))));
        Assert.Equal("Merged another program's save of billing.kdbx.", MergeNotice.Saved(Merged(new VaultMergeReport(true, [], [], [])), "billing.kdbx"));

        var conflict = Merged(new VaultMergeReport(true, [new MergeConflict(Item(".env.newsletter"), OpenCopyCurrent: true)], [], []) { Combined = [Item("GitHub")] });
        Assert.Equal("Merged another program's save. .env.newsletter's older copy is in its History. GitHub's older copy is in its History.", MergeNotice.Saved(conflict));
        Assert.Equal([".env.newsletter"], MergeNotice.MachineNames(conflict));

        var kept = Merged(new VaultMergeReport(true, [], [new MergeKeptItem(Item("a"), true, true), new MergeKeptItem(Item("b"), false, false)], [new MergeRenamedGroup("Work", "Job")]) { ReplacedSmartGroups = ["Old", "Older"] });
        Assert.Equal(
            "Merged another program's save. a was deleted in one copy and changed in the other. It is in Trash. b was deleted in one copy and changed in the other. It was kept. "
            + "Work was renamed in both copies. The name Job was not kept. 2 more were merged the same way.",
            MergeNotice.Saved(kept));
    }

    /// <summary>A version that held more of a later keypaste's data than the merge took over is named, whichever side it was on.</summary>
    [Theory]
    [InlineData(true, "GitHub's older copy is in its History.")]
    [InlineData(false, "Changed on both sides, so the copy's version is only in the history: GitHub.")]
    public void A_merged_copy_names_an_item_whose_earlier_version_held_more_than_was_taken_over(bool copyIsCurrent, string said) =>
        Assert.Equal(said, MergeNotice.DifferencesOfConflictedCopy(new VaultMergeReport(true, [new MergeConflict(new EntryName(string.Empty, "GitHub"), copyIsCurrent) { LeftOut = true }], [], [])));

    /// <summary>A smart group both copies changed is named in the notice, which stays, since the earlier version is lost.</summary>
    [Fact]
    public void A_smart_group_both_copies_changed_is_named_and_the_notice_stays()
    {
        var report = new VaultMergeReport(true, [], [], []) { ReplacedSmartGroups = ["Work logins"] };
        var merged = new MergeResult(VaultMergeSaveOutcome.Saved, string.Empty, report, [], true, DateTimeOffset.UnixEpoch);

        Assert.Contains("Work logins", MergeNotice.Saved(merged), StringComparison.Ordinal);
        Assert.True(MergeNotice.NamesAConflict(merged));
    }
}
