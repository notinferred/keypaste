using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What is said of a field stays with it when an earlier version of its item comes back.</summary>
[Trait("Level", "Integration")]
public sealed class RestoredFieldNameTests : IDisposable
{
    private static readonly Who _agent = Who.Agent("claude-code");
    private static readonly EntryName _login = new("Work/AWS", "console");
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-restored-names-").FullName;
    private readonly Vault _vault;

    public RestoredFieldNameTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title, Password = "login" });
        Edit(new(null, "KEY", "k"), new(null, "ZONE", "z"));
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_version_from_before_the_rename(bool traded)
    {
        Edit(traded ? [new("KEY", "ZONE"), new("ZONE", "KEY")] : [new("KEY", "TOKEN")]);
        var kept = Said(traded ? "ZONE" : "TOKEN");
        Assert.Equal(AccessRule.Block, Of(_vault, kept, traded ? "ZONE" : "TOKEN"));
        Assert.True(_vault.RestoreRevision(_login, 0));
        Assert.Equal(AccessRule.Block, Of(_vault, kept, "KEY"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_version_without_the_items_own_data(bool traded)
    {
        var kept = Said("KEY");
        Edit(traded ? [new("KEY", "ZONE"), new("ZONE", "KEY")] : [new("KEY", "TOKEN")]);
        var name = traded ? "ZONE" : "TOKEN";
        Assert.Equal(AccessRule.Block, Of(_vault, kept, name));

        using var again = Elsewhere(entry =>
        {
            entry.CreateBackup(null);
            var version = entry.History.GetAt(entry.History.UCount - 1);
            version.CustomData.Select(item => item.Key).ToList().ForEach(key => version.CustomData.Remove(key));
            entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "later"));
        });
        Assert.Equal(AccessRule.Block, Of(again, kept, name));
        Assert.True(again.RestoreRevision(_login, 0));
        Assert.Equal(AccessRule.Block, Of(again, kept, name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Names_kept_in_another_form(bool traded)
    {
        var kept = Said("KEY");
        Edit(traded ? [new("KEY", "ZONE"), new("ZONE", "KEY")] : [new("KEY", "TOKEN")]);

        using var again = Elsewhere(entry => entry.CustomData.Set("keypaste.former-names", "[1]"));
        Assert.NotEqual(AccessRule.Allow, Of(again, kept, traded ? "ZONE" : "TOKEN"));
        Assert.Equal(ItemEditOutcome.Edited, again.EditItem(_login, new ItemEdit { Fields = [new(null, "MORE", "m")] }).Outcome);
        again.Save();
        Assert.Equal("[1]", ForeignEdit.Read(again.Path, EnvStoreTests.MasterPassword, database => Entry(database).CustomData.Get("keypaste.former-names")));
    }

    private VaultIdentity Identity => VaultIdentity.Of(_directory, _vault.Path);

    private void Edit(params FieldEdit[] fields) => Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_login, new ItemEdit { Fields = fields }).Outcome);

    private string Item => _vault.EntryUuid(_login)!.ToLowerInvariant();

    private AccessSentences Said(string field)
    {
        AccessSentence yes = new("yes", _agent, AccessActions.Read, new AccessPlace { Vault = "vault" }, null, AccessRule.Allow);
        var sentences = AccessMaps.Over([AccessMaps.Known(_vault, "vault", Identity)], [yes]);
        return LinkedAccess.Read(_vault, Identity, sentences)
            .With(new AccessSentence("never", _agent, AccessActions.Read, new AccessPlace { Vault = "vault", Item = Item, Field = field }, null, AccessRule.Block));
    }

    private AccessRule Of(Vault vault, AccessSentences sentences, string field) =>
        LinkedAccess.Read(vault, Identity, sentences).Request(_agent, AccessActions.Read, Item, field, new RuledType(FieldType.Text))!.Decide(default).Answer;

    private Vault Elsewhere(Action<PwEntry> edit)
    {
        _vault.Save();
        var path = Path.Combine(_directory, "elsewhere.kdbx");
        File.Copy(_vault.Path, path);
        ForeignEdit.InFile(path, EnvStoreTests.MasterPassword, database => edit(Entry(database)));
        return ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
    }

    private static PwEntry Entry(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _login.Title);
}
