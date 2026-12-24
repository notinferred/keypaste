using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A note, an item's own or a custom one, is readable unless someone hid it, which the vault keeps with the item. Hiding is for the screen:
/// an agent, a share and an export get the same as before.
/// </summary>
[Trait("Level", "Integration")]
public sealed class HiddenNoteTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _mark = "keypaste.hidden-notes";
    private const string _custom = "Meeting notes";
    private const string _notes = "SENTINEL-OWN-NOTES-7a1c\nsecond line";
    private const string _value = "SENTINEL-CUSTOM-NOTE-93bd\nsecond line";

    private static readonly EntryName _item = new("work", "stripe");
    private static readonly string[] _ownNotes = [PwDefs.NotesField];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-hidden-notes-").FullName;
    private readonly ManualClock _clock = new();

    public HiddenNoteTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master, _clock);
        vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam", Password = "p", Notes = _notes });
        Assert.True(vault.SetFields(_item, [new FieldWrite(_custom, _value, Type: FieldType.Note), new FieldWrite("Code", "x", Type: FieldType.Secret)]));
        vault.Save();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string OtherPath => Path.Combine(_directory, "other.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ANoteOfEitherKind_StartsReadable_AndWritesNoMark()
    {
        using var vault = Open();

        Assert.Equal((false, false), Hidden(vault));
        Assert.True(FieldTypes.StartsHidden(vault.Fields(_item)!.Single(field => field.Name == "Code"), ItemKind.Login));
        Assert.True(Custom(vault).IsProtected);
        Assert.Null(MarkIn(VaultPath));
    }

    [Theory]
    [InlineData(PwDefs.NotesField)]
    [InlineData(_custom)]
    public void Hiding_IsKeptInTheVault_AsOneEdit_AndShowingRemovesTheMark(string note)
    {
        using (var vault = Open())
        {
            var versions = vault.ReadHistory(_item)!.Count;
            Assert.True(vault.SetNoteHidden(_item, note, hidden: true));
            Assert.False(vault.SetNoteHidden(_item, note, hidden: true));
            Assert.Equal(versions + 1, vault.ReadHistory(_item)!.Count);
            vault.Save();
        }

        using (var vault = Open())
        {
            Assert.Equal((note == PwDefs.NotesField, note == _custom), Hidden(vault));
            Assert.Equal((_notes, _value), (vault.Find(_item)!.Notes, vault.ReadField(_item, _custom)));
            Assert.True(Custom(vault).IsProtected);
            Assert.True(vault.SetNoteHidden(_item, note, hidden: false));
            Assert.Equal((false, false), Hidden(vault));
            vault.Save();
        }

        Assert.Null(MarkIn(VaultPath));
        Read(VaultPath, entry => Assert.True(entry.Strings.Get(_custom).IsProtected));
    }

    [Fact]
    public void AnItemOrNoteThatIsNotThere_IsNotHidden()
    {
        using var vault = Open();

        Assert.False(vault.SetNoteHidden(new EntryName("work", "gone"), PwDefs.NotesField, hidden: true));
        Assert.False(vault.SetNoteHidden(_item, "gone", hidden: true));
        Assert.Null(vault.NotesField(new EntryName("work", "gone")));
    }

    /// <summary>A mark this version can't read, as a later one may write, hides every note and is written back as it was, whatever this one saves.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"notes\":[\"Notes\"]}")]
    [InlineData("[\"Notes\",{\"until\":\"2030-01-01\"}]")]
    [InlineData("[1,null]")]
    [InlineData("""["\ud800"]""")]
    [InlineData("""["Meeting notes","\ud800"]""")]
    public void AMarkThisVersionCannotRead_HidesEveryNote_AndIsWrittenBackUnchanged(string mark)
    {
        InFile(VaultPath, entry => entry.CustomData.Set(_mark, mark));
        File.Copy(VaultPath, OtherPath);

        using (var vault = Open())
        {
            Assert.Equal((true, true), Hidden(vault));
            Assert.True(vault.NotesField(_item)!.IsHideKeptByNewer);
            Assert.False(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: false));
            Assert.False(vault.SetNoteHidden(_item, _custom, hidden: true));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Username = "alex", Fields = [new FieldEdit(_custom, "Renamed", Type: FieldType.Note)] }).Outcome);
            vault.Save();
        }

        Assert.Equal(mark, MarkIn(VaultPath));

        using (var vault = Open())
        {
            Assert.True(FieldTypes.StartsHidden(vault.Fields(_item)!.Single(field => field.Name == "Renamed"), ItemKind.Login));
            Assert.True(vault.RestoreRevision(_item, 0));
            vault.Save();
        }

        Assert.Equal(mark, MarkIn(VaultPath));

        using var here = Open();
        using var there = Open(OtherPath);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(there.SetFields(_item, [new FieldWrite("Code", "y")]));
        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out _));
        there.Save();
        Assert.Equal(mark, MarkIn(OtherPath));
    }

    [Fact]
    public void OnlyTheItemsOwnNotes_StartHidden_WhenAnotherAppProtectedThem()
    {
        ProtectOwnNotes(VaultPath);
        using var vault = Open();

        Assert.Equal((true, false), Hidden(vault));
        Assert.False(vault.NotesField(_item)!.IsMarkedHidden);
    }

    /// <summary>Opening and closing a vault that holds protected Notes writes nothing, byte for byte.</summary>
    [Fact]
    public void OpeningAndClosing_AVaultWithProtectedNotes_LeavesTheFileAsItWas()
    {
        ProtectOwnNotes(VaultPath);
        var before = File.ReadAllBytes(VaultPath);

        using (var vault = Open())
        {
            Assert.True(FieldTypes.StartsHidden(vault.NotesField(_item)!, ItemKind.Login));
            Assert.False(vault.SaveUses());
        }

        Assert.Equal(before, File.ReadAllBytes(VaultPath));
    }

    /// <summary>KeePassLib's writer drops the flag at any save, so the save marks the note in its place, and dates nothing.</summary>
    [Fact]
    public void ASaveMadeForAnotherReason_KeepsProtectedNotesHidden_AndDatesNothing()
    {
        ProtectOwnNotes(VaultPath);
        DateTime modified = default;
        uint versions = 0;
        Read(VaultPath, entry => (modified, versions) = (entry.LastModificationTime, entry.History.UCount));

        using (var vault = Open())
        {
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "other" });
            vault.Save();
            Assert.Equal((true, false), Hidden(vault));
        }

        using (var vault = Open())
        {
            Assert.Equal((true, false), Hidden(vault));
        }

        Read(VaultPath, entry => Assert.Equal((modified, versions), (entry.LastModificationTime, entry.History.UCount)));
    }

    [Fact]
    public void ShowingNotesAnotherAppProtected_KeepsThemReadableAfterASave()
    {
        ProtectOwnNotes(VaultPath);

        using (var vault = Open())
        {
            Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: false));
            vault.Save();
        }

        using var again = Open();
        Assert.Equal((false, false), Hidden(again));
        Assert.Null(MarkIn(VaultPath));
    }

    [Fact]
    public void ARenamedNote_StaysHidden_AndARemovedOrRetypedOneIsForgotten()
    {
        using var vault = Open();
        Assert.True(vault.SetNoteHidden(_item, _custom, hidden: true));

        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(_custom, "Minutes")] });
        Assert.True(vault.Fields(_item)!.Single(field => field.Name == "Minutes").IsMarkedHidden);

        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Minutes", "Minutes", Type: FieldType.Text)] });
        Assert.DoesNotContain(vault.Fields(_item)!, field => field.IsMarkedHidden);

        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Minutes", "Minutes", Type: FieldType.Note)] });
        Assert.True(vault.SetNoteHidden(_item, "Minutes", hidden: true));
        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Minutes", null)] });
        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(null, "Minutes", "again", Type: FieldType.Note)] });
        Assert.DoesNotContain(vault.Fields(_item)!, field => field.IsMarkedHidden);
    }

    /// <summary>
    /// Notes another app protected, then emptied there or here, stay hidden in the versions that hold them, after any save, and a restored one
    /// stays hidden too. The item holds no note to hide, so one written later starts readable, and hiding or showing it leaves the versions hidden.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptiedNotesAnotherAppProtected_StayHiddenInHistory_AndALaterNoteStartsReadable(bool emptiedThere)
    {
        ProtectOwnNotes(VaultPath);

        if (emptiedThere)
        {
            InDatabase(VaultPath, database =>
            {
                database.MemoryProtection.ProtectNotes = true;
                Entry(database).CreateBackup(null);
                Entry(database).Strings.Set(PwDefs.NotesField, new KeePassLib.Security.ProtectedString(true, string.Empty));
                database.Save(null);
            });
        }

        using (var vault = Open())
        {
            vault.EditItem(_item, new ItemEdit { Username = "kim", Notes = "" });
            Assert.All(VersionsHoldingNotes(vault), version => Assert.True(StartsHidden(version)));
            vault.Save();
        }

        using (var vault = Open())
        {
            Assert.NotEmpty(VersionsHoldingNotes(vault));
            Assert.All(VersionsHoldingNotes(vault), version => Assert.True(StartsHidden(version)));
            Assert.Equal((false, false), Hidden(vault));

            vault.EditItem(_item, new ItemEdit { Notes = "later" });
            Assert.Equal((false, false), Hidden(vault));
            Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true));
            Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: false));
            vault.Save();
        }

        using (var vault = Open())
        {
            Assert.Equal((false, false), Hidden(vault));
            var history = vault.ReadHistory(_item)!;
            var old = history.First(version => version.Fields.Notes == _notes);
            Assert.All(history.Where(version => version.Fields.Notes == _notes), version => Assert.True(StartsHidden(version)));

            Assert.True(vault.RestoreRevision(_item, old.Index));
            Assert.Equal(_notes, vault.Find(_item)!.Notes);
            Assert.Equal((true, false), Hidden(vault));
            vault.Save();
        }

        using var again = Open();
        Assert.Equal((true, false), Hidden(again));
    }

    /// <summary>A version only the other copy holds, or both hold and only one marked, is hidden once merged and saved, whatever the item's own note is.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AMerge_KeepsAVersionHidden_WhoseNotesOneCopyHoldsProtected(bool protectedHere, bool sharedVersion)
    {
        if (sharedVersion)
        {
            using var vault = Open();
            vault.EditItem(_item, new ItemEdit { Notes = "" });
            vault.Save();
        }

        File.Copy(VaultPath, OtherPath);
        var holder = protectedHere ? VaultPath : OtherPath;
        _clock.Advance(TimeSpan.FromMinutes(1));

        InDatabase(holder, database =>
        {
            var entry = Entry(database);

            if (!sharedVersion)
            {
                entry.CreateBackup(null);
                entry.Strings.Set(PwDefs.NotesField, new KeePassLib.Security.ProtectedString(false, "readable"));
                entry.LastModificationTime = _clock.GetUtcNow().UtcDateTime;
            }

            foreach (var version in entry.History)
            {
                version.Strings.Set(PwDefs.NotesField, version.Strings.GetSafe(PwDefs.NotesField).WithProtection(true));
            }

            database.MemoryProtection.ProtectNotes = true;
            database.Save(null);
        });

        if (sharedVersion)
        {
            using var marks = Open(holder);
            marks.AddEntry(new VaultEntry { GroupPath = "work", Title = "other" });
            marks.Save();
        }

        using (var here = Open())
        using (var there = Open(OtherPath))
        {
            Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out var report));
            Assert.Empty(report!.Conflicts);
            there.Save();
        }

        using var merged = Open(OtherPath);
        var versions = VersionsHoldingNotes(merged).Where(version => version.Fields.Notes == _notes).ToList();
        Assert.NotEmpty(versions);
        Assert.All(versions, version => Assert.True(StartsHidden(version)));
    }

    /// <summary>The other copy arrives still protected and has no mark yet, which is not somebody showing the note.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMerge_DoesNotTakeAProtectedNoteForOneShown(bool savedHere)
    {
        ProtectOwnNotes(VaultPath);
        InDatabase(VaultPath, database =>
        {
            database.MemoryProtection.ProtectNotes = true;
            Entry(database).CreateBackup(null);
            database.Save(null);
        });
        File.Copy(VaultPath, OtherPath);

        using (var saved = Open(savedHere ? VaultPath : OtherPath))
        {
            saved.AddEntry(new VaultEntry { GroupPath = "work", Title = "other" });
            saved.Save();
        }

        using (var here = Open())
        using (var there = Open(OtherPath))
        {
            Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out _));
            there.Save();
        }

        using var merged = Open(OtherPath);
        Assert.Equal((true, false), Hidden(merged));
        Assert.All(VersionsHoldingNotes(merged), version => Assert.True(StartsHidden(version)));
    }

    /// <summary>The oldest version was kept before the notes were hidden, so only the item's own mark says they are.</summary>
    [Fact]
    public void EmptiedNotes_StayHidden_WhileAVersionInHistoryHoldsThem()
    {
        using (var vault = Open())
        {
            Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true));
            vault.EditItem(_item, new ItemEdit { Notes = "" });
            vault.Save();
        }

        using (var vault = Open())
        {
            Assert.False(vault.ReadHistory(_item)![^1].Notes.IsMarkedHidden);
            Assert.Equal(_notes, vault.ReadHistory(_item)![^1].Fields.Notes);
            Assert.True(vault.NotesField(_item)!.IsMarkedHidden);
            vault.EditItem(_item, new ItemEdit { Username = "kim" });
            vault.EditItem(_item, new ItemEdit { Notes = "new" });
            Assert.Equal((true, false), Hidden(vault));
            vault.Save();
        }

        InFile(VaultPath, entry =>
        {
            entry.History.Clear();
            entry.Strings.Set(PwDefs.NotesField, new KeePassLib.Security.ProtectedString(false, string.Empty));
        });

        using (var vault = Open())
        {
            // The version the first edit keeps has no notes either, so nothing is left to hide.
            vault.EditItem(_item, new ItemEdit { Username = "alex" });
            vault.EditItem(_item, new ItemEdit { Notes = "later" });
            Assert.Equal((false, false), Hidden(vault));
        }
    }

    [Fact]
    public void ACopyOfTheItem_KeepsItsNotesHidden()
    {
        using var vault = Open();
        Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true));

        Assert.Equal(OrganizeOutcome.Copied, vault.CloneEntry(_item, out var copy, out _));

        Assert.True(vault.NotesField(copy!)!.IsMarkedHidden);
    }

    [Fact]
    public void AVersion_SaysWhatWasHidden_AndRestoringOneNeverShowsANoteHiddenNow()
    {
        using var vault = Open();
        Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true));
        Assert.False(vault.ReadHistory(_item)![0].Notes.IsMarkedHidden);
        vault.EditItem(_item, new ItemEdit { Username = "kim" });
        Assert.True(vault.ReadHistory(_item)![0].Notes.IsMarkedHidden);

        Assert.True(vault.RestoreRevision(_item, 1));

        Assert.Equal("sam", vault.Find(_item)!.Username);
        Assert.True(vault.NotesField(_item)!.IsMarkedHidden);
    }

    [Fact]
    public void ADeletedItem_KeepsItsNotesHidden()
    {
        using var vault = Open();
        Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true));
        Assert.True(vault.SetNoteHidden(_item, _custom, hidden: true));
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_item));

        var recycled = vault.FindRecycled(Assert.Single(vault.ReadRecycled()).Id)!;

        Assert.True(recycled.Notes.IsMarkedHidden);
        Assert.True(recycled.Fields.Single(field => field.Name == _custom).IsMarkedHidden);
    }

    /// <summary>Hidden here and the item edited there, in either order: both changes stand and nothing is a conflict.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMerge_JoinsTheMarkToTheOtherCopysEdit(bool hiddenHere)
    {
        File.Copy(VaultPath, OtherPath);
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var here = Open();
        using var there = Open(OtherPath);
        var (hiding, editing) = hiddenHere ? (here, there) : (there, here);

        Assert.True(hiding.SetNoteHidden(_item, _custom, hidden: true));
        hiding.Save();
        _clock.Advance(TimeSpan.FromMinutes(1));
        editing.EditItem(_item, new ItemEdit { Username = "kim" });
        editing.Save();

        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out var report));

        Assert.Equal((false, true), Hidden(there));
        Assert.Equal("kim", there.Find(_item)!.Username);
        Assert.Empty(report!.Conflicts);
        Assert.Single(report.Combined);
    }

    /// <summary>Hidden on one copy and renamed on the other, in either order and on either side: it stays hidden under its new name.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AMerge_KeepsANoteHidden_WhenTheOtherCopyRenamedIt(bool hiddenHere, bool hiddenFirst)
    {
        File.Copy(VaultPath, OtherPath);
        using var here = Open();
        using var there = Open(OtherPath);
        var (hiding, renaming) = hiddenHere ? (here, there) : (there, here);

        foreach (var hides in new[] { hiddenFirst, !hiddenFirst })
        {
            _clock.Advance(TimeSpan.FromMinutes(1));

            if (hides)
            {
                Assert.True(hiding.SetNoteHidden(_item, _custom, hidden: true));
                hiding.Save();
            }
            else
            {
                renaming.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(_custom, "Minutes"), new FieldEdit(null, "Other", "another note", Type: FieldType.Note)] });
                renaming.Save();
            }
        }

        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out _));

        var fields = there.Fields(_item)!.ToDictionary(field => field.Name);
        Assert.DoesNotContain(_custom, fields.Keys);
        Assert.Equal(_value, there.ReadField(_item, "Minutes"));
        Assert.True(fields["Minutes"].IsMarkedHidden);
        Assert.False(fields["Other"].IsMarkedHidden);
    }

    /// <summary>Renamed and rewritten on the other copy, it can't be told from a new note, so it is readable under its new name.</summary>
    [Fact]
    public void AMerge_CannotFollowAHiddenNote_TheOtherCopyRenamedAndRewrote()
    {
        File.Copy(VaultPath, OtherPath);
        using var here = Open();
        using var there = Open(OtherPath);
        Assert.True(here.SetNoteHidden(_item, _custom, hidden: true));
        here.Save();
        _clock.Advance(TimeSpan.FromMinutes(1));
        there.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(_custom, "Minutes", "rewritten")] });
        there.Save();

        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out _));

        Assert.False(FieldTypes.StartsHidden(there.Fields(_item)!.Single(field => field.Name == "Minutes"), ItemKind.Login));
    }

    /// <summary>Another program's rename leaves the field without a type, and its protection keeps it masked before and after keypaste types it.</summary>
    [Fact]
    public void AHiddenNote_AnotherProgramRenamed_StaysMasked()
    {
        using (var vault = Open())
        {
            Assert.True(vault.SetNoteHidden(_item, _custom, hidden: true));
            vault.Save();
        }

        InFile(VaultPath, entry =>
        {
            entry.Strings.Set("Minutes", entry.Strings.Get(_custom)!);
            entry.Strings.Remove(_custom);
        });

        using var renamed = Open();
        Assert.True(FieldTypes.StartsHidden(renamed.Fields(_item)!.Single(field => field.Name == "Minutes"), ItemKind.Login));
        VaultUpgrade.Run(renamed);
        Assert.True(FieldTypes.StartsHidden(renamed.Fields(_item)!.Single(field => field.Name == "Minutes"), ItemKind.Login));
    }

    /// <summary>Both copies held it hidden and one showed it, then renamed it: it is shown.</summary>
    [Fact]
    public void AMerge_DoesNotHideAgain_ANoteShownThenRenamed()
    {
        using (var vault = Open())
        {
            Assert.True(vault.SetNoteHidden(_item, _custom, hidden: true));
            vault.Save();
        }

        File.Copy(VaultPath, OtherPath);
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var here = Open();
        using var there = Open(OtherPath);
        Assert.True(here.SetNoteHidden(_item, _custom, hidden: false));
        here.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(_custom, "Minutes")] });
        here.Save();
        _clock.Advance(TimeSpan.FromMinutes(1));
        there.EditItem(_item, new ItemEdit { Username = "kim" });
        there.Save();

        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out _));

        Assert.False(there.Fields(_item)!.Single(field => field.Name == "Minutes").IsMarkedHidden);
    }

    /// <summary>Shown on one copy after both held it hidden, and edited on the other: it is shown.</summary>
    [Fact]
    public void AMerge_JoinsShowingANoteAgain()
    {
        using (var vault = Open())
        {
            Assert.True(vault.SetNoteHidden(_item, _custom, hidden: true));
            vault.Save();
        }

        File.Copy(VaultPath, OtherPath);
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var here = Open();
        using var there = Open(OtherPath);
        Assert.True(here.SetNoteHidden(_item, _custom, hidden: false));
        here.Save();
        _clock.Advance(TimeSpan.FromMinutes(1));
        there.EditItem(_item, new ItemEdit { Username = "kim" });
        there.Save();

        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out _));

        Assert.Equal((false, false), Hidden(there));
    }

    /// <summary>A mark one copy's save wrote for protected Notes is no change to the item, so it joins without a conflict, in either order.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMerge_KeepsAMarkASaveWrote(bool markedHere)
    {
        File.Copy(VaultPath, OtherPath);
        InFile(markedHere ? VaultPath : OtherPath, entry => entry.CustomData.Set(_mark, "[\"Notes\"]"));
        using var here = Open();
        using var there = Open(OtherPath);

        Assert.Equal(VaultMergeOutcome.Merged, here.MergeInto(there, out var report));

        Assert.Equal((true, false), Hidden(there));
        Assert.Empty(report!.Conflicts);
    }

    /// <summary>What an agent gets for a custom Note, and that it is asked for, is the same readable, hidden and shown again.</summary>
    [Fact]
    public async Task AnAgent_GetsTheSame_WhetherANoteIsHidden()
    {
        List<string> answers = [];

        foreach (var hidden in new[] { false, true, false })
        {
            using var vault = Open();
            SetBoth(vault, hidden);

            foreach (var rules in new[] { AgentRules.Defaults, AgentRules.Defaults.Allowing(FieldType.Note), AgentRules.Defaults.Allowing(FieldType.Text) })
            {
                foreach (var field in new[] { _custom, "notes" })
                {
                    FakeChannel channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
                    using ApprovalGate gate = new(channel, new ManualClock(), ApprovalLimits.Default);
                    ApproverHandler handler = new(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), gate, new FakeAgentRules { Rules = rules });

                    var reply = await handler.RequestAsync(new CredentialRequest
                    {
                        Entry = "work/stripe",
                        Field = field,
                        Reason = "read the notes",
                        Exposure = ["work/**"],
                        ClientName = "claude-code",
                        ClientLabel = "claude-code",
                    }, "conn-1", Token);

                    answers.Add($"{field}: {reply.Decision} {reply.Method} {reply.Reason} {reply.Value} asked {channel.Asked}");
                }
            }
        }

        Assert.Equal(18, answers.Count);
        Assert.Contains(answers, answer => answer.Contains(_value, StringComparison.Ordinal) && answer.EndsWith("asked 1", StringComparison.Ordinal));
        Assert.Equal(answers[..6], answers[6..12]);
        Assert.Equal(answers[..6], answers[12..]);
    }

    /// <summary>A field that fills in a note's value by name is filled, or refused, the same.</summary>
    [Fact]
    public void WhatNamesANote_IsTheSame_WhetherItIsHidden()
    {
        using (var vault = Open())
        {
            Assert.True(vault.SetFields(_item, [new FieldWrite("DATABASE_URL", "x{S:" + _custom + "}{NOTES}", Type: FieldType.Secret)]));
            vault.Save();
        }

        List<string> answers = [];

        foreach (var hidden in new[] { false, true })
        {
            using var vault = Open();
            SetBoth(vault, hidden);
            VaultCredentialSource source = new(() => vault);

            var read = source.TryRead(_item, "DATABASE_URL", ReleaseForm.Value, out var released, out var failure, out var unfilled);
            using (released)
            {
                answers.Add($"{read} {failure} {unfilled} {(released is null ? null : new string(released.Value))}");
            }
        }

        Assert.Equal(answers[0], answers[1]);
    }

    /// <summary>A share of the whole item carries the same fields, types and values, and nothing of the mark.</summary>
    [Fact]
    public async Task AShare_CarriesTheSame_AndNoMark()
    {
        using ShareFixture fixture = new();
        List<IReadOnlyList<ShareField>> shared = [];

        foreach (var hidden in new[] { false, true })
        {
            using var vault = Open();
            SetBoth(vault, hidden);
            var outcome = await fixture.Service().CreateAsync(vault, ShareFixture.Request(_item, ShareContents.WholeWord), Token);
            Assert.True(outcome.Ok, outcome.Message);
            Assert.True(ShareAddress.TryRead(outcome.Link!, out var address));
            var opened = await new ShareOpener(new ShareClient(fixture.Server, ShareEndpoint.Default)).OpenAsync(address, ReadOnlyMemory<char>.Empty, null, Token);
            shared.Add(opened.Payload!.Fields);
        }

        Assert.Contains(shared[0], field => field.Name == "notes" && field.Value == _notes);
        Assert.Contains(shared[0], field => field.Name == _custom && field.Value == _value);
        Assert.Equal(shared[0], shared[1]);
    }

    /// <summary>An exported copy is a vault, so it keeps the mark as it keeps an item's kind.</summary>
    [Fact]
    public void AnExportedVault_KeepsTheMark()
    {
        using var vault = Open();
        SetBoth(vault, hidden: true);

        vault.ExportTo(OtherPath);

        Assert.Equal("[\"Meeting notes\",\"Notes\"]", MarkIn(OtherPath));
    }

    private static void SetBoth(Vault vault, bool hidden)
    {
        vault.SetNoteHidden(_item, PwDefs.NotesField, hidden);
        vault.SetNoteHidden(_item, _custom, hidden);
        vault.Save();
        Assert.Equal((hidden, hidden), Hidden(vault));
    }

    private static EntryField Custom(Vault vault) => vault.Fields(_item)!.Single(field => field.Name == _custom);

    private static (bool Own, bool Custom) Hidden(Vault vault) =>
        (FieldTypes.StartsHidden(vault.NotesField(_item)!, ItemKind.Login), FieldTypes.StartsHidden(Custom(vault), ItemKind.Login));

    private static bool StartsHidden(EntryRevision version) => FieldTypes.StartsHidden(version.Notes, ItemKind.Login);

    private static List<EntryRevision> VersionsHoldingNotes(Vault vault) => [.. vault.ReadHistory(_item)!.Where(version => version.Fields.Notes.Length > 0)];

    private Vault Open() => Open(VaultPath);

    private Vault Open(string path) => ClaimedVault.Open(path, _master, _clock);

    private static string? MarkIn(string path)
    {
        string? mark = null;
        Read(path, entry => mark = entry.CustomData.Get(_mark));
        return mark;
    }

    /// <summary>Protects the item's own Notes in the file, as a program that keeps its own flags writes them.</summary>
    private static void ProtectOwnNotes(string path)
    {
        InDatabase(path, database =>
        {
            Protect(database);
            database.Save(null);
        });

        // KeePassLib writes the vault's own choice for a standard field, so the file says Notes are protected only while the vault does.
        static void Protect(PwDatabase database)
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.Strings.Set(PwDefs.NotesField, entry.Strings.GetSafe(PwDefs.NotesField).WithProtection(true));
            }

            database.MemoryProtection.ProtectNotes = true;
        }

        Read(path, entry => Assert.Equal(_ownNotes, entry.Strings.Where(field => PwDefs.IsStandardField(field.Key) && field.Value.IsProtected && field.Key != PwDefs.PasswordField).Select(field => field.Key)));
    }

    private static void InFile(string path, Action<PwEntry> change) => InDatabase(path, database =>
    {
        change(Entry(database));
        database.Save(null);
    });

    private static void Read(string path, Action<PwEntry> check) => InDatabase(path, database => check(Entry(database)));

    private static PwEntry Entry(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _item.Title);

    private static void InDatabase(string path, Action<PwDatabase> use)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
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
}
