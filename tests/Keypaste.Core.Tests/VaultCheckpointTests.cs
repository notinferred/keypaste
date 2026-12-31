using KeePassLib;
using Keypaste.Core.Editing;
using Keypaste.Core.Import;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Restoring a checkpoint takes back an edit whose save failed: items and groups it made go,
/// items and groups it changed, moved or deleted come back as they were, and a vault that matched its file does again.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultCheckpointTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-checkpoint-tests-").FullName;
    private readonly ManualClock _clock = new();
    private readonly Vault _vault;
    private readonly EditScene _scene;

    public VaultCheckpointTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master, _clock);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "old", Notes = "kept" });
        _vault.Save();
        _scene = new EditScene(DateTimeOffset.UnixEpoch);
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private void ApplyThenRestore(TerminalEdit edit)
    {
        var checkpoint = _vault.Checkpoint();
        Assert.NotNull(TerminalEdits.Apply(_vault, edit, _scene, shown: null).Done);
        _vault.Restore(checkpoint);
    }

    [Fact]
    public void An_item_and_the_groups_it_made_go()
    {
        ApplyThenRestore(new AddItem(new EntryName("new/deep", "item"), string.Empty, string.Empty, string.Empty, NewSecret.Of("v")));

        Assert.Null(_vault.Find(new EntryName("new/deep", "item")));
        Assert.Equal(["work"], _vault.ReadGroupPaths());
        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
    }

    [Fact]
    public void A_changed_password_and_its_history_come_back()
    {
        var history = _vault.ReadHistory(_github)!.Count;

        ApplyThenRestore(new SetPassword(_github, NewSecret.Of("new")));

        Assert.Equal("old", _vault.Find(_github)!.Password);
        Assert.Equal(history, _vault.ReadHistory(_github)!.Count);
    }

    [Fact]
    public void A_recycled_item_comes_back_and_the_bin_it_made_goes()
    {
        ApplyThenRestore(new RemoveItem("work/github"));

        Assert.Equal("kept", _vault.Find(_github)!.Notes);
        Assert.Empty(_vault.ReadRecycled());
    }

    [Fact]
    public void A_recycled_item_comes_back_where_it_sat_among_its_group()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = "gitlab" });
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = "jira" });

        ApplyThenRestore(new RemoveItem("work/gitlab"));

        Assert.Equal(["github", "gitlab", "jira"], _vault.ReadEntries().Select(entry => entry.Title));
    }

    [Fact]
    public void A_deleted_item_comes_back_without_its_tombstone()
    {
        _vault.SetRecyclesDeletedEntries(false);
        _vault.Save();

        ApplyThenRestore(new RemoveItem("work/github"));

        Assert.Equal("old", _vault.Find(_github)!.Password);
        _vault.Save();
        using var reopened = ClaimedVault.Open(_vault.Path, _master);
        Assert.NotNull(reopened.Find(_github));
    }

    [Fact]
    public void A_vault_holding_an_unsaved_change_still_holds_it_as_unsaved()
    {
        _vault.SetFields(_github, [new FieldWrite("KEY", "pending")]);

        ApplyThenRestore(new SetPassword(_github, NewSecret.Of("new")));

        Assert.Equal("pending", _vault.ReadField(_github, "KEY"));
        Assert.Equal(VaultSaveStatus.Unsaved, _vault.SaveState().Status);
    }

    /// <summary>What a vault holds beside its items and folders comes back too, in the vault and in the file its next save writes.</summary>
    [Theory]
    [InlineData("saved search")]
    [InlineData("key derivation")]
    [InlineData("recycle bin off")]
    [InlineData("generated value")]
    public void What_the_vault_itself_holds_comes_back(string change)
    {
        var before = Settings(_vault);
        var checkpoint = _vault.Checkpoint();

        switch (change)
        {
            case "saved search":
                _vault.WriteSmartGroups([new SmartGroup("old", "Old", [new SmartCondition(SmartRule.TagIs, "old")])]);
                break;
            case "key derivation":
                Assert.True(_vault.StrengthenKeyDerivation(KeyDerivationPolicy.Production));
                break;
            case "recycle bin off":
                _vault.SetRecyclesDeletedEntries(false);
                break;
            default:
                using (SecretBuffer value = new())
                {
                    value.Append("generated");
                    _vault.KeepGenerated(value, null);
                }

                break;
        }

        Assert.NotEqual(before, Settings(_vault));
        _vault.Restore(checkpoint);

        Assert.Equal(before, Settings(_vault));
        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
        _vault.AddEntry(new VaultEntry { Title = "later" });
        _vault.Save();
        using var reopened = ClaimedVault.Open(_vault.Path, _master);
        Assert.Equal(before, Settings(reopened));

        static string Settings(Vault vault) =>
            $"{vault.ReadSmartGroups().Count} saved searches, {vault.KeyDerivation.Iterations} passes, recycles {vault.RecyclesDeletedEntries}, {vault.ReadGeneratorHistory().Count} generated";
    }

    /// <summary>What another KeePass program keeps in a vault and an edit can change, an icon and a folder's notes, comes back in the file the next save writes.</summary>
    [Theory]
    [InlineData("icons")]
    [InlineData("folder notes")]
    public void Icons_and_a_folders_notes_come_back(string change)
    {
        var before = Shown();
        var checkpoint = _vault.Checkpoint();
        Change();

        _vault.Restore(checkpoint);

        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
        _vault.Save();
        Assert.Equal(before, Shown());
        Change();
        _vault.Save();
        Assert.NotEqual(before, Shown());

        void Change()
        {
            if (change == "folder notes")
            {
                _vault.SetGroupNotesUnchecked("work", "typed");
                return;
            }

            var source = Path.Combine(_directory, "other.kdbx");
            KdbxImportTests.WriteForeign(source, _master);
            using var opened = KdbxImport.Open(source, _master, null);
            opened.ApplyTo(_vault, opened.DefaultPlan(_vault, null));
        }

        string Shown() => ForeignEdit.Read(_vault.Path, _master, database =>
            $"{database.CustomIcons.Count} icons, notes: {string.Join(", ", database.RootGroup.GetGroups(true).Select(group => group.Notes))}");
    }

    /// <summary>A change to a folder comes back whole: its place, name, items and times, with no deletion record, in the vault and in the file its next save writes.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("make")]
    [InlineData("rename, then delete")]
    [InlineData("move, then delete the folder it was in")]
    public void A_changed_folder_comes_back_as_it_was(string change)
    {
        _vault.CreateGroup(string.Empty, "before", out _);
        _vault.AddEntry(new VaultEntry { GroupPath = "work/deep/er", Title = "inner", Password = "p" });
        _vault.AddEntry(new VaultEntry { GroupPath = "work/deep", Title = "middle", Password = "p" });
        _vault.CreateGroup(string.Empty, "after", out _);
        _vault.Save();
        var before = SavedShape();
        _clock.Advance(TimeSpan.FromMinutes(1));
        var checkpoint = _vault.Checkpoint();

        switch (change)
        {
            case "delete":
                Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("work"));
                break;
            case "rename":
                Assert.Equal(GroupOutcome.Renamed, _vault.RenameGroup("work", "job", out _));
                break;
            case "move":
                Assert.Equal(GroupOutcome.Moved, _vault.MoveGroup("work/deep", "after", out _));
                break;
            case "make":
                Assert.Equal(GroupOutcome.Created, _vault.CreateGroup("work", "made", out _));
                break;
            case "rename, then delete":
                Assert.Equal(GroupOutcome.Renamed, _vault.RenameGroup("work/deep", "shallow", out _));
                Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("work"));
                break;
            default:
                Assert.Equal(GroupOutcome.Moved, _vault.MoveGroup("work/deep", "after", out _));
                Assert.Equal(GroupOutcome.Deleted, _vault.DeleteGroup("work"));
                break;
        }

        _vault.Restore(checkpoint);

        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
        _vault.Save();
        Assert.Equal(before, SavedShape());
    }

    /// <summary>Every group and item in the saved file, in its order, with its place, name and times, then the deletion records, as KeePassLib reads them.</summary>
    private string[] SavedShape() => ForeignEdit.Read<string[]>(_vault.Path, _master, database =>
        [.. Within(database.RootGroup), .. database.DeletedObjects.Select(gone => $"deleted {gone.Uuid.ToHexString()}")]);

    private static IEnumerable<string> Within(PwGroup group) =>
    [
        $"group {group.Uuid.ToHexString()} {group.GetFullPath("/", false)} {group.LastModificationTime:O} {group.LocationChanged:O} {group.PreviousParentGroup.ToHexString()}",
        .. group.Entries.Select(entry => $"item {entry.Uuid.ToHexString()} {entry.Strings.ReadSafe(PwDefs.TitleField)} {entry.LastModificationTime:O} {entry.LocationChanged:O} {entry.PreviousParentGroup.ToHexString()}"),
        .. group.Groups.SelectMany(Within),
    ];

    [Fact]
    public void Another_vaults_checkpoint_is_refused()
    {
        using var other = ClaimedVault.Create(Path.Combine(_directory, "other.kdbx"), _master);

        Assert.Throws<ArgumentException>(() => _vault.Restore(other.Checkpoint()));
    }
}
