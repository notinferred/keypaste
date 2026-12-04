using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// What a browser's save writes, KeePassXC opens and keeps through its own save: a login saved from a page, a draft's mark and an
/// item's "any page on its domain" switch in its custom data, which KeePassXC ignores (THREATS.md T-58, T-71). Runs where
/// keepassxc-cli is installed, which CI requires.
/// </summary>
[Trait("Level", "Process")]
public sealed class BrowserLoginsTests
{
    [Fact]
    public void KeePassXC_opens_a_login_saved_from_a_page_and_keeps_its_draft_mark_and_switch_through_its_own_save()
    {
        using var file = new KeePassXcVault();
        EntryName saved;
        EntryName draft;

        using (var vault = file.Create())
        {
            saved = vault.AddBrowserLogin(new VaultEntry { Title = "github.com", Username = "dana", Password = "SENTINEL-SAVED-9d2", Url = "https://github.com" }, draft: false);
            draft = vault.AddBrowserLogin(new VaultEntry { Title = "shop.example", Username = "dana", Password = "SENTINEL-DRAFT-7a1", Url = "https://shop.example" }, draft: true);
            Assert.True(vault.SetAnyPageOnDomain(saved, on: true));
            vault.Save();
        }

        var export = file.Current();
        Assert.Equal("SENTINEL-SAVED-9d2", KeePassXcVault.StringValue(KeePassXcVault.Entry(export, "github.com"), "Password"));
        Assert.Single(KeePassXcVault.Entry(export, "github.com").Element("CustomData")!.Elements("Item"), data => data.Element("Key")!.Value == "keypaste.browser-any-page");
        Assert.Single(KeePassXcVault.Entry(export, "shop.example").Element("CustomData")!.Elements("Item"), data => data.Element("Key")!.Value == "keypaste.browser-draft");

        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", "github.com");
        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", "shop.example");

        using (var vault = file.Open())
        {
            Assert.True(vault.ReadAnyPageOnDomain(saved));
            Assert.Equal(SavedRead.Current, vault.ReadSavedBrowserItems(out var items));
            Assert.True(items!.Single(item => item.Name.Uuid == draft.Uuid).IsDraft);
            Assert.False(items!.Single(item => item.Name.Uuid == saved.Uuid).IsDraft);
        }
    }
}
