using System.Text;
using KeePassLib;
using KeePassLib.Cryptography.Cipher;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Keypaste.Core.Recommendations;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Reading and restoring entry history.
/// </summary>
/// <remarks>
/// Retaining a replaced value is the promise. These tests make the value itself, its age and its
/// order assertable, and stop a restore from being an edit that loses the thing it replaced.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultHistoryTests : IDisposable
{
    internal const string MasterPassword = "correct horse battery staple";

    private static readonly EntryName _production = new("servers", "production");
    private static readonly DateTime _written = new(2026, 7, 26, 14, 3, 11, DateTimeKind.Utc);

    private readonly string _directory;

    public VaultHistoryTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-history-tests-").FullName;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// The whole of what a read promises: every revision, newest first, each carrying the values it
    /// held and when it held them, and the same answer before and after the file has been through
    /// KDBX.
    /// </summary>
    [Fact]
    public void ReadHistory_AfterThreeUpdates_ReturnsEveryRevisionNewestFirst()
    {
        var path = Seed(out var beforeSaving);

        using var vault = ClaimedVault.Open(path, MasterPassword);
        var revisions = vault.ReadHistory(_production);

        Assert.NotNull(revisions);
        Assert.Equal([0, 1, 2], revisions.Select(revision => revision.Index));
        Assert.Equal(["v2", "v1", "v0"], revisions.Select(revision => revision.Fields.Password));
        Assert.Equal(["u2", "u1", "u0"], revisions.Select(revision => revision.Fields.Username));

        Assert.All(revisions, revision =>
        {
            Assert.Equal(DateTimeKind.Utc, revision.ModifiedUtc.Kind);
            Assert.Equal("servers", revision.Fields.GroupPath, StringComparer.Ordinal);
            Assert.Equal("production", revision.Fields.Title, StringComparer.Ordinal);
        });

        // Each edit a second after the version it kept, from the clock the seed wrote with.
        Assert.Equal([_written.AddSeconds(2), _written.AddSeconds(1), _written], revisions.Select(revision => revision.ModifiedUtc));

        // The file is what collapses the times onto whole seconds, so the values and their order
        // are what can be compared across it, and a re-sort on the read path would show up here.
        Assert.Equal(beforeSaving.Select(revision => revision.Fields), revisions.Select(revision => revision.Fields));
    }

    /// <summary>
    /// KDBX4 writes a timestamp to the second, so revisions another application wrote a microsecond
    /// apart, as keypaste itself once did, come back from the file with one time between them. Order
    /// is then the file's, newest last, and a stable sort left to itself returns exactly the wrong end
    /// first.
    /// </summary>
    [Fact]
    public void ReadHistory_OfRevisionsSharingASecond_StillOrdersNewestFirst()
    {
        var path = NewVaultPath();
        WriteInOneSecond(path, _written);

        using var vault = ClaimedVault.Open(path, MasterPassword);
        var revisions = vault.ReadHistory(_production);

        Assert.NotNull(revisions);
        Assert.Single(revisions.Select(revision => revision.ModifiedUtc).Distinct());
        Assert.Equal([0, 1, 2], revisions.Select(revision => revision.Index));
        Assert.Equal(["v2", "v1", "v0"], revisions.Select(revision => revision.Fields.Password));
    }

    /// <summary>
    /// Position in the file is the order, as KeePass and KeePassXC list it, not the timestamp: an edit
    /// from a device whose clock was behind stamps its revision earlier than the one before it, and is
    /// still the newest. A restore by index puts back the revision the read showed there.
    /// </summary>
    [Fact]
    public void ReadHistory_AfterAnEditFromADeviceWhoseClockWasBehind_OrdersByPositionNotTime()
    {
        var path = NewVaultPath();
        var now = _written;
        WriteRevisions(path, [now.AddHours(-2), now, now.AddHours(-1), now.AddMinutes(-59)]);

        using var vault = ClaimedVault.Open(path, MasterPassword);
        var revisions = vault.ReadHistory(_production);

        Assert.NotNull(revisions);
        Assert.Equal(["v2", "v1", "v0"], revisions.Select(revision => revision.Fields.Password));
        Assert.Equal([now.AddHours(-1), now, now.AddHours(-2)], revisions.Select(revision => revision.ModifiedUtc));

        Assert.True(vault.RestoreRevision(_production, 0));
        Assert.Equal("v2", vault.Find(_production)?.Password, StringComparer.Ordinal);
    }

    /// <summary>An edit past the vault's history limit drops the earliest written revision, not the earliest stamped.</summary>
    [Fact]
    public void AnEditPastTheHistoryLimit_DropsTheEarliestWrittenRevision_NotTheEarliestStamped()
    {
        var path = NewVaultPath();
        var now = _written;
        WriteRevisions(path, [now.AddHours(-1), now.AddHours(-3), now.AddHours(-2), now], historyMaxItems: 3);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            Assert.True(vault.UpdateEntry(new VaultEntry { Title = "production", Password = "v4", GroupPath = "servers" }));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal(["v3", "v2", "v1"], reopened.ReadHistory(_production)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>
    /// KeePassXC's merge keeps one version of an entry per second, so a version that shares its
    /// second with another is lost at the next merge. Edits a microsecond apart are what an
    /// unsaved session or two quick saves produce, and each still reaches the file in its own second.
    /// </summary>
    [Fact]
    public void EditsInOneSecond_EachReachTheFileInASecondOfTheirOwn()
    {
        var path = Seed(out _);

        using var vault = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(["v3", "v2", "v1", "v0"], Versions(vault).Select(version => version.Password));
        Assert.True(EachInASecondOfItsOwn(vault));
    }

    /// <summary>
    /// Every edit is later than the version it replaces even when that version's time is ahead of this
    /// machine's clock, as a merge from a device whose clock runs fast leaves it; otherwise the next
    /// merge takes the older version as the newer. The check sees the shared second before the edit.
    /// </summary>
    [Theory]
    [InlineData(nameof(Vault.UpdateEntry))]
    [InlineData(nameof(Vault.SetFields))]
    [InlineData(nameof(Vault.RemoveField))]
    [InlineData(nameof(Vault.MoveNoteKeys))]
    [InlineData(nameof(Vault.AddTag))]
    [InlineData(nameof(Vault.RemoveTags))]
    [InlineData(nameof(Vault.RenameEntry))]
    [InlineData(nameof(Vault.RestoreRevision))]
    [InlineData(nameof(Vault.AddAttachment))]
    [InlineData(nameof(Vault.ReplaceAttachment))]
    [InlineData(nameof(Vault.RemoveAttachment))]
    public void AnEditOfAVersionStampedAhead_IsStampedAfterIt(string edit)
    {
        var path = NewVaultPath();
        var ahead = _written.AddHours(1);
        WriteInOneSecond(path, ahead);
        EntryName edited;

        using (var vault = ClaimedVault.Open(path, MasterPassword, new ManualClock(_written)))
        {
            Assert.False(EachInASecondOfItsOwn(vault));

            edited = Edit(vault, edit);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        var versions = Versions(reopened, edited);

        Assert.Equal(WholeSecond(ahead).AddSeconds(1), versions[0].ModifiedUtc);
        Assert.All(versions.Skip(1), version => Assert.Equal(WholeSecond(ahead), version.ModifiedUtc));
    }

    /// <summary>
    /// The restore itself: the oldest value becomes current, what it displaced becomes the newest
    /// history item rather than being lost, and the entry is the same entry throughout.
    /// </summary>
    [Fact]
    public void RestoreRevision_PutsTheOldestRevisionBack_AndKeepsTheUuid()
    {
        var path = Seed(out _);
        string? uuid;

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            uuid = vault.EntryUuid(_production);
            Assert.NotNull(uuid);

            Assert.True(vault.RestoreRevision(_production, 2));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        var current = reopened.Find(_production);

        Assert.Equal("v0", current?.Password, StringComparer.Ordinal);
        Assert.Equal("u0", current?.Username, StringComparer.Ordinal);
        Assert.Equal(uuid, reopened.EntryUuid(_production), StringComparer.Ordinal);

        var revisions = reopened.ReadHistory(_production);
        Assert.NotNull(revisions);
        Assert.Equal(["v3", "v2", "v1", "v0"], revisions.Select(revision => revision.Fields.Password));
    }

    /// <summary>
    /// A restore records when it happened. <c>RestoreFromBackup</c> assigns the old
    /// revision's timestamps back, which would leave the entry older than the value it replaced —
    /// so a merge would revert it and eviction, which drops the oldest, would take it first. The
    /// next edit is where that time becomes visible: it backs the restored value up carrying it,
    /// and an untouched restore puts that item at the far end of the history instead of the near
    /// one.
    /// </summary>
    [Fact]
    public void RestoreRevision_StampsTheEntryWithTheMomentOfTheRestore()
    {
        using var vault = ClaimedVault.Open(Seed(out _), MasterPassword);

        Assert.True(vault.RestoreRevision(_production, 2));
        vault.UpdateEntry(new VaultEntry { Title = "production", Password = "v4", GroupPath = "servers" });

        var revisions = vault.ReadHistory(_production);

        Assert.NotNull(revisions);
        Assert.Equal("v0", revisions[0].Fields.Password, StringComparer.Ordinal);
        Assert.True(revisions[0].ModifiedUtc > revisions[1].ModifiedUtc);
    }

    /// <summary>
    /// A restore is a change to the open vault and nothing more until it is saved, exactly as an
    /// edit is. Another reader of the same path still sees what is on disk.
    /// </summary>
    [Fact]
    public void RestoreRevision_LeavesTheFileAloneUntilSave()
    {
        var path = Seed(out _);
        var bytes = File.ReadAllBytes(path);

        using var vault = ClaimedVault.Open(path, MasterPassword);
        Assert.True(vault.RestoreRevision(_production, 2));
        Assert.Equal("v0", vault.Find(_production)?.Password, StringComparer.Ordinal);

        Assert.Equal(bytes, File.ReadAllBytes(path));

        using var other = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal("v3", other.Find(_production)?.Password, StringComparer.Ordinal);
        Assert.Equal(3, other.ReadHistory(_production)?.Count);
    }

    /// <summary>Whether the next edit is kept is answered as that edit then goes, by the vault's count and by its size, and asking leaves the item as it was.</summary>
    [Theory]
    [InlineData(10, 0, true)]
    [InlineData(0, 0, false)]
    [InlineData(10, 7_000_000, false)]
    public void Whether_the_next_edit_is_kept_is_known_before_it(int historyMaxItems, int attached, bool kept)
    {
        var path = NewVaultPath();
        WriteRevisions(path, [_written], historyMaxItems);
        using var vault = ClaimedVault.Open(path, MasterPassword);

        foreach (var part in Enumerable.Range(0, attached == 0 ? 0 : 2))
        {
            var bytes = new byte[attached / 2];
            new Random(part).NextBytes(bytes);
            using var content = new MemoryStream(bytes);
            Assert.True(vault.AddAttachment(_production, $"{part}.bin", content, out _));
        }

        var before = vault.ReadHistory(_production)!.Count;

        Assert.Equal(kept, vault.KeepsNextRevision(_production));
        Assert.Equal(before, vault.ReadHistory(_production)!.Count);

        Assert.True(vault.SetFields(_production, [new FieldWrite("Region", "eu")]));
        Assert.Equal(kept ? before + 1 : 0, vault.ReadHistory(_production)!.Count);
        Assert.False(vault.KeepsNextRevision(new EntryName("servers", "gone")));
    }

    /// <summary>
    /// A restore costs a history item like any other edit, so at the cap it evicts one — and the one
    /// it evicts is the revision being restored, because that is the oldest. Surprising in a list,
    /// which is why anything built on restore should be written against this test rather than against an assumption.
    /// </summary>
    [Fact]
    public void RestoreRevision_KeepsTheHistoryWithinHistoryMaxItems()
    {
        var path = NewVaultPath();

        // One session throughout: in-memory times differ by ticks, so "the oldest" is unambiguous to
        // the eviction rule, which a reopened file's one-second resolution would not be.
        using (var vault = ClaimedVault.Create(path, MasterPassword))
        {
            vault.AddEntry(new VaultEntry { Title = "production", Password = "v0", GroupPath = "servers" });

            for (var revision = 1; revision <= 12; revision++)
            {
                vault.UpdateEntry(new VaultEntry
                {
                    Title = "production",
                    Password = $"v{revision}",
                    GroupPath = "servers",
                });
            }

            Assert.Equal(10, vault.ReadHistory(_production)?.Count);

            Assert.True(vault.RestoreRevision(_production, 9));
            var revisions = vault.ReadHistory(_production);

            Assert.NotNull(revisions);
            Assert.Equal(10, revisions.Count);
            Assert.Equal("v2", vault.Find(_production)?.Password, StringComparer.Ordinal);
            Assert.Equal("v12", revisions[0].Fields.Password, StringComparer.Ordinal);
            Assert.DoesNotContain("v2", revisions.Select(revision => revision.Fields.Password));

            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal(10, reopened.ReadHistory(_production)?.Count);
    }

    /// <summary>
    /// An index the read never handed out is a caller's mistake, and a mistake must not cost the
    /// entry a history item on the way to being reported.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void RestoreRevision_WithAnIndexOutsideTheHistory_IsRefusedAndWritesNothing(int index)
    {
        AssertWritesNothing(Seed(out _), vault =>
            Assert.Throws<ArgumentOutOfRangeException>(() => vault.RestoreRevision(_production, index)));
    }

    /// <summary>An entry nobody has changed yet has no revision 0 either.</summary>
    [Fact]
    public void RestoreRevision_OnAnEntryWithNoHistory_IsRefused()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "production", Password = "v0", GroupPath = "servers" });

        Assert.Throws<ArgumentOutOfRangeException>(() => vault.RestoreRevision(_production, 0));
        Assert.Equal("v0", vault.Find(_production)?.Password, StringComparer.Ordinal);
    }

    /// <summary>
    /// A name can be stale — the entry was removed in KeePassXC while this vault was open — so
    /// naming nothing is an answer rather than an error, as it is for removing and updating.
    /// </summary>
    [Fact]
    public void RestoreRevision_OnAnEntryTheVaultDoesNotHave_IsRefusedAndWritesNothing()
    {
        var absent = new EntryName("servers", "absent");

        AssertWritesNothing(Seed(out _), vault =>
        {
            Assert.False(vault.RestoreRevision(absent, 0));
            Assert.Null(vault.ReadHistory(absent));
        });
    }

    /// <summary>
    /// Two entries in one group can share a title, and KeePassXC will make them. Neither reading
    /// history nor restoring it may guess which was meant (SECURITY.md law 7).
    /// </summary>
    [Fact]
    public void ReadHistoryAndRestoreRevision_RefuseANameTwoEntriesAnswerTo()
    {
        var path = NewVaultPath();
        var token = new EntryName("env/dev", "TOKEN");

        using (var vault = ClaimedVault.Create(path, MasterPassword))
        {
            vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "first", GroupPath = "env/dev" });
            vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "second", GroupPath = "env/dev" });
            vault.Save();
        }

        var bytes = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            Assert.Throws<VaultException>(() => vault.ReadHistory(token));
            Assert.Throws<VaultException>(() => vault.RestoreRevision(token, 0));
            Assert.Equal(bytes, File.ReadAllBytes(path));

            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal(["first", "second"], reopened.ReadEntries().Select(entry => entry.Password));
    }

    /// <summary>
    /// The one claim that ties the two operations together: the revision a read showed at an index
    /// is the revision a restore of that index puts back. It fails on any divergence between the
    /// order the read reports and the order the restore addresses, whatever caused it.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RestoreRevision_PutsBackTheRevisionTheReadShowedAtThatIndex(int index)
    {
        using var vault = ClaimedVault.Open(Seed(out _), MasterPassword);
        var shown = vault.ReadHistory(_production)?[index].Fields;

        Assert.NotNull(shown);
        Assert.True(vault.RestoreRevision(_production, index));
        Assert.Equal(shown, vault.Find(_production));
    }

    /// <summary>
    /// "Nothing has changed yet" and "there is no such entry" are different answers, and a screen
    /// that collapses them tells somebody their history is empty when their entry is gone.
    /// </summary>
    [Fact]
    public void ReadHistory_OnAnEntryWithNoHistory_IsEmptyRatherThanMissing()
    {
        using var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "production", Password = "v0", GroupPath = "servers" });

        Assert.Empty(vault.ReadHistory(_production)!);
        Assert.Null(vault.ReadHistory(new EntryName("servers", "absent")));
    }

    /// <summary>
    /// A saved vault whose entry has been through three updates, and the revisions as the writing
    /// session saw them, so a caller can compare those with what survives the file.
    /// </summary>
    /// <summary>
    /// A revision is values, never identity. History items carry the title the entry had when the
    /// revision was taken, and <c>RestoreFromBackup</c> assigns every string back — so without a
    /// guard, restoring an old revision would silently undo a rename nobody asked about, and could
    /// move the entry onto a name something else already answers to.
    /// </summary>
    [Fact]
    public void RestoringARevisionTakenBeforeARename_LeavesTheEntryAtItsCurrentName()
    {
        var path = Seed(out _);
        var renamed = new EntryName("servers", "prod");

        using var vault = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(OrganizeOutcome.Renamed, vault.RenameEntry(_production, "prod", out _));
        Assert.True(vault.RestoreRevision(renamed, 0));

        Assert.Null(vault.Find(_production));

        var entry = vault.Find(renamed);
        Assert.NotNull(entry);
        Assert.Equal("v2", entry!.Password, StringComparer.Ordinal);
        Assert.Equal("u2", entry.Username, StringComparer.Ordinal);
    }

    /// <summary>
    /// The value the restore replaced is still kept, so a restore after a rename can itself be
    /// undone — and the entry has still not moved.
    /// </summary>
    [Fact]
    public void ARestoreAfterARename_KeepsWhatItReplaced_AndStillDoesNotMoveTheEntry()
    {
        var path = Seed(out _);
        var renamed = new EntryName("servers", "prod");

        using var vault = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(OrganizeOutcome.Renamed, vault.RenameEntry(_production, "prod", out _));
        Assert.True(vault.RestoreRevision(renamed, 0));

        Assert.Equal("v3", vault.ReadHistory(renamed)![0].Fields.Password, StringComparer.Ordinal);

        Assert.True(vault.RestoreRevision(renamed, 0));
        Assert.Equal("v3", vault.Find(renamed)!.Password, StringComparer.Ordinal);
        Assert.Equal("prod", vault.Find(renamed)!.Title, StringComparer.Ordinal);
    }

    /// <summary>
    /// Reading is unchanged by all of this. <see cref="EntryRevision"/> says a revision carries the
    /// title it held, which is why its path can address nothing; the guard is on the restore, which
    /// writes, and not on the read, which does not.
    /// </summary>
    [Fact]
    public void AfterARename_ARevisionStillReportsTheTitleItHeld()
    {
        var path = Seed(out _);
        var renamed = new EntryName("servers", "prod");

        using var vault = ClaimedVault.Open(path, MasterPassword);

        Assert.Equal(OrganizeOutcome.Renamed, vault.RenameEntry(_production, "prod", out _));

        var revisions = vault.ReadHistory(renamed)!;
        Assert.All(revisions, revision => Assert.Equal("production", revision.Fields.Title, StringComparer.Ordinal));
        Assert.All(revisions, revision => Assert.Equal("servers", revision.Fields.GroupPath, StringComparer.Ordinal));
    }

    /// <summary>
    /// A revision names the tags and custom fields it held, with each field's protection, so History can
    /// say what an edit changed besides the password; a field's value is read only by revealing it.
    /// </summary>
    [Fact]
    public void ARevision_NamesItsTagsAndCustomFieldsWithTheirProtection_AcrossAReopen()
    {
        var path = Seed(out _);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            Assert.True(vault.SetFields(_production, [new FieldWrite("API_KEY", "key-value"), new FieldWrite("Region", "eu", Protect: false)]));
            Assert.True(vault.AddTag(_production, "env:billing:prod"));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_production, new ItemEdit { Fields = [new FieldEdit("API_KEY", "STRIPE_KEY")] }).Outcome);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        var revisions = reopened.ReadHistory(_production)!;

        // Newest first: before the rename, before the tag, before the fields.
        Assert.Equal([new EntryField("API_KEY", true, false), new EntryField("Region", false, false)], revisions[0].CustomFields);
        Assert.Equal(["env:billing:prod"], revisions[0].Tags);

        Assert.Equal(revisions[0].CustomFields, revisions[1].CustomFields);
        Assert.Empty(revisions[1].Tags);

        Assert.Empty(revisions[2].CustomFields);
        Assert.Empty(revisions[2].Tags);
    }

    private string Seed(out IReadOnlyList<EntryRevision> beforeSaving)
    {
        var path = NewVaultPath();
        using var vault = ClaimedVault.Create(path, MasterPassword, new ManualClock(_written));

        vault.AddEntry(new VaultEntry
        {
            Title = "production",
            Username = "u0",
            Password = "v0",
            GroupPath = "servers",
        });

        for (var revision = 1; revision <= 3; revision++)
        {
            vault.UpdateEntry(new VaultEntry
            {
                Title = "production",
                Username = $"u{revision}",
                Password = $"v{revision}",
                GroupPath = "servers",
            });
        }

        vault.Save();
        beforeSaving = vault.ReadHistory(_production)!;
        return path;
    }

    /// <summary>
    /// Runs a refused operation and checks it left nothing behind: not the file's bytes, not the
    /// open vault's own answers, and not what a save of that vault would then put on disk. The last
    /// is the one that catches a mutation the read path smooths over.
    /// </summary>
    private static void AssertWritesNothing(string path, Action<Vault> refused)
    {
        var bytes = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            refused(vault);

            Assert.Equal(bytes, File.ReadAllBytes(path));
            AssertUntouched(vault);

            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        AssertUntouched(reopened);
    }

    private static void AssertUntouched(Vault vault)
    {
        Assert.Equal("v3", vault.Find(_production)?.Password, StringComparer.Ordinal);
        Assert.Equal(
            ["v2", "v1", "v0"],
            vault.ReadHistory(_production)!.Select(revision => revision.Fields.Password));
    }

    /// <summary>Applies one edit to the entry <see cref="WriteInOneSecond"/> writes, and names the entry after it.</summary>
    private static EntryName Edit(Vault vault, string edit)
    {
        EntryName? renamed = null;
        using var check = new NoteKeyCheck();
        using var content = new MemoryStream([4, 5, 6]);

        bool applied = edit switch
        {
            nameof(Vault.UpdateEntry) => vault.UpdateEntry(new VaultEntry { Title = "production", Password = "v4", GroupPath = "servers" }),
            nameof(Vault.SetFields) => vault.SetFields(_production, [new FieldWrite("TOKEN", "t4")]),
            nameof(Vault.RemoveField) => vault.RemoveField(_production, "TOKEN"),
            nameof(Vault.MoveNoteKeys) => vault.MoveNoteKeys(check, check.Scan(vault)).Moved,
            nameof(Vault.AddTag) => vault.AddTag(_production, "added"),
            nameof(Vault.RemoveTags) => vault.RemoveTags(_production, ["kept"]),
            nameof(Vault.RenameEntry) => vault.RenameEntry(_production, "staging", out renamed) == OrganizeOutcome.Renamed,
            nameof(Vault.RestoreRevision) => vault.RestoreRevision(_production, 0),
            nameof(Vault.AddAttachment) => vault.AddAttachment(_production, "added.bin", content, out _),
            nameof(Vault.ReplaceAttachment) => vault.ReplaceAttachment(_production, "kept.bin", content, out _),
            nameof(Vault.RemoveAttachment) => vault.RemoveAttachment(_production, "kept.bin", out _),
            _ => throw new ArgumentOutOfRangeException(nameof(edit), edit, null),
        };

        Assert.True(applied, edit);
        return renamed ?? _production;
    }

    /// <summary>The entry and then its revisions, newest first, with the password and time of each.</summary>
    private static List<Stamped> Versions(Vault vault, EntryName? name = null)
    {
        name ??= _production;
        List<Stamped> versions = [new(vault.Find(name)!.Password, vault.ReadTimes(name)!.Modified.UtcDateTime)];
        versions.AddRange(vault.ReadHistory(name)!.Select(revision => new Stamped(revision.Fields.Password, revision.ModifiedUtc)));
        return versions;
    }

    private static bool EachInASecondOfItsOwn(Vault vault)
    {
        var seconds = Versions(vault).Select(version => WholeSecond(version.ModifiedUtc)).ToList();
        return seconds.Zip(seconds.Skip(1)).All(pair => pair.First > pair.Second);
    }

    private static DateTime WholeSecond(DateTime time)
    {
        return new DateTime(time.Ticks - (time.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    /// <summary>
    /// A vault the vendored library writes as another KeePass application would, whose entry holds
    /// v3 and the revisions v0 to v2, all in the second of <paramref name="at"/>, each with a field,
    /// a tag and a key in its notes for an edit to change.
    /// </summary>
    private static void WriteInOneSecond(string path, DateTime at, bool firstTokenIsPlain = false)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(MasterPassword), false));

        PwDatabase database = new();
        try
        {
            database.New(IOConnectionInfo.FromPath(path), key);
            database.DataCipherUuid = new ChaCha20Engine().CipherUuid;
            var kdf = new AesKdf();
            var parameters = kdf.GetDefaultParameters();
            parameters.SetUInt64(AesKdf.ParamRounds, 1000);
            database.KdfParameters = parameters;

            PwGroup servers = new(true, true, "servers", PwIcon.Folder);
            database.RootGroup.AddGroup(servers, true);
            PwEntry entry = new(true, true);
            servers.AddEntry(entry, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "production"));
            entry.Strings.Set("TOKEN", new ProtectedString(!firstTokenIsPlain, "t0"));
            entry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "NOTE_KEY=n0"));
            entry.AddTag("kept");
            entry.Binaries.Set("kept.bin", new ProtectedBinary(false, [1, 2, 3]));

            for (var revision = 0; revision <= 3; revision++)
            {
                if (revision > 0)
                {
                    entry.CreateBackup(database);
                    entry.Strings.Set("TOKEN", new ProtectedString(true, "t0"));
                }

                entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, $"v{revision}"));
                entry.LastModificationTime = WholeSecond(at);
            }

            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }

    /// <summary>An undo takes a field back only from the revision its change kept, so once that is gone nothing is put in its place.</summary>
    [Fact]
    public void PutBackField_OnceTheRevisionIsGone_ChangesNothing()
    {
        var path = NewVaultPath();
        WriteRevisions(path, [_written], historyMaxItems: 1);
        using var vault = ClaimedVault.Open(path, MasterPassword);
        Assert.True(vault.SetFields(_production, [new FieldWrite("API key", "first"), new FieldWrite("Region", "eu")]));
        var found = vault.ReadFieldState(_production, "API key")!;
        Assert.True(vault.SetFields(_production, [new FieldWrite("API key", "second")]));
        var left = vault.ReadFieldState(_production, "API key")!;
        Assert.True(vault.SetFields(_production, [new FieldWrite("Region", "us")]));

        Assert.False(vault.PutBackField(_production, found, left));

        Assert.Equal(("second", "us"), (vault.ReadField(_production, "API key"), vault.ReadField(_production, "Region")));
        Assert.Single(vault.ReadHistory(_production)!);
    }

    /// <summary>A field whose protection or type another program changed since is no longer as the change left it, though its value is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PutBackField_OnceProtectionOrTypeChanged_ChangesNothing(bool protection)
    {
        var path = NewVaultPath();
        WriteRevisions(path, [_written]);
        using var vault = ClaimedVault.Open(path, MasterPassword);
        Assert.True(vault.SetFields(_production, [new FieldWrite("Region", "first", Protect: false, Type: FieldType.Secret)]));
        var found = vault.ReadFieldState(_production, "Region")!;
        Assert.True(vault.SetFields(_production, [new FieldWrite("Region", "second")]));
        var left = vault.ReadFieldState(_production, "Region")!;
        var change = protection ? new FieldEdit("Region", "Region", Protect: true) : new FieldEdit("Region", "Region", Type: FieldType.Note);
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_production, new ItemEdit { Fields = [change] }).Outcome);
        var theirs = Assert.Single(vault.Fields(_production)!);
        Assert.Equal((protection, protection ? FieldType.Secret : FieldType.Note), (theirs.IsProtected, theirs.Type!.Value));

        Assert.False(vault.PutBackField(_production, found, left));

        Assert.Equal("second", vault.ReadField(_production, "Region"));
        Assert.Equal(theirs, Assert.Single(vault.Fields(_production)!));
    }

    /// <summary>Versions of one second can hold the same value with and without protection, and the one the change kept is the newest.</summary>
    [Fact]
    public void PutBackField_WithAnOlderUnprotectedVersionOfTheSameSecond_StaysProtected()
    {
        var path = NewVaultPath();
        WriteInOneSecond(path, _written, firstTokenIsPlain: true);
        using var vault = ClaimedVault.Open(path, MasterPassword);
        var found = vault.ReadFieldState(_production, "TOKEN")!;
        Assert.True(vault.RemoveField(_production, "TOKEN"));
        var left = vault.ReadFieldState(_production, "TOKEN")!;

        Assert.True(vault.PutBackField(_production, found, left));

        Assert.Equal("t0", vault.ReadField(_production, "TOKEN"));
        Assert.True(Assert.Single(vault.Fields(_production)!).IsProtected);
    }

    /// <summary>A save gives an item another program wrote the kind it then looks like, so a deletion's undo has it told again from what the item holds.</summary>
    [Fact]
    public void PutBackField_AfterASaveKeptAKind_GivesTheItemItsOwnBack()
    {
        var path = NewVaultPath();
        WriteRevisions(path, [_written]);
        using var vault = ClaimedVault.Open(path, MasterPassword);
        Assert.True(vault.UpdateEntry(vault.Find(_production)! with { Password = string.Empty, Username = "root", Notes = "ask first" }));
        var kind = vault.Find(_production)!.Kind;
        var found = vault.ReadFieldState(_production, "UserName")!;
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_production, new ItemEdit { Username = string.Empty }).Outcome);
        var left = vault.ReadFieldState(_production, "UserName")!;
        vault.Save();
        Assert.NotEqual(kind, vault.Find(_production)!.Kind);

        Assert.True(vault.PutBackField(_production, found, left));
        vault.Save();

        Assert.Equal((kind, "root"), (vault.Find(_production)!.Kind, vault.Find(_production)!.Username));
    }

    /// <summary>KeePassXC keeps no custom data in the versions it writes, so one of them says nothing of the types the person chose, which stay the item's own.</summary>
    [Fact]
    public void RestoreRevision_KeepsTheChosenFieldTypes_OfAVersionKeptWithoutCustomData()
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, MasterPassword))
        {
            vault.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers", Password = "old" });
            Assert.True(vault.SetFields(_production, [new FieldWrite("Console", "https://console.example/", Protect: false, Type: FieldType.Secret), new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text)]));
            vault.Save();
        }

        ForeignEdit.Apply(path, MasterPassword, "production", DateTime.UtcNow.AddMinutes(1), entry =>
        {
            var kept = entry.History.GetAt(entry.History.UCount - 1);

            foreach (var key in kept.CustomData.Select(item => item.Key).ToList())
            {
                kept.CustomData.Remove(key);
            }

            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "new"));
        });

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal("new", reopened.Find(_production)!.Password);
        Assert.True(reopened.RestoreRevision(_production, 0));

        Assert.Equal("old", reopened.Find(_production)!.Password);
        Assert.Equal([("Console", FieldType.Secret), ("Region", FieldType.Text)], reopened.Fields(_production)!.Select(field => (field.Name, field.Type!.Value)));
    }

    /// <summary>
    /// A field marked Secret stays one through a restore, whether the version holds no custom data, some but no types, or the type the field
    /// had before, under its name then or now.
    /// </summary>
    [Theory]
    [InlineData(null, "Host")]
    [InlineData("keypaste.kind", "Host")]
    [InlineData("Plugin.Setting", "Host")]
    [InlineData("keypaste.fields", "Host")]
    [InlineData("keypaste.fields", "Server")]
    public void RestoreRevision_NeverShowsAFieldMarkedSecretSince(string? held, string name)
    {
        var path = NewVaultPath();

        using (var made = ClaimedVault.Create(path, MasterPassword))
        {
            made.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers", Password = "old" });
            Assert.True(made.SetFields(_production, [new FieldWrite("Host", "https://host.example/", Protect: false, Type: FieldType.Text)]));
            made.Save();
        }

        ForeignEdit.Apply(path, MasterPassword, "production", DateTime.UtcNow.AddMinutes(-1), entry =>
        {
            var kept = entry.History.GetAt(entry.History.UCount - 1);

            if (held != "keypaste.fields")
            {
                KeePassXcModel.Wipe(kept);
            }

            if (held is "keypaste.kind" or "Plugin.Setting")
            {
                kept.CustomData.Set(held, held == "keypaste.kind" ? "login" : "1");
            }

            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "new"));
        });

        using var vault = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_production, new ItemEdit { Fields = [new FieldEdit("Host", name, Protect: true, Type: FieldType.Secret)] }).Outcome);
        var old = vault.ReadHistory(_production)!.First(version => version.Fields.Password == "old").Index;

        Assert.True(vault.RestoreRevision(_production, old));

        var field = Assert.Single(vault.Fields(_production)!);
        Assert.Equal(("old", "Host", FieldType.Secret, true), (vault.Find(_production)!.Password, field.Name, field.Type, field.IsProtected));
    }

    /// <summary>A type given to another value since, or only guessed of it, says nothing of the version's value, whose own type comes back with it.</summary>
    [Theory]
    [InlineData(FieldType.Reference, "{REF:P@I:00112233445566778899AABBCCDDEEFF}", false)]
    [InlineData(FieldType.OneTimeCode, "JBSWY3DPEHPK3PXP", false)]
    [InlineData(FieldType.Note, "a note", false)]
    [InlineData(FieldType.Certificate, "a certificate", false)]
    [InlineData(FieldType.PrivateKey, "a key", false)]
    [InlineData(FieldType.Secret, "s3cret", true)]
    public void RestoreRevision_BringsBackTheVersionsType_WhereTheValueChangedWithTheType(FieldType since, string value, bool guessed)
    {
        using var vault = RetypedSince(FieldType.Text, "eu-west", since, value, guessed);

        Assert.True(vault.RestoreRevision(_production, 1));

        var field = Assert.Single(vault.Fields(_production)!);
        Assert.Equal(("eu-west", FieldType.Text, false, false), (vault.ReadField(_production, "Region"), field.Type, field.IsTypeGuessed, field.IsProtected));
    }

    /// <summary>A type that hides the very value the version holds stays, so what was once stored as a shown type doesn't come back readable.</summary>
    [Theory]
    [InlineData(FieldType.Text, FieldType.OneTimeCode, false)]
    [InlineData(FieldType.Text, FieldType.PrivateKey, false)]
    [InlineData(FieldType.Text, FieldType.Secret, true)]
    [InlineData(FieldType.Note, FieldType.Secret, false)]
    public void RestoreRevision_KeepsATypeThatHides_WhereTheValueIsTheSame(FieldType then, FieldType since, bool guessed)
    {
        using var vault = RetypedSince(then, "JBSWY3DPEHPK3PXP", since, "JBSWY3DPEHPK3PXP", guessed);

        Assert.True(vault.RestoreRevision(_production, 1));

        var field = Assert.Single(vault.Fields(_production)!);
        Assert.Equal(("JBSWY3DPEHPK3PXP", since, guessed, true), (vault.ReadField(_production, "Region"), field.Type, field.IsTypeGuessed, field.IsProtected));
    }

    /// <summary>An item whose field was typed and shown, then its password changed, then the field given another type and value; the first of these is the second newest version.</summary>
    private Vault RetypedSince(FieldType then, string value, FieldType since, string newValue, bool guessed)
    {
        var vault = ClaimedVault.Create(NewVaultPath(), MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers", Password = "old" });
        Assert.True(vault.SetFields(_production, [new FieldWrite("Region", value, Protect: false, Type: then)]));
        Assert.True(vault.UpdateEntry(_production, vault.Find(_production)! with { Password = "new" }));
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_production, new ItemEdit { Fields = [new FieldEdit("Region", "Region", newValue, Protect: true, Type: since, TypeGuessed: guessed)] }).Outcome);
        var now = Assert.Single(vault.Fields(_production)!);
        Assert.Equal((since, guessed, true), (now.Type, now.IsTypeGuessed, now.IsProtected));
        return vault;
    }

    /// <summary>A version kept without custom data says nothing of the item's settings, its kind among them, so they stay.</summary>
    [Fact]
    public void RestoreRevision_KeepsTheItemsSettings_OfAVersionKeptWithoutCustomData()
    {
        var path = NewVaultPath();

        using (var made = ClaimedVault.Create(path, MasterPassword))
        {
            made.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers", Password = "old" });
            Assert.True(made.SetHiddenFromBrowsers(_production, true));
            Assert.True(made.SetKind(_production, ItemKind.Server));
            made.Save();
        }

        ForeignEdit.Apply(path, MasterPassword, "production", DateTime.UtcNow.AddMinutes(1), entry =>
        {
            KeePassXcModel.Wipe(entry.History.GetAt(entry.History.UCount - 1));
            entry.CustomData.Set("Plugin.Setting", "1");
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "new"));
        });

        using (var vault = ClaimedVault.Open(path, MasterPassword))
        {
            Assert.True(vault.RestoreRevision(_production, 0));
            Assert.Equal(("old", ItemKind.Server, true), (vault.Find(_production)!.Password, vault.Find(_production)!.Kind, vault.ReadExclusions(_production)!.HiddenFromBrowsers));
            vault.Save();
        }

        Assert.Equal("1", ForeignEdit.Read(path, MasterPassword, database => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe("Title") == "production").CustomData.Get("Plugin.Setting")));
    }

    /// <summary>A version history has twice, whole and as KeePassXC keeps it, is found whole, though the other copy is the later in the list.</summary>
    [Fact]
    public void AReplacedVersion_IsFoundWhole_BeforeACopyKeptWithoutCustomData()
    {
        var path = NewVaultPath();
        ReplacedVersions replaced;

        using (var made = ClaimedVault.Create(path, MasterPassword))
        {
            made.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers", Password = "old" });
            Assert.True(made.SetHiddenFromBrowsers(_production, true));
            made.Save();
        }

        using (var before = ClaimedVault.Open(path, MasterPassword))
        {
            replaced = ReplacedVersions.Of(before, _production);
        }

        ForeignEdit.Apply(path, MasterPassword, "production", DateTime.UtcNow.AddMinutes(1), entry =>
        {
            var copy = entry.History.GetAt(entry.History.UCount - 1).CloneDeep();
            KeePassXcModel.Wipe(copy);
            entry.History.Add(copy);
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "new"));
        });

        using var vault = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal(1, replaced.RevisionIn(vault));
    }

    /// <summary>
    /// A vault another KeePass application wrote, whose entry holds one version per time given, in
    /// that order: the passwords v0 onwards, the last current and the others its history.
    /// </summary>
    private static void WriteRevisions(string path, IReadOnlyList<DateTime> times, int historyMaxItems = -1)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(MasterPassword), false));

        PwDatabase database = new();
        try
        {
            database.New(IOConnectionInfo.FromPath(path), key);
            var kdf = new AesKdf();
            var parameters = kdf.GetDefaultParameters();
            parameters.SetUInt64(AesKdf.ParamRounds, 1000);
            database.KdfParameters = parameters;
            database.HistoryMaxItems = historyMaxItems;

            PwGroup servers = new(true, true, "servers", PwIcon.Folder);
            database.RootGroup.AddGroup(servers, true);
            PwEntry entry = new(true, true);
            servers.AddEntry(entry, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "production"));

            for (var revision = 0; revision < times.Count; revision++)
            {
                if (revision > 0)
                {
                    entry.CreateBackup(database);
                }

                entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, $"v{revision}"));
                entry.LastModificationTime = times[revision];
            }

            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }

    private sealed record Stamped(string Password, DateTime ModifiedUtc);

    private string NewVaultPath()
    {
        return System.IO.Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
    }
}
