using System.Security.Cryptography;
using System.Text;
using KeePassLib;
using KeePassLib.Collections;
using KeePassLib.Cryptography.Cipher;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Merging another program's save with the open copy of a vault, on real files the vendored
/// library writes: the open copy's changes are keypaste's own, made through <see cref="Vault"/>, and the other program's are made
/// through KeePassLib directly, a revision of the entry as it was before each change, as KeePass and KeePassXC save one.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultMergeTests : IDisposable
{
    private const string _password = "correct horse battery staple";
    private const string _work = "work";
    private const string _keePassXcStamp = "_LAST_MODIFIED";

    private static readonly EntryName _stripe = new(_work, "stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-merge-").FullName;

    /// <summary>When the open copy and each save keypaste makes in these tests stamp their changes, on a clock that never moves.</summary>
    private static readonly DateTime _now = new(2026, 7, 26, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>When every object the tests start from was last changed, two hours before the open copy's edits.</summary>
    private static readonly DateTime _seeded = _now.AddHours(-2);

    /// <summary>When the other program saves a change the tests want later than the open copy's.</summary>
    private static readonly DateTime _later = _now.AddHours(1);

    private readonly ManualClock _clock = new(new DateTimeOffset(_now));

    /// <summary>The vault the open copy reads and keeps its base of.</summary>
    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    /// <summary>The same vault as the other program saves it, a copy of the first until it does.</summary>
    private string FilePath => Path.Combine(_directory, "file.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Use is not content: whichever copy merges into which, the later access time and the larger count are kept, and no item is changed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UsesOnBothCopies_KeepTheLaterTimeAndTheLargerCount_InEitherOrder_AndChangeNoItem(bool fileIntoOpen)
    {
        Seed("stripe", "github");
        var early = _seeded.AddMinutes(10);
        var late = _seeded.AddMinutes(20);
        InFile(VaultPath, database => Use(Entry(database, "stripe"), late, 2));
        InFile(FilePath, database => Use(Entry(database, "stripe"), early, 7));
        var (openPath, filePath) = fileIntoOpen ? (FilePath, VaultPath) : (VaultPath, FilePath);

        using (var open = ClaimedVault.Open(openPath, _password, _clock))
        using (var file = ClaimedVault.Open(filePath, _password, _clock))
        {
            Assert.Equal(VaultMergeOutcome.Merged, open.MergeInto(file, out var report));
            Assert.False(report!.TookFromOpenCopy);
            Assert.Empty(report.Taken);
            Assert.Empty(report.Combined);
            Assert.Empty(report.Conflicts);
            Assert.Empty(report.Kept);
            file.Save();
        }

        Read(filePath, database =>
        {
            var stripe = Entry(database, "stripe");
            Assert.Equal((late, 7UL), (stripe.LastAccessTime, stripe.UsageCount));
            Assert.Equal((_seeded, 0u), (stripe.LastModificationTime, stripe.History.UCount));
            Assert.Equal(0UL, Entry(database, "github").UsageCount);
        });
    }

    /// <summary>A use the open copy counted and no save wrote is still to be written by the merged copy that replaces it.</summary>
    [Fact]
    public void UsesTheOpenCopyCounted_ArePendingInTheMergedCopy_OverTheFilesEdit()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.True(open.CountUse(_stripe, new DateTimeOffset(_later)));
        InFile(FilePath, database => Edit(database, "stripe", _seeded.AddMinutes(5), entry => SetPassword(entry, "theirs")));

        using var merged = MergeKeeping(open, out var report);

        Assert.False(report.TookFromOpenCopy);
        Assert.True(merged.UsesPending);
        Assert.Equal("theirs", merged.Find(_stripe)!.Password);
        Assert.Equal(new PersonUse(new DateTimeOffset(_later), 1), merged.ReadUses()[merged.EntryUuid(_stripe)!]);
        Assert.True(merged.SaveUses());
        Read(FilePath, database => Assert.Equal(1UL, Entry(database, "stripe").UsageCount));
    }

    /// <summary>A merge refused leaves the file's copy as it was, uses included.</summary>
    [Fact]
    public void AMergeRefused_LeavesNoUsePending()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.True(open.CountUse(_stripe, new DateTimeOffset(_later)));
        var other = Path.Combine(_directory, "other.kdbx");
        using (var created = ClaimedVault.Create(other, _password, _clock))
        {
            created.Save();
        }

        using var file = ClaimedVault.Open(other, _password, _clock);
        Assert.Equal(VaultMergeOutcome.AnotherVault, open.MergeInto(file, out _));
        Assert.False(file.UsesPending);
    }

    private static void Use(PwEntry entry, DateTime at, ulong count)
    {
        entry.LastAccessTime = at;
        entry.UsageCount = count;
    }

    [Fact]
    public void AnEntryRenamedAndMovedInTheFile_IsMatchedByItsUuid()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        var uuid = open.EntryUuid(_stripe);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "stripe-live")));
            MoveTo(Entry(database, "stripe-live"), AddGroup(database, "billing"), _later);
        });

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Assert.Single(database.RootGroup.GetEntries(true));
            Assert.Equal(uuid, entry.Uuid.ToHexString());
            Assert.Equal(("billing", "stripe-live", "mine"), (entry.ParentGroup.Name, Title(entry), Password(entry)));
            Assert.Equal([Value("stripe", 0), "mine", Value("stripe", 0)], HistoryPasswords(entry));
        });
        Assert.Equal(new EntryName("billing", "stripe-live"), Assert.Single(report.Combined));
    }

    /// <summary>Field types and order are the entry's custom data, so a copy that changed only them is the newer version of that entry.</summary>
    [Fact]
    public void FieldTypesAndOrderTheOpenCopyAloneChanged_SurviveAMergeWithTheFilesOtherChange()
    {
        Seed(
            database =>
            {
                Entry(database, "stripe").Strings.Set("Region", new ProtectedString(false, "eu"));
                Entry(database, "stripe").Strings.Set("KEY", new ProtectedString(true, "sk-1"));
            },
            "stripe",
            "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal(ItemEditOutcome.Edited, open.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text)], Order = ["Region", "KEY"] }).Outcome);
        InFile(FilePath, database => Edit(database, "github", _later, entry => SetPassword(entry, "theirs")));

        using var merged = MergeKeeping(open, out _);

        // The merge's own upgrade typed the field the file left untyped.
        Assert.Equal([new EntryField("Region", false, false) { Type = FieldType.Text }, new EntryField("KEY", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }], merged.Fields(_stripe));
        Assert.Equal("theirs", merged.Find(new EntryName(_work, "github"))!.Password);
    }

    /// <summary>The file holds the base's version in the entry's history, so its change is taken though its clock stamped it earlier.</summary>
    [Fact]
    public void AnEntryOnlyTheFileChanged_IsTheFilesVersion_EvenWhenStampedEarlier()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database => Edit(database, "stripe", _seeded.AddHours(-1), entry => SetPassword(entry, "theirs")));

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal("theirs", merged.Find(_stripe)!.Password);
        Assert.False(report.TookFromOpenCopy);
        Assert.Empty(report.Conflicts);
    }

    [Fact]
    public void AnEntryOnlyThisCopyChanged_IsThisCopysVersion()
    {
        Seed("stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Edit(database, "github", _later, entry => SetPassword(entry, "theirs")));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            Assert.Equal("mine", Password(Entry(database, "stripe")));
            Assert.Equal([Value("stripe", 0)], HistoryPasswords(Entry(database, "stripe")));
            Assert.Equal("theirs", Password(Entry(database, "github")));
        });
        Assert.True(report.TookFromOpenCopy);
        Assert.Empty(report.Conflicts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEntryBothChanged_KeepsTheNewerCurrent_AndTheOtherInItsHistory(bool fileNewer)
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Edit(database, "stripe", fileNewer ? _later : _seeded.AddHours(1), entry => SetPassword(entry, "theirs")));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal(fileNewer ? "theirs" : "mine", Password(entry));
            Assert.Equal([Value("stripe", 0), fileNewer ? "mine" : "theirs"], HistoryPasswords(entry));
        });
        Assert.Equal(new MergeConflict(_stripe, OpenCopyCurrent: !fileNewer), Assert.Single(report.Conflicts));
    }

    /// <summary>
    /// Remembering generator settings changes only the item's custom data, and is stamped as an edit, so a file that changed the
    /// password since keeps both: the file's password and the open copy's settings, with no conflict to report.
    /// </summary>
    [Fact]
    public void Remembered_generator_settings_on_one_side_and_a_password_on_the_other_are_both_kept()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        var settings = SecretRecipe.For(PassphraseRecipe.Default with { Capitalize = true });
        Assert.True(open.RememberGeneratorSettings(_stripe, settings));
        InFile(FilePath, database => Edit(database, "stripe", _seeded.AddHours(1), entry => SetPassword(entry, "theirs")));

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal("theirs", merged.Find(_stripe)!.Password);
        Assert.Equal(settings, merged.ReadGeneratorSettings(_stripe));
        Assert.Empty(report.Conflicts);
    }

    /// <summary>Neither copy's change is dropped: one is current a second later and the other in history at its own second.</summary>
    [Fact]
    public void AnEntryBothChangedInOneSecond_KeepsBoth_EachInASecondOfItsOwn()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        var second = _now;
        Assert.Equal(second, open.ReadTimes(_stripe)!.Modified.UtcDateTime);
        InFile(FilePath, database => Edit(database, "stripe", second, entry => SetPassword(entry, "theirs")));
        string? current = null;

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            current = Password(entry);
            Assert.Contains(current, (string[])["mine", "theirs"]);
            Assert.Equal(second.AddSeconds(1), entry.LastModificationTime);
            Assert.Equal(second, Assert.Single(entry.History, version => Password(version) == (current == "mine" ? "theirs" : "mine")).LastModificationTime);
            Assert.Equal((int)entry.History.UCount, entry.History.Select(version => version.LastModificationTime).Distinct().Count());
        });
        Assert.Equal(current == "mine", Assert.Single(report.Conflicts).OpenCopyCurrent);
    }

    /// <summary>An app that only stamps an item, as KeePassXC does on recycling it, changed nothing, so an edit of that second is current.</summary>
    [Fact]
    public void AnEntryTheFileOnlyStampedInTheSecondOfAnEdit_KeepsTheEditCurrent()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        var second = _now;
        InFile(FilePath, database => Entry(database, "stripe").LastModificationTime = second);

        Merge(open);

        Read(FilePath, database => Assert.Equal("mine", Password(Entry(database, "stripe"))));
    }

    /// <summary>A sync service putting back a copy from before this copy's save loses neither the change nor the item that save wrote.</summary>
    [Fact]
    public void AFileFromAnOlderFork_KeepsAChangeThisCopySaved()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        open.AddEntry(new VaultEntry { Title = "github", GroupPath = _work, Password = "added" });
        open.Save();

        var report = Merge(open);

        Read(FilePath, database =>
        {
            Assert.Equal("mine", Password(Entry(database, "stripe")));
            Assert.Equal("added", Password(Entry(database, "github")));
        });
        Assert.True(report.TookFromOpenCopy);
        Assert.Empty(report.Conflicts);
    }

    /// <summary>With nothing unsaved and a file that descends, the result is the file as Reload would give it, though the file trimmed a version this copy still holds.</summary>
    [Fact]
    public void NothingUnsaved_AndAFileThatDescends_MergesToExactlyTheFile()
    {
        Seed(database => Revise(database, "stripe", 10), "stripe", "github", "aws");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs"));
            Purge(database, "github", _later);
            AddEntry(Group(database, _work), "gitlab", _later);
        });

        using var merged = MergeKeeping(open, out var report);
        using var file = ClaimedVault.Open(FilePath, _password, _clock);

        Assert.False(report.TookFromOpenCopy);
        Assert.Empty(report.Conflicts);
        Assert.Empty(report.Kept);
        Assert.Empty(report.RenamedGroups);
        Assert.Equal(file.ReadEntries(includeReserved: true), merged.ReadEntries(includeReserved: true));
        Assert.Equal(Revisions(file.ReadHistory(_stripe)!), Revisions(merged.ReadHistory(_stripe)!));
        Assert.Equal(file.TombstoneCount, merged.TombstoneCount);
    }

    /// <summary>
    /// A sync of a file another device edited after its clock fell behind lists the item's history by
    /// position in the file, as KeePass and KeePassXC do, so its edit's revision stays the newest though
    /// it is stamped before the one it follows.
    /// </summary>
    [Fact]
    public void AFileEditedFromADeviceWhoseClockWasBehind_ListsItsHistoryByPosition()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => SetPassword(entry, "ahead"));
            Edit(database, "stripe", _seeded.AddMinutes(30), entry => SetPassword(entry, "behind"));
            Edit(database, "stripe", _seeded.AddMinutes(31), entry => SetPassword(entry, "behind-again"));
        });

        using var merged = MergeKeeping(open, out var report);

        Assert.False(report.TookFromOpenCopy);
        Assert.Equal("behind-again", merged.Find(_stripe)!.Password);
        Assert.Equal(["behind", "ahead", Value("stripe", 0)], merged.ReadHistory(_stripe)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>
    /// A merge of an item both copies changed keeps the file's versions in the file's order and puts the version it displaced after
    /// them, so the file's edit from a device whose clock was behind stays after the version it followed.
    /// </summary>
    [Fact]
    public void AnItemBothChanged_KeepsHistoryInPositionOrder_ThoughAClockWasBehind()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => SetPassword(entry, "ahead"));
            Edit(database, "stripe", _seeded.AddMinutes(30), entry => SetPassword(entry, "behind"));
        });

        using var merged = MergeKeeping(open, out _);

        Assert.Equal("mine", merged.Find(_stripe)!.Password);
        Assert.Equal(["behind", "ahead", Value("stripe", 0)], merged.ReadHistory(_stripe)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>A merge trims history to the vault's limit by dropping the earliest written version, not the earliest stamped.</summary>
    [Fact]
    public void AMergeTrimmingHistory_DropsTheEarliestWrittenVersion_NotTheEarliestStamped()
    {
        Seed(database => database.HistoryMaxItems = 2, "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _seeded.AddHours(-1), entry => SetPassword(entry, "behind"));
            Edit(database, "stripe", _seeded.AddMinutes(-50), entry => SetPassword(entry, "behind-again"));
        });

        Merge(open);

        Read(FilePath, database => Assert.Equal(["behind", "behind-again"], HistoryPasswords(Entry(database, "stripe"))));
    }

    /// <summary>The version this copy's edit replaced is later than all the file kept, so at the limit the file's older one goes, though only another item changed there.</summary>
    [Fact]
    public void AMergeAtTheHistoryLimit_KeepsTheVersionJustReplaced_NotTheOneBeforeIt()
    {
        Seed(database => database.HistoryMaxItems = 1, "stripe", "github");
        InFile(VaultPath, database => Edit(database, "stripe", _seeded.AddMinutes(1), entry => SetPassword(entry, "second")));
        File.Copy(VaultPath, FilePath, overwrite: true);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal([Value("stripe", 0)], open.ReadHistory(_stripe)!.Select(revision => revision.Fields.Password));
        Update(open, "stripe", "third");
        InFile(FilePath, database => Edit(database, "github", _later, entry => SetPassword(entry, "theirs")));

        Merge(open);

        Read(FilePath, database =>
        {
            Assert.Equal("third", Password(Entry(database, "stripe")));
            Assert.Equal(["second"], HistoryPasswords(Entry(database, "stripe")));
        });
    }

    /// <summary>A version a merge kept is spared only until the item's next edit, whichever copy made it, so the version that edit replaced takes its place.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public void AVersionAMergeKept_IsSparedNoMore_OnceEitherCopyEditedTheItem(int limit, bool here)
    {
        Seed(database => database.HistoryMaxItems = limit, "stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(VaultPath, database => Edit(database, "stripe", _seeded.AddMinutes(1), entry => SetPassword(entry, "theirs")));
        using var merged = open.MergeAnotherSave().Copy!;
        Assert.Equal(("mine", "theirs"), (merged.Find(_stripe)!.Password, merged.ReadHistory(_stripe)![0].Fields.Password));

        if (here)
        {
            Update(merged, "stripe", "last");
        }
        else
        {
            Update(merged, "github", "last");
        }

        InFile(VaultPath, database =>
        {
            if (here)
            {
                Edit(database, "github", _later, entry => SetPassword(entry, "other"));
                return;
            }

            // As KeePassXC edits: the marks stay, and the earliest version goes at the limit whatever marks it.
            KeePassXcModel.Edit(Entry(database, "stripe"), _later, keepsCustomData: true, entry => SetPassword(entry, "last"));

            while (Entry(database, "stripe").History.UCount > limit)
            {
                Entry(database, "stripe").History.RemoveAt(0);
            }
        });
        using var last = merged.MergeAnotherSave().Copy!;

        Assert.Equal("last", last.Find(_stripe)!.Password);
        Assert.Equal(limit == 1 ? ["mine"] : ["mine", "theirs"], last.ReadHistory(_stripe)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>A file put back as it was many edits ago shares no version with this copy, whose versions are the later ones, so the file's go first.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public void AnOlderFilePutBack_LeavesTheNewestVersionsInHistory(int limit)
    {
        Seed(database => database.HistoryMaxItems = limit, "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Save(1, limit + 1);
        var earlier = File.ReadAllBytes(VaultPath);
        Save(limit + 2, (2 * limit) + 2);
        File.WriteAllBytes(VaultPath, earlier);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Update(open, "stripe", "last");

        using var merged = open.MergeAnotherSave().Copy!;

        Assert.Equal("last", merged.Find(_stripe)!.Password);
        Assert.Equal(
            [.. Enumerable.Range(0, limit - 1).Select(back => $"{(2 * limit) + 2 - back}"), $"{limit + 1}"],
            merged.ReadHistory(_stripe)!.Select(revision => revision.Fields.Password));

        void Save(int first, int last)
        {
            for (var value = first; value <= last; value++)
            {
                _clock.Advance(TimeSpan.FromMinutes(1));
                Update(open, "stripe", $"{value}");
                open.Save();
            }
        }
    }

    [Fact]
    public void HistoryVersionsSharingASecond_AreAllKept()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _seeded.AddMinutes(30), entry => SetPassword(entry, "first"));
            Edit(database, "stripe", _seeded.AddMinutes(30), entry => SetPassword(entry, "second"));
            Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs"));
        });

        Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("theirs", Password(entry));
            Assert.Equal([Value("stripe", 0), "first", "second", "mine"], HistoryPasswords(entry));
        });
    }

    /// <summary>
    /// With the vault keeping no history, the version the merge displaced survives the save and a reopen, though KeePassLib trims every
    /// entry to the vault's limits each time it writes or reads a file, and the entry's next edit hands it back to that trimming.
    /// </summary>
    [Fact]
    public void TheDisplacedVersion_IsKeptPastTheHistoryLimit_ThroughASaveAndAReopen()
    {
        Seed(database => database.HistoryMaxItems = 0, "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs")));

        using (var merged = MergeKeeping(open, out _))
        {
            Assert.Equal("mine", Assert.Single(merged.ReadHistory(_stripe)!).Fields.Password);
            merged.Save();
        }

        Read(FilePath, database => Assert.Equal(["mine"], HistoryPasswords(Entry(database, "stripe"))));

        using (var reopened = ClaimedVault.Open(FilePath, _password, _clock))
        {
            Assert.Equal("mine", Assert.Single(reopened.ReadHistory(_stripe)!).Fields.Password);
            Update(reopened, "stripe", "next");
            reopened.Save();
        }

        Read(FilePath, database => Assert.Empty(Entry(database, "stripe").History));
    }

    /// <summary>
    /// A known limit: which versions a merge kept is marked only until the item's next edit, so from then on a version is compared with the one
    /// before it in the history, which may come from the other copy, and a field only one copy had reads as removed though nobody removed it.
    /// </summary>
    [Fact]
    public void AfterAMergeAndAnEdit_AVersionIsComparedWithTheOtherCopys_AndNothingIsLost()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.True(open.SetFields(_stripe, [new FieldWrite("MINE", "mine", Protect: false)]));
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => entry.Strings.Set("THEIRS", new ProtectedString(false, "1")));
            Edit(database, "stripe", _later.AddMinutes(1), entry => entry.Strings.Set("THEIRS", new ProtectedString(false, "2")));
        });
        Merge(open);

        using var merged = ClaimedVault.Open(FilePath, _password, new ManualClock(new DateTimeOffset(_later.AddHours(1))));
        Assert.Equal(["Added MINE, Changed THEIRS", "merge", "merge", "Added THEIRS", "oldest"], Said());

        Assert.True(merged.SetFields(_stripe, [new FieldWrite("NEXT", "1", Protect: false)]));
        Assert.Equal(["Added NEXT", "Added MINE", "Added THEIRS, Removed MINE", "Added MINE, Removed THEIRS", "Added THEIRS", "oldest"], Said());

        IEnumerable<string> Said() => merged.ReadVersions(_stripe)!.Select(version => version.IsFromMerge ? "merge" : version.IsOldest ? "oldest"
            : string.Join(", ", version.Changes.Select(change => $"{change.Kind} {change.Name}")));
    }

    /// <summary>
    /// Versions a merge kept under keypaste 1.0.0's mark, under the current one, or one of each, are spared by the vault's trimming
    /// through an open and a save, which renames neither, and the entry's next edit hands them all back to it.
    /// </summary>
    [Theory]
    [InlineData(PwEntry.LegacyKeptVersionKey, PwEntry.LegacyKeptVersionKey)]
    [InlineData(PwEntry.KeptVersionKey, PwEntry.KeptVersionKey)]
    [InlineData(PwEntry.LegacyKeptVersionKey, PwEntry.KeptVersionKey)]
    public void VersionsMarkedUnderEitherName_AreKeptPastTheHistoryLimit_UntilTheEntrysNextEdit(string firstMark, string secondMark)
    {
        Seed("stripe", "github");
        InFile(VaultPath, database =>
        {
            database.HistoryMaxItems = 0;
            var entry = Entry(database, "stripe");
            Revise(database, "stripe", 2);
            entry.History.GetAt(0).CustomData.Set(firstMark, "1");
            entry.History.GetAt(1).CustomData.Set(secondMark, "1");
        });

        using (var open = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Assert.Equal(2, open.ReadHistory(_stripe)!.Count);
            Assert.True(open.AddTag(new EntryName(_work, "github"), "elsewhere"));
            open.Save();
        }

        Read(VaultPath, database => Assert.Equal(
            [firstMark, secondMark],
            Entry(database, "stripe").History.Select(version => version.CustomData.Single(item => item.Key != ItemKinds.CustomDataKey).Key)));

        using (var open = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Update(open, "stripe", "next");
            open.Save();
        }

        Read(VaultPath, database => Assert.Empty(Entry(database, "stripe").History));
    }

    /// <summary>
    /// A version keypaste 1.0.0's merge marked in the file and the same version unmarked in the open copy are one version, so a merge
    /// between a 1.0.0 device's save and a later keypaste keeps it once, and what this merge keeps carries only the current mark.
    /// </summary>
    [Fact]
    public void AVersionUnder1_0_0sMark_IsTheSameVersionUnmarked_AndAMergeKeepsItOnce()
    {
        Seed(database => Revise(database, "stripe", 1), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs"));
            Entry(database, "stripe").History.GetAt(0).CustomData.Set(PwEntry.LegacyKeptVersionKey, "1");
        });

        Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("theirs", Password(entry));
            Assert.Single(HistoryPasswords(entry), password => password == Value("stripe", 0));
            var displaced = Assert.Single(entry.History, version => Password(version) == "mine");
            Assert.Equal([PwEntry.KeptVersionKey], displaced.CustomData.Select(item => item.Key).Where(key => key != ItemKinds.CustomDataKey));
        });
    }

    /// <summary>An entry the file changed and this copy did not keeps the history the file gives it, its two identical versions included.</summary>
    [Fact]
    public void EntriesTheMergeDidNotTouch_KeepTheirHistory()
    {
        Seed("stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            var github = Entry(database, "github");
            github.CreateBackup(null);
            github.CreateBackup(null);
            SetPassword(github, "theirs");
            github.LastModificationTime = _later;
        });

        Merge(open);

        Read(FilePath, database => Assert.Equal([Value("github", 0), Value("github", 0)], HistoryPasswords(Entry(database, "github"))));
    }

    [Fact]
    public void AMoveOnOneSide_IsKept_AndMovesOnBoth_TakeTheLaterLocationChange()
    {
        Seed(
            database =>
            {
                AddGroup(database, "home");
                AddGroup(database, "away");
            },
            "mine-moves",
            "theirs-moves",
            "both-theirs-later",
            "both-mine-later");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Move(open, "mine-moves", "home");
        Move(open, "both-theirs-later", "home");
        Move(open, "both-mine-later", "home");
        InFile(FilePath, database =>
        {
            var away = Group(database, "away");
            MoveTo(Entry(database, "theirs-moves"), away, _later);
            MoveTo(Entry(database, "both-theirs-later"), away, _later);
            MoveTo(Entry(database, "both-mine-later"), away, _seeded.AddMinutes(30));
        });

        Merge(open);

        Read(FilePath, database =>
        {
            Assert.Equal("home", Entry(database, "mine-moves").ParentGroup.Name);
            Assert.Equal("away", Entry(database, "theirs-moves").ParentGroup.Name);
            Assert.Equal(("away", _later), (Entry(database, "both-theirs-later").ParentGroup.Name, Entry(database, "both-theirs-later").LocationChanged));
            Assert.Equal("home", Entry(database, "both-mine-later").ParentGroup.Name);
            Assert.True(Entry(database, "both-mine-later").LocationChanged > _seeded.AddMinutes(30));
        });
    }

    [Fact]
    public void AGroupMoveThatWouldMakeACycle_KeepsTheFilesPlace()
    {
        Seed(database =>
        {
            AddGroup(database, "alpha");
            AddGroup(database, "beta");
        });
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal(GroupOutcome.Moved, open.MoveGroup("alpha", "beta", out _));
        InFile(FilePath, database =>
        {
            var beta = Group(database, "beta");
            beta.ParentGroup.Groups.Remove(beta);
            Group(database, "alpha").AddGroup(beta, true);
            beta.LocationChanged = _later;
        });

        Merge(open);

        Read(FilePath, database =>
        {
            Assert.Same(database.RootGroup, Group(database, "alpha").ParentGroup);
            Assert.Same(Group(database, "alpha"), Group(database, "beta").ParentGroup);
        });
    }

    [Fact]
    public void APurgeInTheFile_RemovesAnEntryThisCopyDidNotChange()
    {
        Seed("stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "github", "mine");
        var purged = PwUuid.Zero;
        InFile(FilePath, database => purged = Purge(database, "stripe", _later));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            Assert.DoesNotContain(database.RootGroup.GetEntries(true), entry => Title(entry) == "stripe");
            Assert.Contains(database.DeletedObjects, tombstone => tombstone.Uuid.Equals(purged));
        });
        Assert.Empty(report.Kept);
    }

    /// <summary>A purge that never saw this copy's change keeps it in the bin, stamped after the deletion so another program's merge keeps it too.</summary>
    [Fact]
    public void APurgeInTheFile_OfAnEntryChangedHere_KeepsItInTheBin_StampedAfterTheDeletion()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Purge(database, "stripe", _later));

        VaultMergeReport report;
        using (var merged = MergeKeeping(open, out report))
        {
            Assert.Empty(merged.ReadEntries());
            Assert.Equal("stripe", Assert.Single(merged.ReadRecycled()).Title);
            merged.Save();
        }

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal(("mine", _later.AddSeconds(1)), (Password(entry), entry.LastModificationTime));
            Assert.Equal(database.RecycleBinUuid, entry.ParentGroup.Uuid);
            Assert.Equal(Group(database, _work).Uuid, entry.PreviousParentGroup);
            Assert.Equal([Value("stripe", 0), "mine"], HistoryPasswords(entry));
            Assert.Empty(database.DeletedObjects);
        });
        Assert.Equal(new MergeKeptItem(_stripe, DeletedInFile: true, Recycled: true), Assert.Single(report.Kept));
    }

    [Fact]
    public void APurgeHere_OfAnEntryTheFileChanged_KeepsTheFilesVersion()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Purge(open, "stripe");
        InFile(FilePath, database => Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs")));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal(("theirs", _later.AddSeconds(1)), (Password(entry), entry.LastModificationTime));
            Assert.Equal(database.RecycleBinUuid, entry.ParentGroup.Uuid);
            Assert.DoesNotContain(database.DeletedObjects, tombstone => tombstone.Uuid.Equals(entry.Uuid));
        });
        Assert.Equal(new MergeKeptItem(_stripe, DeletedInFile: false, Recycled: true), Assert.Single(report.Kept));
    }

    /// <summary>A deletion this copy saved removes again an item an older copy brings back, unless that copy changed it after the deletion, as KeePass decides.</summary>
    [Fact]
    public void ADeletionAlreadyWritten_RemovesAgainACopyNoNewerThanIt()
    {
        Seed("stripe", "github");
        InFile(FilePath, database => Edit(database, "github", _later, entry => SetPassword(entry, "theirs")));
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Purge(open, "stripe");
        Purge(open, "github");
        open.Save();

        Merge(open);

        Read(FilePath, database =>
        {
            Assert.DoesNotContain(database.RootGroup.GetEntries(true), entry => Title(entry) == "stripe");
            var github = Entry(database, "github");
            Assert.Equal("theirs", Password(github));
            Assert.DoesNotContain(database.DeletedObjects, tombstone => tombstone.Uuid.Equals(github.Uuid));
            Assert.Single(database.DeletedObjects);
        });
    }

    /// <summary>
    /// An item this copy did not change is the file's whole when the file's is stamped later, though the file kept no version of it, as
    /// KeePassXC stamps an item it recycles: no conflict, nothing added to its history and nothing taken from this copy.
    /// </summary>
    [Fact]
    public void AnItemOnlyTheFileChanged_WithoutKeepingAVersion_IsTheFilesWhole()
    {
        Seed(database => Recycle(database, AddEntry(Group(database, _work), "binned", _seeded)), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            var from = entry.ParentGroup;
            MoveTo(entry, database.RootGroup.FindGroup(database.RecycleBinUuid, true)!, _later);
            entry.PreviousParentGroup = from.Uuid;
            entry.LastModificationTime = _later;
        });

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal(database.RecycleBinUuid, entry.ParentGroup.Uuid);
            Assert.Empty(entry.History);
        });
        Assert.Empty(report.Conflicts);
        Assert.False(report.TookFromOpenCopy);
    }

    /// <summary>KeePassXC rewrites an item's <c>_LAST_MODIFIED</c> on every save, so a new stamp alone is no change to the item.</summary>
    [Fact]
    public void AStampKeePassXcRewrote_IsNotAChangeToTheItem()
    {
        Seed(database => Entry(database, "stripe").CustomData.Set(_keePassXcStamp, "first save"), "stripe", "other");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            Entry(database, "stripe").CustomData.Set(_keePassXcStamp, "next save");
            Edit(database, "other", _later, entry => entry.CustomData.Set("KPXC_note", "theirs"));
        });

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Empty(entry.History);
            Assert.Equal(_seeded, entry.LastModificationTime);
        });
        Assert.Empty(report.Conflicts);
    }

    /// <summary>Two devices changing different fields of one entry both keep their change, and neither version is lost.</summary>
    [Fact]
    public void ChangesToDifferentFields_AreBothKept()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, "https://theirs.test"))));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("mine", Password(entry));
            Assert.Equal("https://theirs.test", entry.Strings.ReadSafe(PwDefs.UrlField));
            Assert.True(entry.LastModificationTime > _later);
            Assert.Contains(entry.History, version => Password(version) == "mine" && version.Strings.ReadSafe(PwDefs.UrlField).Length == 0);
            Assert.Contains(entry.History, version => version.Strings.ReadSafe(PwDefs.UrlField) == "https://theirs.test");
        });
        Assert.Equal(_stripe, Assert.Single(report.Combined));
        Assert.Empty(report.Conflicts);
        Assert.True(report.TookFromOpenCopy);
    }

    [Fact]
    public void ABothChangedField_IsTheNewers_WhileAFieldOnlyTheOlderChangedJoinsIt()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.True(open.UpdateEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Username = "older-user", Password = "mine" }));
        InFile(FilePath, database => Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "theirs"))));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("theirs", Password(entry));
            Assert.Equal("older-user", entry.Strings.ReadSafe(PwDefs.UserNameField));
            Assert.Contains(entry.History, version => Password(version) == "mine");
        });
        Assert.Single(report.Combined);
    }

    [Fact]
    public void AFieldTheNewerChangedAndPutBack_IsTheNewers()
    {
        Seed("stripe");
        var seeded = string.Empty;
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            seeded = Password(Entry(database, "stripe"));
            Edit(database, "stripe", _later.AddMinutes(-1), entry => entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "theirs")));
            Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, seeded)));
        });

        _ = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal(seeded, Password(entry));
            Assert.Contains(entry.History, version => Password(version) == "mine");
        });
    }

    [Fact]
    public void WithNoVersionBothKeep_TheNewerWinsAndTheOlderIsInHistory()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, "https://theirs.test")));
            Entry(database, "stripe").History.Clear();
        });

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.NotEqual("mine", Password(entry));
            Assert.Contains(entry.History, version => Password(version) == "mine");
        });
        Assert.Empty(report.Combined);
        Assert.Single(report.Conflicts);
    }

    /// <summary>KeePassXC keeps a version without its custom data, and that version still shows the file descends from this copy's.</summary>
    [Fact]
    public void AVersionKeePassXcKeptWithoutCustomData_IsStillTheBase()
    {
        Seed(database => Entry(database, "stripe").CustomData.Set("KeePassXC-Browser Settings", "{}"), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "theirs")));
            Entry(database, "stripe").History.GetAt(0).CustomData.Remove("KeePassXC-Browser Settings");
        });

        var report = Merge(open);

        Read(FilePath, database => Assert.Single(Entry(database, "stripe").History));
        Assert.Empty(report.Conflicts);
    }

    /// <summary>The item KeePassXC recycles keeps no version and carries a new stamp, and is still the file's whole.</summary>
    [Fact]
    public void AnItemKeePassXcRecycledAndRestamped_IsTheFilesWhole()
    {
        Seed(
            database =>
            {
                Recycle(database, AddEntry(Group(database, _work), "binned", _seeded));
                Entry(database, "stripe").CustomData.Set(_keePassXcStamp, "first save");
            },
            "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            entry.CustomData.Set(_keePassXcStamp, "next save");
            MoveTo(entry, database.RootGroup.FindGroup(database.RecycleBinUuid, true)!, _later);
            entry.LastModificationTime = _later;
        });

        var report = Merge(open);

        Read(FilePath, database => Assert.Empty(Entry(database, "stripe").History));
        Assert.Empty(report.Conflicts);
    }

    /// <summary>
    /// A later save from a copy forked before this copy saved its change keeps that change in history, though this copy holds nothing
    /// unsaved: its content differs from the file's, so the file's version does not stand for it.
    /// </summary>
    [Fact]
    public void ALaterSaveFromAForkTakenBeforeThisCopysSave_KeepsThisCopysChangeInHistory()
    {
        Seed("stripe");
        var fork = Path.Combine(_directory, "fork.kdbx");
        File.Copy(VaultPath, fork);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        open.Save();
        InFile(fork, database => Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs")));
        File.Copy(fork, FilePath, overwrite: true);

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("theirs", Password(entry));
            Assert.Contains("mine", HistoryPasswords(entry));
        });
        Assert.Single(report.Conflicts);
    }

    /// <summary>Recycling is a move, so the item ends in the bin with the other copy's edit.</summary>
    [Fact]
    public void ARecycledEntry_KeepsTheOtherCopysEdit()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal(DeletionOutcome.Recycled, open.RemoveEntry(_stripe, out _));
        InFile(FilePath, database => Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs")));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("theirs", Password(entry));
            Assert.Equal(database.RecycleBinUuid, entry.ParentGroup.Uuid);
        });
        Assert.Empty(report.Conflicts);
        Assert.Equal(new MergeKeptItem(new EntryName("Recycle Bin", "stripe"), DeletedInFile: false, Recycled: true), Assert.Single(report.Kept));
    }

    /// <summary>A restore is a change the purge never saw, so the item stays where the restore put it.</summary>
    [Fact]
    public void ARestore_SurvivesAPurgeThatDidNotSeeIt()
    {
        Seed(database => Recycle(database, Entry(database, "stripe")), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal(RestoreOutcome.Restored, open.RestoreRecycled(Assert.Single(open.ReadRecycled()).Id));
        InFile(FilePath, database => Purge(database, "stripe", _later));

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal((Group(database, _work).Uuid, _later.AddSeconds(1)), (entry.ParentGroup.Uuid, entry.LastModificationTime));
            Assert.Empty(database.DeletedObjects);
        });
        Assert.Equal(new MergeKeptItem(_stripe, DeletedInFile: true, Recycled: false), Assert.Single(report.Kept));
    }

    [Fact]
    public void AGroupDeletedInTheFile_StaysWhileTheMergePutsAnEntryInIt()
    {
        Seed(database => AddEntry(AddGroup(database, "old"), "legacy", _seeded));
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        open.AddEntry(new VaultEntry { Title = "fresh", GroupPath = "old", Password = "added" });
        var legacy = PwUuid.Zero;
        InFile(FilePath, database =>
        {
            legacy = Purge(database, "legacy", _later);
            var old = Group(database, "old");
            old.ParentGroup.Groups.Remove(old);
            database.DeletedObjects.Add(new PwDeletedObject(old.Uuid, _later));
        });

        Merge(open);

        Read(FilePath, database =>
        {
            Assert.Equal(["fresh"], Group(database, "old").Entries.Select(Title));
            Assert.Equal(legacy, Assert.Single(database.DeletedObjects).Uuid);
        });
    }

    /// <summary>Each copy made its own bin: the file's is the result's, and what the open copy's held moves into it with where it came from.</summary>
    [Fact]
    public void TwoRecycleBins_BecomeTheFilesBin_AndNothingInEitherIsListed()
    {
        Seed("stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal(DeletionOutcome.Recycled, open.RemoveEntry(_stripe, out _));
        var theirBin = PwUuid.Zero;
        InFile(FilePath, database =>
        {
            Recycle(database, Entry(database, "github"));
            theirBin = database.RecycleBinUuid;
        });

        using (var merged = MergeKeeping(open, out _))
        {
            Assert.Empty(merged.ReadEntries());
            Assert.Equal(["github", "stripe"], merged.ReadRecycled().Select(recycled => recycled.Title).Order(StringComparer.Ordinal));
            merged.Save();
        }

        Read(FilePath, database =>
        {
            Assert.Equal(theirBin, database.RecycleBinUuid);
            Assert.All(new[] { "stripe", "github" }.Select(title => Entry(database, title)), entry =>
            {
                Assert.Equal(theirBin, entry.ParentGroup.Uuid);
                Assert.Equal(Group(database, _work).Uuid, entry.PreviousParentGroup);
            });
        });
    }

    /// <summary>Attachments travel inside the versions that hold them, never re-encoded.</summary>
    [Fact]
    public void AnAttachmentNeitherSideEdited_IsKeptByteForByte_CurrentAndInHistory()
    {
        var statement = RandomNumberGenerator.GetBytes(3000);
        var key = RandomNumberGenerator.GetBytes(300);
        Seed("stripe", "github");
        using (var vault = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            using MemoryStream content = new(statement);
            Assert.True(vault.AddAttachment(_stripe, "statement.pdf", content, out _));
            Update(vault, "stripe", "second");
            vault.Save();
        }

        File.Copy(VaultPath, FilePath, overwrite: true);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        using (MemoryStream content = new(key))
        {
            Assert.True(open.AddAttachment(new EntryName(_work, "github"), "id.pem", content, out _));
        }

        InFile(FilePath, database => Edit(database, "stripe", _later, entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "theirs"))));

        Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            var holding = entry.History.Append(entry).Where(version => version.Binaries.Get("statement.pdf") is not null).ToList();
            Assert.Equal([Value("stripe", 0), "second", "mine", "second", "mine"], holding.Select(Password));
            Assert.All(holding, version => Assert.Equal(statement, version.Binaries.Get("statement.pdf").ReadData()));
            Assert.Equal(key, Entry(database, "github").Binaries.Get("id.pem").ReadData());
        });
    }

    [Fact]
    public void EntryCustomData_TravelsWithItsVersion()
    {
        Seed(database => Entry(database, "stripe").CustomData.Set("KPXC_note", "base"), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Edit(database, "stripe", _later, entry => entry.CustomData.Set("KPXC_note", "theirs")));

        Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal("theirs", entry.CustomData.Get("KPXC_note"));
            Assert.Equal("base", Assert.Single(entry.History, version => Password(version) == "mine").CustomData.Get("KPXC_note"));
        });
    }

    /// <summary>The result is built inside the file's parse, so its meta, cipher and key derivation are the file's.</summary>
    [Fact]
    public void TheFilesMetaAndHeader_AreKept()
    {
        Seed("stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database =>
        {
            database.Name = "theirs";
            database.Description = "their notes";
            database.DefaultUserName = "them";
            database.HistoryMaxItems = 7;
            database.DataCipherUuid = new ChaCha20Engine().CipherUuid;
            database.KdfParameters.SetUInt64(Argon2Kdf.ParamIterations, 2);
            Edit(database, "github", _later, entry => SetPassword(entry, "theirs"));
        });

        Merge(open);

        Read(FilePath, database =>
        {
            Assert.Equal(("theirs", "their notes", "them", 7), (database.Name, database.Description, database.DefaultUserName, database.HistoryMaxItems));
            Assert.Equal(new ChaCha20Engine().CipherUuid, database.DataCipherUuid);
            Assert.Equal(2UL, database.KdfParameters.GetUInt64(Argon2Kdf.ParamIterations, 0));
            Assert.Equal("mine", Password(Entry(database, "stripe")));
        });
    }

    [Fact]
    public void TheMergedFile_StaysKdbx40_UnlessItHolds41Content()
    {
        Seed("stripe", "github");

        using (var open = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Update(open, "stripe", "mine");
            InFile(FilePath, database => Edit(database, "github", _later, entry => SetPassword(entry, "theirs")));
            Merge(open);
        }

        Assert.Equal("KeePass database 4.0", KeePassInterop.Probe(FilePath, out _)!.Version);

        // An item kept in the bin carries where it came from, which only KDBX 4.1 writes.
        using (var open = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Update(open, "github", "mine");
            InFile(FilePath, database => Purge(database, "github", _later.AddMinutes(1)));
            Merge(open);
        }

        Assert.Equal("KeePass database 4.1", KeePassInterop.Probe(FilePath, out _)!.Version);
    }

    /// <summary>An item's Auto-Type settings and window associations travel with its version, as keypaste's Auto-Type reads them.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEntrysAutoTypeSettings_TravelWithItsVersion(bool fileNewer)
    {
        Seed(
            database =>
            {
                var autoType = Entry(database, "stripe").AutoType;
                autoType.DefaultSequence = "{USERNAME}{TAB}{PASSWORD}{ENTER}";
                autoType.Add(new AutoTypeAssociation("*Firefox*", "{PASSWORD}{ENTER}"));
            },
            "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        InFile(FilePath, database => Edit(database, "stripe", fileNewer ? _later : _seeded.AddHours(1), entry =>
        {
            SetPassword(entry, "theirs");
            entry.AutoType.Enabled = false;
            entry.AutoType.ObfuscationOptions = AutoTypeObfuscationOptions.UseClipboard;
            entry.AutoType.DefaultSequence = "{PASSWORD}{ENTER}";
            entry.AutoType.Clear();
            entry.AutoType.Add(new AutoTypeAssociation("//Chrome//", string.Empty));
        }));

        Merge(open);

        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            var theirs = Password(entry) == "theirs" ? entry : Assert.Single(entry.History, version => Password(version) == "theirs");
            var mine = Password(entry) == "mine" ? entry : Assert.Single(entry.History, version => Password(version) == "mine");
            Assert.Equal(fileNewer ? "theirs" : "mine", Password(entry));
            Assert.Equal(
                (false, AutoTypeObfuscationOptions.UseClipboard, "{PASSWORD}{ENTER}", "//Chrome//"),
                (theirs.AutoType.Enabled, theirs.AutoType.ObfuscationOptions, theirs.AutoType.DefaultSequence, Assert.Single(theirs.AutoType.Associations).WindowName));
            Assert.Equal(
                (true, AutoTypeObfuscationOptions.None, "{USERNAME}{TAB}{PASSWORD}{ENTER}", "*Firefox*"),
                (mine.AutoType.Enabled, mine.AutoType.ObfuscationOptions, mine.AutoType.DefaultSequence, Assert.Single(mine.AutoType.Associations).WindowName));
        });
    }

    /// <summary>
    /// A group both copies changed is the newer whole, its Auto-Type setting, default sequence, tags and custom data with it, and KDBX
    /// keeps no group history, so the report names the name the other version gave it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGroupChangedInBoth_IsTheNewerWhole_AndTheNameItLostIsNamed(bool fileNewer)
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal(GroupOutcome.Renamed, open.RenameGroup(_work, "billing", out _));
        InFile(FilePath, database =>
        {
            var work = Group(database, _work);
            work.EnableAutoType = false;
            work.DefaultAutoTypeSequence = "{USERNAME}{ENTER}";
            work.Tags.Add("finance");
            work.CustomData.Set("KPXC_group", "theirs");
            work.Notes = "their notes";
            work.LastModificationTime = fileNewer ? _later : _seeded.AddHours(1);
        });

        var report = Merge(open);

        Read(FilePath, database =>
        {
            var group = Assert.Single(database.RootGroup.Groups);
            if (fileNewer)
            {
                Assert.Equal((_work, false, "{USERNAME}{ENTER}", "their notes"), (group.Name, group.EnableAutoType, group.DefaultAutoTypeSequence, group.Notes));
                Assert.Equal(["finance"], group.Tags);
                Assert.Equal("theirs", group.CustomData.Get("KPXC_group"));
            }
            else
            {
                Assert.Equal(("billing", (bool?)null, string.Empty, string.Empty), (group.Name, group.EnableAutoType, group.DefaultAutoTypeSequence, group.Notes));
                Assert.Empty(group.Tags);
                Assert.Empty(group.CustomData);
            }
        });
        Assert.Equal(fileNewer ? new MergeRenamedGroup(_work, "billing") : new MergeRenamedGroup("billing", _work), Assert.Single(report.RenamedGroups));
    }

    /// <summary>
    /// A tombstone wins over a pairing's or a scoped token's record whatever the times or changes: one copy retired the record and the
    /// other changed it afterwards, which would keep an ordinary item in the bin, or in place in a vault that does not recycle. A computer
    /// still on 1.0.0 verifies the token records 1.0.1 leaves in place, so a revocation must not come back (SECURITY law 14).
    /// </summary>
    [Theory]
    [InlineData(ReservedGroups.Browsers, true, true)]
    [InlineData(ReservedGroups.Browsers, true, false)]
    [InlineData(ReservedGroups.Browsers, false, true)]
    [InlineData(ReservedGroups.Browsers, false, false)]
    [InlineData(ReservedGroups.Tokens, true, true)]
    [InlineData(ReservedGroups.Tokens, true, false)]
    [InlineData(ReservedGroups.Tokens, false, true)]
    [InlineData(ReservedGroups.Tokens, false, false)]
    public void ATombstone_WinsOverAPairingsOrATokensRecord_ThatTheOtherCopyChanged(string group, bool removedHere, bool recycles)
    {
        const string pairing = "Chrome on desk";
        var record = new EntryName(group, pairing);
        Seed("stripe");
        using (var vault = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            vault.SetRecyclesDeletedEntries(recycles);
            vault.AddEntry(new VaultEntry { GroupPath = group, Title = pairing, Password = new string('a', 64) });
            vault.Save();
        }

        File.Copy(VaultPath, FilePath, overwrite: true);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        if (removedHere)
        {
            if (open.RemoveEntry(record, out var recycled) == DeletionOutcome.Recycled)
            {
                open.PurgeRecycled(recycled);
            }

            InFile(FilePath, database => Edit(database, pairing, _later, entry => entry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, "https://example.com"))));
        }
        else
        {
            Assert.True(open.UpdateEntry(open.Find(record)! with { Url = "https://example.com" }));
            InFile(FilePath, database => Purge(database, pairing, _later));
        }

        var report = Merge(open);

        using var merged = ClaimedVault.Open(FilePath, _password, _clock);
        Assert.Null(merged.Find(record));
        Assert.Empty(merged.ReadRecycled());
        Assert.Empty(report.Kept);
        Assert.Equal(1, merged.TombstoneCount);
    }

    /// <summary>
    /// The tombstone wins only in keypaste's own tokens group: in a root group named <c>.keypaste/tokens</c>, or in
    /// <c>.KEYPASTE/tokens</c>, which keypaste never writes, the record is a person's own item, and one copy's later change keeps it as
    /// it keeps any item (F.156b).
    /// </summary>
    [Theory]
    [InlineData(ReservedGroups.Tokens, false)]
    [InlineData("lookalike", true)]
    [InlineData(".KEYPASTE/tokens", true)]
    public void ATombstoneWinsOverATokensRecord_OnlyInTheTokensGroup(string place, bool kept)
    {
        const string id = "t7d2e";
        SeedTokenRecord(id);
        InFile(VaultPath, database =>
        {
            var entry = Entry(database, id);
            if (place == "lookalike")
            {
                MoveTo(entry, AddGroup(database, ReservedGroups.Tokens), _seeded);
            }
            else if (place != ReservedGroups.Tokens)
            {
                Group(database, ReservedGroups.Root).Name = ".KEYPASTE";
            }
        });
        File.Copy(VaultPath, FilePath, overwrite: true);

        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        var name = new EntryName(place == "lookalike" ? ReservedGroups.Tokens : place, id);
        if (open.RemoveEntry(name, out var recycled) == DeletionOutcome.Recycled)
        {
            Assert.True(open.PurgeRecycled(recycled));
        }

        InFile(FilePath, database => Edit(database, id, _later, entry => entry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, "https://ci.example"))));

        Merge(open);

        var held = false;
        Read(FilePath, database => held = database.RootGroup.GetEntries(true).Any(entry => Title(entry) == id));
        Assert.True(kept == held, $"Expected the record in {place} to be {(kept ? "kept" : "dropped")}, and it was {(held ? "kept" : "dropped")}.");
    }

    /// <summary>
    /// A scoped token 1.0.0 revoked, a newer version of its record with no verifier, stays revoked when merged with a copy still holding
    /// the verifier, whichever copy revoked it: a computer still on 1.0.0 verifies against the merged record (SECURITY law 14).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATokensRevocation_SurvivesAMergeWithACopyStillHoldingTheVerifier(bool revokedHere)
    {
        const string id = "t7d2e";
        const string revokedNotes = """{"v":1,"scopes":["read:a/dev/*"],"expires":"2026-12-01T00:00:00Z","revoked":"2026-11-15T00:00:00Z"}""";
        var record = new EntryName(ReservedGroups.Tokens, id);
        SeedTokenRecord(id);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        if (revokedHere)
        {
            Assert.True(open.UpdateEntry(open.Find(record)! with { Password = string.Empty, Notes = revokedNotes }));
        }
        else
        {
            Update(open, "stripe", "mine");
            InFile(FilePath, database => Edit(database, id, _later, entry =>
            {
                SetPassword(entry, string.Empty);
                entry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, revokedNotes));
            }));
        }

        var report = Merge(open);

        using var merged = ClaimedVault.Open(FilePath, _password, _clock);
        var token = merged.Find(record)!;
        Assert.Equal((string.Empty, revokedNotes), (token.Password, token.Notes));
        Assert.Equal(revokedHere ? "stripe-0" : "mine", merged.Find(_stripe)!.Password);
        Assert.True(report.TookFromOpenCopy);
    }

    [Fact]
    public void AFileOfAnotherVault_IsNotMerged()
    {
        Seed("stripe");
        var other = Path.Combine(_directory, "other.kdbx");
        using (var vault = ClaimedVault.Create(other, _password, _clock))
        {
            vault.AddEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Password = "other" });
            vault.Save();
        }

        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        using var file = ClaimedVault.Open(other, _password, _clock);

        Assert.Equal(VaultMergeOutcome.AnotherVault, open.MergeInto(file, out var report));

        Assert.Null(report);
        Assert.Equal("other", file.Find(_stripe)!.Password);
        Assert.Equal(VaultSaveStatus.Saved, file.SaveState().Status);
    }

    [Fact]
    public void AFileHoldingTwoObjectsUnderOneUuid_IsNotMerged()
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        InFile(FilePath, database =>
        {
            var twin = Entry(database, "stripe").CloneDeep();
            twin.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "twin"));
            Group(database, _work).AddEntry(twin, true);
        });
        using var file = ClaimedVault.Open(FilePath, _password, _clock);

        Assert.Equal(VaultMergeOutcome.DuplicateUuids, open.MergeInto(file, out var report));

        Assert.Null(report);
        Assert.Equal(VaultSaveStatus.Saved, file.SaveState().Status);
    }

    /// <summary>The result is built inside the file's copy, and the open copy is only read.</summary>
    [Fact]
    public void TheOpenCopy_IsLeftAsItWas()
    {
        Seed("stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Update(open, "stripe", "mine");
        Purge(open, "github");
        var entries = open.ReadEntries(includeReserved: true);
        var history = Revisions(open.ReadHistory(_stripe)!);
        var tombstones = open.TombstoneCount;
        InFile(FilePath, database =>
        {
            Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs"));
            Edit(database, "github", _later, entry => SetPassword(entry, "theirs"));
        });

        Merge(open);

        Assert.Equal(entries, open.ReadEntries(includeReserved: true));
        Assert.Equal(history, Revisions(open.ReadHistory(_stripe)!));
        Assert.Equal(tombstones, open.TombstoneCount);
        Assert.Equal(VaultSaveStatus.Unsaved, open.SaveState().Status);
    }

    /// <summary>
    /// On the cases both merges share, with no tie, no deletion against a change the deleting copy never saw, no versions sharing a second
    /// and no change only the file made stamped earlier, KeePassLib's synchronize of the file with the open copy gives keypaste's result.
    /// </summary>
    [Fact]
    public void OnTheCasesTheyShare_TheMergeEqualsKeePassLibsSynchronize()
    {
        Seed(
            database =>
            {
                AddGroup(database, "home");
                Recycle(database, Entry(database, "scrap"));
            },
            "mine-only",
            "theirs-only",
            "both-mine-later",
            "both-theirs-later",
            "mine-moves",
            "theirs-moves",
            "mine-recycles",
            "mine-purges",
            "theirs-purges",
            "untouched",
            "scrap");
        var oracle = Path.Combine(_directory, "oracle.kdbx");

        using (var open = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Update(open, "mine-only", "mine");
            Update(open, "both-mine-later", "mine");
            Update(open, "both-theirs-later", "mine");
            Move(open, "mine-moves", "home");
            Assert.Equal(DeletionOutcome.Recycled, open.RemoveEntry(new EntryName(_work, "mine-recycles"), out _));
            Purge(open, "mine-purges");
            open.AddEntry(new VaultEntry { Title = "mine-adds", GroupPath = _work, Password = "mine" });
            InFile(FilePath, database =>
            {
                Edit(database, "theirs-only", _later, entry => SetPassword(entry, "theirs"));
                Edit(database, "both-mine-later", _seeded.AddHours(1), entry => SetPassword(entry, "theirs"));
                Edit(database, "both-theirs-later", _later, entry => SetPassword(entry, "theirs"));
                MoveTo(Entry(database, "theirs-moves"), Group(database, "home"), _later);
                Purge(database, "theirs-purges", _later);
                AddEntry(Group(database, "home"), "theirs-adds", _later);
            });
            File.Copy(FilePath, oracle);

            Merge(open);
            open.Save();
        }

        Synchronize(oracle, VaultPath);

        Assert.Equal(Snapshot(oracle), Snapshot(FilePath));
    }

    /// <summary>
    /// The merge stamps only what keeps its choices stable under time-based merges, so KeePassLib's synchronize of the result with either
    /// input changes nothing, ties and deletions against unseen changes included.
    /// </summary>
    [Fact]
    public void SynchronizingTheResultWithEitherInput_ChangesNothing()
    {
        Seed(
            database =>
            {
                AddGroup(database, "home");
                AddGroup(database, "away");
                Recycle(database, Entry(database, "restored"));
            },
            "tie",
            "both",
            "kept-here",
            "kept-there",
            "recycled-here",
            "restored",
            "moved-both");
        var theirs = Path.Combine(_directory, "theirs.kdbx");

        using (var open = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Update(open, "tie", "mine");
            var tie = _now;
            Assert.Equal(tie, open.ReadTimes(new EntryName(_work, "tie"))!.Modified.UtcDateTime);
            Update(open, "both", "mine");
            Update(open, "kept-here", "mine");
            Purge(open, "kept-there");
            Assert.Equal(DeletionOutcome.Recycled, open.RemoveEntry(new EntryName(_work, "recycled-here"), out _));
            Assert.Equal(RestoreOutcome.Restored, open.RestoreRecycled(open.ReadRecycled().Single(recycled => recycled.Title == "restored").Id));
            Move(open, "moved-both", "home");
            InFile(FilePath, database =>
            {
                Edit(database, "tie", tie, entry => SetPassword(entry, "theirs"));
                Edit(database, "both", _later, entry => SetPassword(entry, "theirs"));
                Purge(database, "kept-here", _later);
                Edit(database, "kept-there", _later, entry => SetPassword(entry, "theirs"));
                Edit(database, "recycled-here", _later, entry => SetPassword(entry, "theirs"));
                Purge(database, "restored", _later);
                MoveTo(Entry(database, "moved-both"), Group(database, "away"), _later);
            });
            File.Copy(FilePath, theirs);

            Merge(open);
            open.Save();
        }

        var result = Snapshot(FilePath);

        foreach (var input in new[] { VaultPath, theirs })
        {
            var synchronized = Path.Combine(_directory, "synchronized-" + Path.GetFileName(input));
            File.Copy(FilePath, synchronized);
            Synchronize(synchronized, input);
            Assert.Equal(result, Snapshot(synchronized));
        }
    }

    /// <summary>Writes the vault every test starts from, an item per title in <c>work</c> and everything stamped <see cref="_seeded"/>, and the other program's copy of it.</summary>
    /// <summary>Two devices each add a smart group: the merge keeps both, since smart groups merge one by one.</summary>
    /// <summary>
    /// Two copies of an entry, at one time and differing only in the kind they keep, keep one kind whichever copy merges into which: a kept
    /// kind over none, and of two the one the entry's tags, icon and fields give, else the ordinally first. Neither counts as a change.
    /// 1.0.0's <c>environment</c> against <c>project</c> is one kind, and the save keeps it as <c>project</c>.
    /// </summary>
    [Theory]
    [InlineData("card", null, "card")]
    [InlineData(null, "card", "card")]
    [InlineData("card", "login", "login")]
    [InlineData("login", "card", "login")]
    [InlineData("card", "wifi", "card")]
    [InlineData("wifi", "card", "card")]
    public void TwoCopiesDifferingOnlyInTheirKind_KeepOneKindByTheRule_AndNeitherChanges(string? mine, string? theirs, string kept)
    {
        Seed(database => SetKind(Entry(database, "stripe"), mine), "stripe");
        InFile(FilePath, database => SetKind(Entry(database, "stripe"), theirs));
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal(ItemKinds.TryParse(kept, out var kind) ? kind : ItemKind.None, merged.Find(_stripe)!.Kind);
        Assert.False(report.TookFromOpenCopy);
        Assert.Empty(report.Conflicts);
        Assert.Empty(report.Taken);
        Assert.Empty(merged.ReadHistory(_stripe)!);
        Assert.Equal(_seeded, merged.ReadTimes(_stripe)!.Modified.UtcDateTime);

        merged.Save();
        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal((kept, _seeded, 0u), (entry.CustomData.Get(ItemKinds.CustomDataKey), entry.LastModificationTime, entry.History.UCount));
        });
    }

    /// <summary>The kind this copy's save kept is no change to the entry, so the file it saved over, holding none, is no conflict.</summary>
    [Fact]
    public void AKindThisCopysSaveKept_IsNoConflictWithTheFileWithoutIt()
    {
        Seed(database => SetKind(Entry(database, "stripe"), null), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        open.Save();

        using var merged = MergeKeeping(open, out var report);

        Assert.Empty(report.Conflicts);
        Assert.False(report.TookFromOpenCopy);
        Assert.Empty(merged.ReadHistory(_stripe)!);
        Assert.Equal(_seeded, merged.ReadTimes(_stripe)!.Modified.UtcDateTime);
        Assert.Equal(ItemKind.Login, merged.Find(_stripe)!.Kind);
    }

    /// <summary>KeePassXC's recycle of an item without the kind this copy kept is still the file's whole, and the kind stays.</summary>
    [Fact]
    public void AnItemKeePassXcRecycledWithoutTheKindThisCopyKept_IsTheFilesWhole_AndKeepsTheKind()
    {
        Seed(database => Recycle(database, AddEntry(Group(database, _work), "binned", _seeded)), "stripe");
        InFile(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            SetKind(entry, null);
            MoveTo(entry, database.RootGroup.FindGroup(database.RecycleBinUuid, true)!, _later);
            entry.LastModificationTime = _later;
        });
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        using var merged = MergeKeeping(open, out var report);

        Assert.Empty(report.Conflicts);
        merged.Save();
        Read(FilePath, database =>
        {
            var entry = Entry(database, "stripe");
            Assert.Equal((database.RecycleBinUuid, "login", 0u), (entry.ParentGroup.Uuid, entry.CustomData.Get(ItemKinds.CustomDataKey), entry.History.UCount));
        });
    }

    /// <summary>
    /// A kind one copy changed joins the other copy's later edit of another field, as a field does, and a kind the later copy only kept
    /// for what the entry already was does not count as its change.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AKindOneCopyChanged_JoinsTheOtherCopysLaterEdit(bool thisCopyChangedTheKind)
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        if (thisCopyChangedTheKind)
        {
            Assert.True(open.SetKind(_stripe, ItemKind.ApiKey));
            InFile(FilePath, database => Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs")));
        }
        else
        {
            InFile(FilePath, database => Edit(database, "stripe", _seeded.AddHours(1), entry =>
            {
                SetKind(entry, "api_key");
                entry.IconId = PwIcon.MultiKeys;
            }));
            Update(open, "stripe", "mine");
        }

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal(ItemKind.ApiKey, merged.Find(_stripe)!.Kind);
        Assert.Equal(thisCopyChangedTheKind ? "theirs" : "mine", merged.Find(_stripe)!.Password);
        Assert.Equal(new EntryName(_work, "stripe"), Assert.Single(report.Combined));
        merged.Save();
        Read(FilePath, database => Assert.Equal(PwIcon.MultiKeys, Entry(database, "stripe").IconId));
    }

    /// <summary>
    /// Leaving an item out of Security's checks and hiding it from browsers, KDBX 4.1's <c>QualityCheck</c> and KeePassXC's
    /// <c>BrowserHideEntry</c>, join the other copy's later edit of another field, whichever copy changed them.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MarksOneCopyChanged_JoinTheOtherCopysLaterEdit(bool thisCopyChangedThem)
    {
        Seed("stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        if (thisCopyChangedThem)
        {
            Assert.True(open.SetLeftOutOfChecks(_stripe, leftOut: true));
            Assert.True(open.SetHiddenFromBrowsers(_stripe, hidden: true));
            InFile(FilePath, database => Edit(database, "stripe", _later, entry => SetPassword(entry, "theirs")));
        }
        else
        {
            InFile(FilePath, database => Edit(database, "stripe", _seeded.AddHours(1), entry =>
            {
                entry.QualityCheck = false;
                entry.CustomData.Set("BrowserHideEntry", "true");
            }));
            Update(open, "stripe", "mine");
        }

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal(new ItemExclusions(LeftOutOfChecks: true, HiddenFromBrowsers: true), merged.ReadExclusions(_stripe));
        Assert.Equal(thisCopyChangedThem ? "theirs" : "mine", merged.Find(_stripe)!.Password);
        Assert.Equal(new EntryName(_work, "stripe"), Assert.Single(report.Combined));
        merged.Save();
        Read(FilePath, database => Assert.False(Entry(database, "stripe").QualityCheck));
    }

    /// <summary>
    /// A record another device changed, before this copy's save marked it, keeps that change after a merge in either direction, and the
    /// marks once saved: the marks are no change, so marking first never outdates the other's change, and the merge reports no conflict.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARecordChangedOnOneDevice_KeepsItsChange_WhenTheOtherMarkedItFirst(bool thisCopyMarked)
    {
        const string record = "agent-rules-home";
        Seed(database =>
        {
            var root = new PwGroup(true, true, ".keypaste", PwIcon.Folder);
            var keys = new PwGroup(true, true, "keys", PwIcon.Folder);
            database.RootGroup.AddGroup(root, true);
            root.AddGroup(keys, true);
            var entry = new PwEntry(true, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, record));
            entry.Strings.Set("count", new ProtectedString(false, "1"));
            entry.CreationTime = entry.LastModificationTime = _seeded;
            keys.AddEntry(entry, true);
        }, "stripe");

        // The change is an hour before the marking save, as an earlier keypaste's save that synced late.
        Action<PwDatabase> change = database => Edit(database, record, _seeded.AddHours(1), entry => entry.Strings.Set("count", new ProtectedString(false, "2")));
        Action<PwDatabase> mark = database =>
        {
            var entry = Entry(database, record);
            entry.QualityCheck = false;
            entry.CustomData.Set("BrowserHideEntry", "true");
        };

        InFile(FilePath, thisCopyMarked ? change : mark);

        if (!thisCopyMarked)
        {
            InFile(VaultPath, change);
        }

        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        if (thisCopyMarked)
        {
            open.Save();
        }

        using var merged = MergeKeeping(open, out var report);
        merged.Save();

        Assert.Empty(report.Conflicts);
        Read(FilePath, database =>
        {
            var entry = Entry(database, record);
            Assert.Equal("2", entry.Strings.ReadSafe("count"));
            Assert.False(entry.QualityCheck);
            Assert.Equal("true", entry.CustomData.Get("BrowserHideEntry"));
            Assert.Equal("true", Group(database, ".keypaste").CustomData.Get("BrowserHideEntry"));
        });
        Assert.Equal(1, File.ReadAllBytes(FilePath)[8]);
    }

    /// <summary>Two copies of a record that differ only in the marks a save writes are one record: neither is kept in history.</summary>
    [Fact]
    public void TwoCopiesOfARecordDifferingOnlyInTheMarks_AreOneRecord()
    {
        const string record = "agent-rules-home";
        Seed(database =>
        {
            var root = new PwGroup(true, true, ".keypaste", PwIcon.Folder);
            var keys = new PwGroup(true, true, "keys", PwIcon.Folder);
            database.RootGroup.AddGroup(root, true);
            root.AddGroup(keys, true);
            var entry = new PwEntry(true, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, record));
            entry.CreationTime = entry.LastModificationTime = _seeded;
            keys.AddEntry(entry, true);
        }, "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        open.Save();

        using var merged = MergeKeeping(open, out var report);
        merged.Save();

        Assert.Empty(report.Conflicts);
        Read(FilePath, database =>
        {
            Assert.Equal(0u, Entry(database, record).History.UCount);
            Assert.Equal(_seeded, Entry(database, record).LastModificationTime);
        });
    }

    /// <summary>
    /// Offering an item to browsers again in KeePassXC holds against another copy's older edit made while it was hidden, though KeePassXC
    /// kept the version both share without its custom data, which then says nothing of the hide.
    /// </summary>
    [Fact]
    public void OfferingAgainInKeePassXc_HoldsAgainstAnOlderEditMadeWhileHidden()
    {
        Seed(database => Entry(database, "stripe").CustomData.Set("BrowserHideEntry", "true"), "stripe");
        InFile(VaultPath, database => Edit(database, "stripe", _later, entry =>
        {
            var kept = entry.History.GetAt(entry.History.UCount - 1).CustomData;
            foreach (var key in kept.Select(item => item.Key).ToList())
            {
                kept.Remove(key);
            }

            entry.CustomData.Remove("BrowserHideEntry");
        }));
        InFile(FilePath, database => Edit(database, "stripe", _seeded.AddHours(1), entry => SetPassword(entry, "theirs")));
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        using var merged = MergeKeeping(open, out _);

        Assert.False(merged.ReadExclusions(_stripe)!.HiddenFromBrowsers);
        Assert.Equal("theirs", merged.Find(_stripe)!.Password);
    }

    /// <summary>A kind changed in one copy wins over the kind the other copy's save only kept for what the entry was, whichever copy changed it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChangedKind_WinsOverAKindTheOtherCopyOnlyKept(bool thisCopyChangedTheKind)
    {
        Seed(database => SetKind(Entry(database, "stripe"), null), "stripe");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);

        if (thisCopyChangedTheKind)
        {
            Assert.True(open.SetKind(_stripe, ItemKind.ApiKey));
            InFile(FilePath, database => SetKind(Entry(database, "stripe"), "login"));
        }
        else
        {
            open.Save();
            InFile(FilePath, database => Edit(database, "stripe", _later, entry =>
            {
                SetKind(entry, "api_key");
                entry.IconId = PwIcon.MultiKeys;
            }));
        }

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal(ItemKind.ApiKey, merged.Find(_stripe)!.Kind);
        Assert.Empty(report.Conflicts);
    }

    /// <summary>The kind another copy's save kept is no change to an entry this copy deleted, so the deletion stands.</summary>
    [Fact]
    public void AKindTheFilesSaveKept_DoesNotBringBackAnEntryThisCopyDeleted()
    {
        Seed(database => SetKind(Entry(database, "stripe"), null), "stripe", "github");
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        Purge(open, "stripe");
        InFile(FilePath, database => SetKind(Entry(database, "stripe"), "login"));

        using var merged = MergeKeeping(open, out var report);

        Assert.Null(merged.Find(_stripe));
        Assert.Empty(report.Kept);
    }

    [Fact]
    public void SmartGroupsEachCopyAdded_AreBothKept()
    {
        Seed("stripe");
        var mine = SmartGroups.New("mine", [new(SmartRule.TagIs, "mine")]);
        var theirs = SmartGroups.New("theirs", [new(SmartRule.TagIs, "theirs")]);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        open.WriteSmartGroups([mine]);
        WriteSmartGroupsInFile(theirs);

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal(["theirs", "mine"], merged.ReadSmartGroups().Select(group => group.Name));
        Assert.Empty(report.ReplacedSmartGroups);
    }

    /// <summary>A smart group one copy deleted is gone unless the other changed it, which keeps the change.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASmartGroupOneCopyDeleted_IsGone_UnlessTheOtherEditedIt(bool fileEdits)
    {
        var shared = SmartGroups.New("work", [new(SmartRule.TagIs, "work")]);
        SeedWithSmartGroups(shared);
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        open.WriteSmartGroups([]);
        WriteSmartGroupsInFile(fileEdits ? [shared with { Name = "Work, renamed" }] : [shared, SmartGroups.New("other", [new(SmartRule.TagIs, "other")])]);

        using var merged = MergeKeeping(open, out _);

        Assert.Equal(fileEdits ? ["Work, renamed"] : ["other"], merged.ReadSmartGroups().Select(group => group.Name));
    }

    /// <summary>Both copies changed one smart group: the later change wins, and the report names the version that lost.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASmartGroupBothCopiesChanged_IsTheLatersAndTheReportNamesTheOther(bool mineIsLater)
    {
        var shared = SmartGroups.New("work", [new(SmartRule.TagIs, "work")]);
        SeedWithSmartGroups(shared);
        var earlier = new ManualClock();
        var later = new ManualClock(earlier.GetUtcNow().AddMinutes(1));
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        open.Clock = mineIsLater ? later : earlier;
        open.WriteSmartGroups([shared with { Name = "Mine" }]);
        WriteSmartGroupsInFile(mineIsLater ? earlier : later, shared with { Name = "Theirs" });

        using var merged = MergeKeeping(open, out var report);

        Assert.Equal([mineIsLater ? "Mine" : "Theirs"], merged.ReadSmartGroups().Select(group => group.Name));
        Assert.Equal([mineIsLater ? "Theirs" : "Mine"], report.ReplacedSmartGroups);
    }

    private void SeedWithSmartGroups(params SmartGroup[] groups)
    {
        Seed("stripe");

        using (var vault = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            vault.WriteSmartGroups(groups);
            vault.Save();
        }

        File.Copy(VaultPath, FilePath, overwrite: true);
    }

    /// <summary>Another device's keypaste saves these smart groups into the file.</summary>
    private void WriteSmartGroupsInFile(params SmartGroup[] groups) => WriteSmartGroupsInFile(_clock, groups);

    private void WriteSmartGroupsInFile(TimeProvider clock, params SmartGroup[] groups)
    {
        using var file = ClaimedVault.Open(FilePath, _password, _clock);
        file.Clock = clock;
        file.WriteSmartGroups(groups);
        file.Save();
    }

    private void Seed(params string[] titles) => Seed(_ => { }, titles);

    private void Seed(Action<PwDatabase> shape, params string[] titles)
    {
        using (var vault = ClaimedVault.Create(VaultPath, _password, _clock))
        {
            foreach (var title in titles)
            {
                vault.AddEntry(new VaultEntry { Title = title, GroupPath = _work, Username = "user", Password = Value(title, 0) });
            }

            vault.Save();
        }

        InFile(VaultPath, database =>
        {
            foreach (var group in database.RootGroup.GetGroups(true).Append(database.RootGroup))
            {
                group.CreationTime = group.LastModificationTime = group.LocationChanged = _seeded;
            }

            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.CreationTime = entry.LastModificationTime = entry.LocationChanged = _seeded;
            }

            shape(database);
        });

        File.Copy(VaultPath, FilePath);
    }

    /// <summary>Seeds stripe and a scoped token's record as 1.0.0 minted one, with a verifier and its scopes, in both copies.</summary>
    private void SeedTokenRecord(string id)
    {
        Seed("stripe");
        using (var vault = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            vault.AddEntry(new VaultEntry
            {
                GroupPath = ReservedGroups.Tokens,
                Title = id,
                Username = "ci",
                Password = new string('v', 43),
                Notes = """{"v":1,"scopes":["read:a/dev/*"],"expires":"2026-12-01T00:00:00Z"}""",
            });
            vault.Save();
        }

        File.Copy(VaultPath, FilePath, overwrite: true);
    }

    /// <summary>Merges the open copy into a fresh open of the file the other program saved, which the caller disposes; nothing is saved.</summary>
    private Vault MergeKeeping(Vault open, out VaultMergeReport report)
    {
        var file = ClaimedVault.Open(FilePath, _password, _clock);

        try
        {
            Assert.Equal(VaultMergeOutcome.Merged, open.MergeInto(file, out var merged));
            Assert.NotNull(merged);
            report = merged;
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Merges the open copy into the file the other program saved and saves the result there.</summary>
    private VaultMergeReport Merge(Vault open)
    {
        using var file = MergeKeeping(open, out var report);
        file.Save();
        return report;
    }

    private static void Update(Vault vault, string title, string password) =>
        Assert.True(vault.UpdateEntry(new VaultEntry { Title = title, GroupPath = _work, Username = "user", Password = password }));

    private static void Move(Vault vault, string title, string groupPath) =>
        Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(new EntryName(_work, title), groupPath, out _));

    private static void Purge(Vault vault, string title)
    {
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(_work, title), out var recycled));
        Assert.True(vault.PurgeRecycled(recycled));
    }

    /// <summary>Works on a closed vault's file as another KeePass program would, and saves it.</summary>
    private static void InFile(string path, Action<PwDatabase> work) => Open(path, database =>
    {
        work(database);
        database.Save(null);
    });

    private static void Read(string path, Action<PwDatabase> check) => Open(path, check);

    private static void Open(string path, Action<PwDatabase> use)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_password), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            use(database);
        }
        finally
        {
            database.Close();
        }
    }

    /// <summary>KeePass's synchronize of one closed file with another, saved into the first.</summary>
    private static void Synchronize(string target, string source) =>
        InFile(target, into => Read(source, from => into.MergeIn(from, PwMergeMethod.Synchronize)));

    /// <summary>An edit as KeePass saves one: the entry as it was into its history, then the change, stamped as given.</summary>
    private static void Edit(PwDatabase database, string title, DateTime at, Action<PwEntry> change)
    {
        var entry = Entry(database, title);
        entry.CreateBackup(database);
        change(entry);
        entry.LastModificationTime = at;
    }

    /// <summary>Gives an entry <paramref name="count"/> later versions, a second apart after the seeded one.</summary>
    private static void Revise(PwDatabase database, string title, int count)
    {
        var entry = Entry(database, title);

        for (var version = 1; version <= count; version++)
        {
            entry.CreateBackup(null);
            SetPassword(entry, Value(title, version));
            entry.LastModificationTime = _seeded.AddSeconds(version);
        }
    }

    /// <summary>Deletes an entry for good as KeePass does, leaving its tombstone.</summary>
    private static PwUuid Purge(PwDatabase database, string title, DateTime at)
    {
        var entry = Entry(database, title);
        entry.ParentGroup.Entries.Remove(entry);
        database.DeletedObjects.Add(new PwDeletedObject(entry.Uuid, at));
        return entry.Uuid;
    }

    /// <summary>Moves an entry into the vault's recycle bin as KeePass recycles one, making the bin when there is none.</summary>
    private static void Recycle(PwDatabase database, PwEntry entry)
    {
        var bin = database.RecycleBinUuid.IsZero ? null : database.RootGroup.FindGroup(database.RecycleBinUuid, true);

        if (bin is null)
        {
            bin = AddGroup(database, "Recycle Bin");
            database.RecycleBinUuid = bin.Uuid;
            database.RecycleBinChanged = _seeded;
        }

        var from = entry.ParentGroup;
        MoveTo(entry, bin, _seeded);
        entry.PreviousParentGroup = from.Uuid;
    }

    private static PwGroup AddGroup(PwDatabase database, string name)
    {
        PwGroup group = new(true, true, name, PwIcon.Folder) { CreationTime = _seeded, LastModificationTime = _seeded, LocationChanged = _seeded };
        database.RootGroup.AddGroup(group, true);
        return group;
    }

    private static PwEntry AddEntry(PwGroup group, string title, DateTime at)
    {
        PwEntry entry = new(true, true) { CreationTime = at, LastModificationTime = at, LocationChanged = at };
        entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title));
        entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, Value(title, 0)));
        group.AddEntry(entry, true);
        return entry;
    }

    private static void MoveTo(PwEntry entry, PwGroup group, DateTime at)
    {
        entry.ParentGroup.Entries.Remove(entry);
        group.AddEntry(entry, true);
        entry.LocationChanged = at;
    }

    private static PwEntry Entry(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(entry => Title(entry) == title);

    private static PwGroup Group(PwDatabase database, string name) =>
        database.RootGroup.GetGroups(true).Single(group => group.Name == name);

    /// <summary>Keeps a kind in an entry, or none for null, as a save keeps one: its custom data alone.</summary>
    private static void SetKind(PwEntry entry, string? kind)
    {
        if (kind is null)
        {
            entry.CustomData.Remove(ItemKinds.CustomDataKey);
        }
        else
        {
            entry.CustomData.Set(ItemKinds.CustomDataKey, kind);
        }
    }

    private static void SetPassword(PwEntry entry, string password) => entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, password));

    private static string Title(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.TitleField);

    private static string Password(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.PasswordField);

    private static List<string> HistoryPasswords(PwEntry entry) => [.. entry.History.Select(Password)];

    private static List<(DateTime, VaultEntry)> Revisions(IReadOnlyList<EntryRevision> revisions) =>
        [.. revisions.Select(revision => (revision.ModifiedUtc, revision.Fields))];

    private static string Value(string title, int version) => $"{title}-{version}";

    private static DateTime Whole(DateTime time) => new(time.Ticks - (time.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

    private static long Second(DateTime time) => time.Ticks / TimeSpan.TicksPerSecond;

    /// <summary>What two merges are compared by: each group's and entry's place, each entry's current values and time and its history, the tombstones and the bin.</summary>
    private static List<string> Snapshot(string path)
    {
        List<string> lines = [];

        Read(path, database =>
        {
            foreach (var group in database.RootGroup.GetGroups(true))
            {
                lines.Add($"group {group.Uuid.ToHexString()} in {group.ParentGroup.Uuid.ToHexString()} {group.Name}");
            }

            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                var history = string.Join(",", entry.History.Select(version => $"{Second(version.LastModificationTime)}:{Password(version)}").Order(StringComparer.Ordinal));
                lines.Add(
                    $"entry {entry.Uuid.ToHexString()} in {entry.ParentGroup.Uuid.ToHexString()} at {Second(entry.LocationChanged)} from {entry.PreviousParentGroup.ToHexString()}: "
                    + $"{Title(entry)} {entry.Strings.ReadSafe(PwDefs.UserNameField)} {Password(entry)} {Second(entry.LastModificationTime)} [{history}]");
            }

            foreach (var tombstone in database.DeletedObjects)
            {
                lines.Add($"deleted {tombstone.Uuid.ToHexString()}");
            }

            lines.Add($"bin {database.RecycleBinUuid.ToHexString()}");
        });

        lines.Sort(StringComparer.Ordinal);
        return lines;
    }
}
