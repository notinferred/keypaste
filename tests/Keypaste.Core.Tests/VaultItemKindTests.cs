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

    [Fact]
    public void An_entry_added_without_a_kind_keeps_none_and_is_read_by_its_fields()
    {
        var path = NewVaultPath();
        Seeded(path).Dispose();

        using (var vault = ClaimedVault.Open(path, _master))
        {
            Assert.Equal(ItemKind.Login, Read(vault).Kind);
        }

        var (kept, icon) = Raw(path);
        Assert.Null(kept);
        Assert.Equal(PwIcon.Key, icon);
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
    [InlineData(ItemKind.Environment, "environment", PwIcon.Console)]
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
    [InlineData(ItemKind.Environment)]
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

    private static Vault Seeded(string path)
    {
        var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { Title = _github.Title, GroupPath = _github.GroupPath, Username = "alice", Password = "login-password" });
        vault.Save();
        return vault;
    }

    private string NewVaultPath() => Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
}
