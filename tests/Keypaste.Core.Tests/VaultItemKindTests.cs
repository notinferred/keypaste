using KeePassLib;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An item's kind is kept in its custom data as <c>keypaste.kind</c> and drawn as the standard KeePass icon it sets, so KeePassXC
/// shows the same icon: set at creation, changed as one edit with one history revision, its fields untouched, and an entry keeping
/// none read by its tags, icon and fields.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultItemKindTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _github = new("Work", "GitHub");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-kind-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A save keeps the kind an entry without one is read as, written by another app or lost there, and nothing else about it changes.</summary>
    [Fact]
    public void A_save_keeps_the_inferred_kind_of_an_entry_without_one_with_no_new_time_or_history()
    {
        var path = NewVaultPath();
        Seeded(path).Dispose();
        ForeignEdit.InFile(path, _master, database => database.RootGroup.GetEntries(true).Single().CustomData.Remove(ItemKinds.CustomDataKey));
        var before = Stamps(path);

        using (var vault = ClaimedVault.Open(path, _master))
        {
            Assert.Equal(ItemKind.Login, Read(vault).Kind);
            vault.Save();
        }

        Assert.Equal(("login", PwIcon.Key), Raw(path));
        Assert.Equal(before, Stamps(path));

        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.Save();
        }

        Assert.Equal(before, Stamps(path));
    }

    /// <summary>
    /// A vault keypaste 1.0.0 saved keeps a project's items as <c>environment</c>: the vault upgrade renames the kept kind to
    /// <c>project</c> with no new time or history, so other devices see nothing changed.
    /// </summary>
    [Fact]
    public void A_kept_environment_kind_is_renamed_by_the_upgrade_with_no_new_time_or_history()
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = _github.Title, GroupPath = _github.GroupPath, Password = "pw", Kind = ItemKind.Project });
            vault.Save();
        }

        ForeignEdit.InFile(path, _master, database =>
            database.RootGroup.GetEntries(true).Single().CustomData.Set(ItemKinds.CustomDataKey, "environment"));
        var before = Stamps(path);

        using (var vault = ClaimedVault.Open(path, _master))
        {
            Upgrades.VaultUpgrade.Run(vault);
            Assert.Equal(ItemKind.Project, vault.ReadEntries().Single().Kind);
        }

        Assert.Equal(("project", PwIcon.Console), Raw(path));
        Assert.Equal(before, Stamps(path));
    }

    [Theory]
    [InlineData("project", ItemKind.Project)]
    [InlineData("login", ItemKind.Login)]
    public void A_kind_name_reads_as_its_kind(string name, ItemKind kind)
    {
        Assert.True(ItemKinds.TryParse(name, out var read), $"'{name}' did not read as a kind");
        Assert.Equal(kind, read);
    }

    /// <summary>keypaste 1.0.0's name for a project's kind is no kind this build reads; the vault upgrade rewrites it.</summary>
    [Fact]
    public void The_former_project_kind_name_is_read_only_by_the_upgrade() =>
        Assert.False(ItemKinds.TryParse("environment", out _));

    /// <summary>An item in the recycle bin keeps its inferred kind too, and an item with its own icon keeps that icon.</summary>
    [Fact]
    public void A_save_keeps_the_inferred_kind_of_a_recycled_item_and_of_one_with_its_own_icon()
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "binned", GroupPath = "Work", Username = "bob", Password = "pw" });
            vault.AddEntry(new VaultEntry { Title = "drawn", GroupPath = "Work", Notes = "a note" });
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("Work", "binned")));
            vault.Save();
        }

        var custom = new PwUuid(true);
        ForeignEdit.InFile(path, _master, database =>
        {
            database.CustomIcons.Add(new PwCustomIcon(custom, [0x89, 0x50, 0x4E, 0x47]));
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                entry.CustomData.Remove(ItemKinds.CustomDataKey);
                if (entry.Strings.ReadSafe(PwDefs.TitleField) == "drawn")
                {
                    entry.CustomIconUuid = custom;
                }
            }
        });
        var before = Stamps(path);

        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.Save();
        }

        Assert.Equal(before, Stamps(path));
        ForeignEdit.InFile(path, _master, database =>
        {
            var kept = database.RootGroup.GetEntries(true).ToDictionary(entry => entry.Strings.ReadSafe(PwDefs.TitleField));
            Assert.Equal(database.RecycleBinUuid, kept["binned"].ParentGroup.Uuid);
            Assert.Equal("login", kept["binned"].CustomData.Get(ItemKinds.CustomDataKey));
            Assert.Equal(("secure_note", custom), (kept["drawn"].CustomData.Get(ItemKinds.CustomDataKey), kept["drawn"].CustomIconUuid));
        });
    }

    /// <summary>An entry read as no kind, and keypaste's own records, keep no kind through a save.</summary>
    [Fact]
    public void A_save_keeps_no_kind_for_an_entry_read_as_none_or_a_record()
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "pin", Password = "1234" });
            vault.AddEntry(new VaultEntry { Title = "record", GroupPath = ReservedGroups.Keys, Username = "keypaste", Password = "key" });
            vault.Save();
        }

        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                Assert.Null(entry.CustomData.Get(ItemKinds.CustomDataKey));
            }
        });
    }

    [Theory]
    [InlineData(null, null, ItemKind.Login, null)]
    [InlineData("login", null, ItemKind.None, "login")]
    [InlineData("card", "card", ItemKind.Login, "card")]
    [InlineData("card", "login", ItemKind.Login, "login")]
    [InlineData("card", "login", ItemKind.Card, "card")]
    [InlineData("card", "login", ItemKind.Wifi, "card")]
    [InlineData("rocket", "login", ItemKind.None, "login")]
    public void A_merge_of_two_kept_kinds_keeps_one_whichever_copy_merges_into_which(string? one, string? other, ItemKind inferred, string? kept)
    {
        Assert.Equal(kept, ItemKinds.Merged(one, other, inferred));
        Assert.Equal(kept, ItemKinds.Merged(other, one, inferred));
    }

    [Theory]
    [InlineData(ItemKind.Login, "login", PwIcon.World)]
    [InlineData(ItemKind.ApiKey, "api_key", PwIcon.MultiKeys)]
    [InlineData(ItemKind.Database, "database", PwIcon.Disk)]
    [InlineData(ItemKind.Server, "server", PwIcon.NetworkServer)]
    [InlineData(ItemKind.SecureNote, "secure_note", PwIcon.Notepad)]
    [InlineData(ItemKind.Card, "card", PwIcon.Money)]
    [InlineData(ItemKind.Identity, "identity", PwIcon.Identity)]
    [InlineData(ItemKind.SshKey, "ssh_key", PwIcon.TerminalEncrypted)]
    [InlineData(ItemKind.Wifi, "wifi", PwIcon.IRCommunication)]
    [InlineData(ItemKind.Project, "project", PwIcon.Console)]
    public void Adding_an_entry_keeps_its_kind_in_the_file_and_draws_its_icon(ItemKind kind, string kept, PwIcon icon)
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = _github.Title, GroupPath = _github.GroupPath, Username = "alice", Password = "pw", Kind = kind });
            vault.Save();
        }

        Assert.Equal((kept, icon), Raw(path));

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(kind, Read(reopened).Kind);
    }

    /// <summary>The kept kind decides over the icon and the tags another app can change, and changing the kind keeps a custom icon, which is the person's.</summary>
    [Fact]
    public void A_kept_kind_outranks_the_icon_and_tags_and_a_change_keeps_a_custom_icon()
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = _github.Title, GroupPath = _github.GroupPath, Password = "pw", Kind = ItemKind.ApiKey });
            vault.AddTag(_github, "Credit Card");
            vault.Save();
        }

        var custom = new PwUuid(true);
        ForeignEdit.InFile(path, _master, database =>
        {
            database.CustomIcons.Add(new PwCustomIcon(custom, [0x89, 0x50, 0x4E, 0x47]));
            var entry = database.RootGroup.GetEntries(true).Single();
            entry.IconId = PwIcon.Money;
            entry.CustomIconUuid = custom;
        });

        using (var vault = ClaimedVault.Open(path, _master))
        {
            Assert.Equal(ItemKind.ApiKey, Read(vault).Kind);
            Assert.True(vault.SetKind(_github, ItemKind.Server));
            Assert.Equal(ItemKind.Server, Read(vault).Kind);
            vault.Save();
        }

        Assert.Equal(("server", PwIcon.Money), Raw(path));
        ForeignEdit.InFile(path, _master, database => Assert.Equal(custom, database.RootGroup.GetEntries(true).Single().CustomIconUuid));
    }

    [Theory]
    [InlineData(ItemKind.Login)]
    [InlineData(ItemKind.ApiKey)]
    [InlineData(ItemKind.Database)]
    [InlineData(ItemKind.Server)]
    [InlineData(ItemKind.SecureNote)]
    [InlineData(ItemKind.Card)]
    [InlineData(ItemKind.Identity)]
    [InlineData(ItemKind.SshKey)]
    [InlineData(ItemKind.Wifi)]
    [InlineData(ItemKind.Project)]
    public void A_kind_given_at_creation_is_read_back_after_a_save(ItemKind kind)
    {
        var path = NewVaultPath();

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.CreateEntry(new VaultEntry { Title = "Thing", Password = "pw", Kind = kind }, [], []);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, _master);

        Assert.Equal(kind, reopened.ReadEntries().Single(entry => entry.Title == "Thing").Kind);
    }

    [Fact]
    public void Changing_the_kind_is_one_edit_that_keeps_every_field_and_the_earlier_kind_in_history()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(path))
        {
            var before = Read(vault);
            var history = vault.ReadHistory(_github)!.Count;

            Assert.True(vault.SetKind(_github, ItemKind.ApiKey));
            Assert.False(vault.SetKind(_github, ItemKind.ApiKey));

            var after = Read(vault);
            Assert.Equal(ItemKind.ApiKey, after.Kind);
            Assert.Equal(before with { Kind = ItemKind.ApiKey }, after);
            Assert.Equal(history + 1, vault.ReadHistory(_github)!.Count);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, _master);

        Assert.Equal(ItemKind.ApiKey, Read(reopened).Kind);
    }

    [Fact]
    public void No_kind_cannot_be_set_and_a_missing_entry_changes_nothing()
    {
        using var vault = Seeded(NewVaultPath());

        Assert.Throws<ArgumentOutOfRangeException>(() => vault.SetKind(_github, ItemKind.None));
        Assert.False(vault.SetKind(new EntryName("Work", "Nobody"), ItemKind.Login));
    }

    private static VaultEntry Read(Vault vault) => vault.ReadEntries().Single(entry => entry.Title == _github.Title);

    /// <summary>The kept kind and the icon of the file's one entry titled as <see cref="_github"/>, as another KeePass app reads them.</summary>
    private static (string? Kept, PwIcon Icon) Raw(string path)
    {
        (string?, PwIcon) read = default;
        ForeignEdit.InFile(path, _master, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(candidate => candidate.Strings.ReadSafe(PwDefs.TitleField) == _github.Title);
            read = (entry.CustomData.Get(ItemKinds.CustomDataKey), entry.IconId);
        });
        return read;
    }

    /// <summary>The file's entries' modification times and history sizes, as another KeePass app reads them.</summary>
    private static List<(DateTime Modified, uint History)> Stamps(string path)
    {
        List<(DateTime, uint)> stamps = [];
        ForeignEdit.InFile(path, _master, database => stamps.AddRange(database.RootGroup.GetEntries(true).Select(entry => (entry.LastModificationTime, entry.History.UCount))));
        return stamps;
    }

    private static Vault Seeded(string path)
    {
        var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { Title = _github.Title, GroupPath = _github.GroupPath, Username = "alice", Password = "login-password" });
        vault.Save();
        return vault;
    }

    private string NewVaultPath() => Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
}
