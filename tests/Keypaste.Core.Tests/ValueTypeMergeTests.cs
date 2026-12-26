using KeePassLib;
using KeePassLib.Security;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Merging a copy never shows what either copy hid, and a field's type goes with its value, whichever copy gave it.</summary>
[Trait("Level", "Integration")]
public sealed class ValueTypeMergeTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _item = new("work", "stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-type-merge-").FullName;
    private readonly ManualClock _clock = new();

    public ValueTypeMergeTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master, _clock);
        vault.CreateGroup(string.Empty, _item.GroupPath, out _);
        vault.CreateEntry(
            new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam", Notes = "own note" },
            [
                new FieldWrite("Runbook", "one\ntwo", Type: FieldType.Note),
                new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true),
                new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text),
            ],
            []);
        vault.Save();
        File.Copy(VaultPath, CopyPath);
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string CopyPath => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A note hidden in the copy stays hidden though the vault's later change only hid or showed another.</summary>
    [Fact]
    public void A_note_hidden_in_either_copy_stays_hidden()
    {
        Change(CopyPath, vault => Assert.True(vault.SetNoteHidden(_item, PwDefs.NotesField, hidden: true)));
        Change(VaultPath, vault => Assert.True(vault.SetNoteHidden(_item, "Runbook", hidden: true)));

        using var merged = Merged();

        Assert.True(merged.NotesField(_item)!.IsMarkedHidden, "the copy's hidden note is shown");
        Assert.True(Field(merged, "Runbook").IsMarkedHidden, "the vault's hidden note is shown");
    }

    /// <summary>A field typed in one copy keeps its type, and one hidden there stays hidden, though the other's later edit is the version kept.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_field_one_copy_typed_keeps_its_type_beside_the_others_later_edit(bool otherTypesItToo)
    {
        Change(CopyPath, vault => vault.EditItem(_item, new ItemEdit
        {
            Fields =
            [
                new FieldEdit(null, "Zone", "z1", Protect: false, Type: FieldType.Text),
                new FieldEdit("Region", "Region", "us"),
                new FieldEdit("Contact", "Contact", Protect: true, Type: FieldType.Secret),
            ],
        }));
        Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit
        {
            Username = "kim",
            Fields = otherTypesItToo ? [new FieldEdit("Contact", "Contact", Type: FieldType.Email)] : [],
        }));

        using var merged = Merged();

        Assert.Equal("kim", merged.Find(_item)!.Username);
        Assert.Equal(new EntryField("Zone", false, false) { Type = FieldType.Text }, Field(merged, "Zone"));
        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Text }, Field(merged, "Region"));
        Assert.Equal("us", merged.ReadField(_item, "Region"));
        Assert.Equal(new EntryField("Contact", true, false) { Type = FieldType.Secret }, Field(merged, "Contact"));
    }

    /// <summary>Fields one copy changed keep their places in the item though the other's later edit is the version kept, and one added there comes last.</summary>
    [Fact]
    public void Fields_one_copy_changed_keep_their_places_beside_the_others_later_edit()
    {
        Change(CopyPath, vault => Assert.True(vault.SetFields(_item, [new FieldWrite("Runbook", "three"), new FieldWrite("Contact", "kim@example.com"), new FieldWrite("Zone", "z1", Type: FieldType.Text)])));
        Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit { Username = "kim" }));

        using var merged = Merged();

        Assert.Equal("three", merged.ReadField(_item, "Runbook"));
        Assert.Equal(["Runbook", "Contact", "Region", "Zone"], merged.Fields(_item)!.Select(field => field.Name));
    }

    /// <summary>A field both copies added under one name is there once, in the later copy's place with its value, hidden when either copy hid it; the other value stays in the item's history.</summary>
    [Theory]
    [InlineData(FieldType.Secret, FieldType.Text, FieldType.Secret)]
    [InlineData(FieldType.Text, FieldType.Secret, FieldType.Secret)]
    [InlineData(FieldType.Text, FieldType.Text, FieldType.Text)]
    public void A_field_both_copies_added_is_there_once_and_hidden_when_either_hid_it(FieldType earlier, FieldType later, FieldType kept)
    {
        Change(CopyPath, vault => Assert.True(vault.SetFields(_item, [Zone("z1", earlier)])));
        Change(VaultPath, vault => Assert.True(vault.SetFields(_item, [Zone("z2", later), new FieldWrite("After", "x", Protect: false, Type: FieldType.Text)])));

        using var merged = Merged();

        Assert.Equal(["Runbook", "Contact", "Region", "Zone", "After"], merged.Fields(_item)!.Select(field => field.Name));
        Assert.Equal("z2", merged.ReadField(_item, "Zone"));
        Assert.Equal(new EntryField("Zone", kept == FieldType.Secret, false) { Type = kept }, Field(merged, "Zone"));
        Assert.Equal(new EntryField("After", false, false) { Type = FieldType.Text }, Field(merged, "After"));
        Assert.Contains("z1", merged.ReadHistory(_item)!.Select(revision => merged.ReadRevisionField(_item, revision.Index, "Zone")));

        static FieldWrite Zone(string value, FieldType type) => new("Zone", value, Protect: type == FieldType.Secret, Type: type);
    }

    /// <summary>An item edited in a copy keypaste 1.0.2 wrote after the update keeps its types, whether or not the vault changed it too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_item_edited_in_a_1_0_2_copy_keeps_its_types(bool vaultChangedIt)
    {
        ValueTypeVaultTests.EditIn102(CopyPath, _master, _item.Title, new DateTime(2036, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));

        if (vaultChangedIt)
        {
            Change(VaultPath, vault => vault.EditItem(_item, new ItemEdit { Url = "https://stripe.example" }));
        }

        using var merged = Merged();

        Assert.Equal("kim", merged.Find(_item)!.Username);
        Assert.Equal(new EntryField("Runbook", true, false) { Type = FieldType.Note }, Field(merged, "Runbook"));
        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Text }, Field(merged, "Region"));
        Assert.Equal(new EntryField("Contact", false, false) { Type = FieldType.Email, IsTypeGuessed = true }, Field(merged, "Contact"));
    }

    /// <summary>A saved search both copies hold isn't taken for a deleted one because an earlier keypaste wrote the file with a kind's former name.</summary>
    [Fact]
    public void A_smart_group_using_a_former_kind_name_survives_the_merge()
    {
        using var open = ClaimedVault.Open(VaultPath, _master, _clock);
        open.WriteSmartGroups([new SmartGroup("a1", "Passwords", [new SmartCondition(SmartRule.KindIs, SmartGroups.NoKind)])]);
        open.Save();
        File.Copy(VaultPath, CopyPath, overwrite: true);
        ForeignEdit.InFile(CopyPath, _master, database => database.RootGroup.CustomData.Set(
            SmartGroups.CustomDataKey,
            """{"version":1,"groups":[{"id":"a1","name":"Passwords","conditions":[{"rule":"kind-is","value":"Password"}]}]}"""));

        using var file = ClaimedVault.Open(CopyPath, _master, _clock);
        Assert.Equal(VaultMergeOutcome.Merged, open.MergeInto(file, out _));

        Assert.Equal([new SmartCondition(SmartRule.KindIs, SmartGroups.NoKind)], Assert.Single(file.ReadSmartGroups()).Conditions);
    }

    /// <summary>Each change is a minute after the last, so the vault's is the later of two.</summary>
    private void Change(string path, Action<Vault> change)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var vault = ClaimedVault.Open(path, _master, _clock);
        change(vault);
        vault.Save();
    }

    private Vault Merged()
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using (var open = ClaimedVault.Open(VaultPath, _master, _clock))
        {
            Assert.Equal(VaultMergeSaveOutcome.Saved, open.MergeConflictedCopy(CopyPath, save: true).Outcome);
        }

        return ClaimedVault.Open(VaultPath, _master, _clock);
    }

    private static EntryField Field(Vault vault, string name) => vault.Fields(_item)!.Single(field => field.Name == name);
}
