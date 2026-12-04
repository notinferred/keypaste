using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// What the generator keeps in a vault, KeePassXC keeps through its own save and ignores: an item's remembered settings in
/// its custom data, and the generator history as ordinary entries whose values stay protected (T-71). Runs where
/// keepassxc-cli is installed, which CI requires.
/// </summary>
[Trait("Level", "Process")]
public sealed class GeneratorTests
{
    private const string _group = "work";
    private const string _value = "SENTINEL-GENERATED-4c1e";

    [Fact]
    public void KeePassXC_keeps_an_item_s_settings_and_the_generator_history_through_its_own_save()
    {
        using var file = new KeePassXcVault();
        var item = new EntryName(_group, "github");
        var settings = SecretRecipe.For(new PasswordRecipe
        {
            Length = 24,
            Alphabet = PasswordAlphabet.Default,
            SymbolSet = "!@#",
            MinimumDigits = 3,
        });
        string id;
        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry { GroupPath = _group, Title = "github", Password = "old" });
            Assert.True(vault.RememberGeneratorSettings(item, settings));
            using var generated = new SecretBuffer();
            generated.Append(_value);
            id = vault.KeepGenerated(generated, vault.EntryUuid(item));
            vault.Save();
        }

        var export = file.Current();
        var entry = KeePassXcVault.Entry(export, "github");
        Assert.Single(entry.Element("CustomData")!.Elements("Item"), data => data.Element("Key")!.Value == "keypaste.generator-settings");
        var kept = Assert.Single(export.Descendants("Entry"), candidate => KeePassXcVault.StringValue(candidate, "Password") == _value);
        Assert.True(KeePassXcVault.IsProtected(kept, "Password"));

        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", $"{_group}/github");

        using (var vault = file.Open())
        {
            Assert.Equal(settings, vault.ReadGeneratorSettings(item));
            Assert.Equal(_value, Value(vault.ReadGenerated(id)));
            Assert.Equal(vault.EntryUuid(item), Assert.Single(vault.ReadGeneratorHistory()).ItemUuid);
        }
    }

    private static string? Value(SecretBuffer? kept)
    {
        using (kept)
        {
            return kept is null ? null : new string(kept.Value);
        }
    }
}
