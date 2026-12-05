using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Finding an entry by something about it, and the fields that are not something about it.
/// </summary>
/// <remarks>
/// <para>
/// Half of this file is negative. <see cref="Vault.Search"/> exists so that a front end never has
/// to hold a username in order to match one, and the value of that is entirely in what it will not
/// compare: a password, a note, and any protected field somebody else's client wrote. A search that
/// matched a note would let anyone at an unlocked vault confirm a recovery code by typing it,
/// without ever selecting the entry that holds it — and notes are where recovery codes go.
/// </para>
/// <para>
/// The positive assertions come first in each test so a negative sweep can never pass because the
/// query found nothing at all.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultSearchTests : IDisposable
{
    internal const string MasterPassword = "correct horse battery staple";

    private readonly string _directory;

    public VaultSearchTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-search-tests-").FullName;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void ATitleIsMatched()
    {
        using var vault = Seeded();

        var match = Assert.Single(vault.Search("PROD_DB"));

        Assert.Equal(new EntryName("servers", "PROD_DB"), match.Name);
        Assert.Equal(MatchedFields.Title, match.Fields);
    }

    [Fact]
    public void AGroupPathIsMatched()
    {
        using var vault = Seeded();

        var names = vault.Search("servers").Select(match => match.Name.Title).ToList();

        Assert.Contains("PROD_DB", names);
        Assert.All(vault.Search("servers"), match => Assert.True(match.Fields.HasFlag(MatchedFields.GroupPath)));
    }

    [Fact]
    public void AUsernameIsMatched()
    {
        using var vault = Seeded();

        var match = Assert.Single(vault.Search("dba@example.test"));

        Assert.Equal(new EntryName("servers", "PROD_DB"), match.Name);
        Assert.Equal(MatchedFields.Username, match.Fields);
    }

    [Fact]
    public void AUrlIsMatched()
    {
        using var vault = Seeded();

        var match = Assert.Single(vault.Search("db.example.test"));

        Assert.Equal(new EntryName("servers", "PROD_DB"), match.Name);
        Assert.Equal(MatchedFields.Url, match.Fields);
    }

    /// <summary>A tag is matched by any part of it, so <c>prod</c> finds an item in a production environment, and the match names the tag.</summary>
    [Fact]
    public void ATagIsMatchedByAnyPartOfIt_AndNamed()
    {
        using var vault = Seeded();
        var token = new EntryName("env/billing", "TOKEN");
        Assert.True(vault.AddTag(token, "env:billing:prod"));
        Assert.True(vault.AddTag(token, "finance"));

        var match = Assert.Single(vault.Search("prod"), m => m.Name == token);

        Assert.Equal(MatchedFields.Tag, match.Fields);
        Assert.Equal(["env:billing:prod"], match.Tags);

        var cased = Assert.Single(vault.Search("FINANCE"));
        Assert.Equal(token, cased.Name);
        Assert.Equal(["finance"], cased.Tags);
    }

    /// <summary><c>tag:</c> asks for the whole tag, as the search bar completes it, so <c>tag:work</c> finds an item tagged Work and not one tagged workshop.</summary>
    [Fact]
    public void ATagQueryFindsTheWholeTagInAnyCase_AndNamesIt()
    {
        using var vault = Seeded();
        var token = new EntryName("env/billing", "TOKEN");
        var db = new EntryName("servers", "PROD_DB");
        Assert.True(vault.AddTag(token, "Work"));
        Assert.True(vault.AddTag(db, "workshop"));

        var match = Assert.Single(vault.Search("tag:work"));

        Assert.Equal(token, match.Name);
        Assert.Equal(MatchedFields.Tag, match.Fields);
        Assert.Equal(["Work"], match.Tags);
        Assert.NotNull(match.Uuid);
        Assert.Equal(db, Assert.Single(vault.Search(" TAG: Workshop ")).Name);
        Assert.Empty(vault.Search("tag:"));
    }

    [Fact]
    public void AMatchOnAnythingButATag_NamesNoTag()
    {
        using var vault = Seeded();
        Assert.True(vault.AddTag(new EntryName("servers", "PROD_DB"), "finance"));

        var match = Assert.Single(vault.Search("dba@example.test"));

        Assert.Equal(MatchedFields.Username, match.Fields);
        Assert.Empty(match.Tags);
        Assert.All(vault.Search(string.Empty), every => Assert.Empty(every.Tags));
    }

    /// <summary>Words are found separately, each in any field, so a title word and a group word together find the item.</summary>
    [Fact]
    public void EachWordIsFoundSeparately_AndAllMustBe()
    {
        using var vault = Seeded();

        var match = Assert.Single(vault.Search("servers prod"));

        Assert.Equal(new EntryName("servers", "PROD_DB"), match.Name);
        Assert.Equal(MatchedFields.Title | MatchedFields.GroupPath, match.Fields);
        Assert.Empty(vault.Search("servers billing"));
    }

    /// <summary>A match's score orders a title above a group, and its marks say where each word lies, the website's host within the whole address.</summary>
    [Fact]
    public void AMatchCarriesItsScoreAndWhereItsWordsLie()
    {
        using var vault = Seeded();
        vault.AddEntry(new VaultEntry { Title = "Billing", Password = "p", GroupPath = "token" });

        var matches = vault.Search("token");
        var title = Assert.Single(matches, match => match.Name.Title == "TOKEN");
        var group = Assert.Single(matches, match => match.Name.Title == "Billing");
        Assert.True(title.Score > group.Score);
        Assert.Equal([new TextSpan(0, 5)], Assert.Single(title.Marks).Spans);

        var url = Assert.Single(Assert.Single(vault.Search("example admin")).Marks, mark => mark.Field == MatchedFields.Url);
        Assert.Equal([new TextSpan(11, 7), new TextSpan(24, 5)], url.Spans);
        Assert.All(vault.Search(string.Empty), every => Assert.Equal((0, 0), (every.Score, every.Marks.Count)));
    }

    /// <summary>
    /// The load-bearing negative. The value is in the vault, and nothing finds it.
    /// </summary>
    [Fact]
    public void APasswordIsNotMatched()
    {
        using var vault = Seeded();

        // The positive control: the entry holding it is findable by something else.
        Assert.NotEmpty(vault.Search("PROD_DB"));

        Assert.Empty(vault.Search("hunter2-secret-value"));
        Assert.Empty(vault.Search("PROD_DB hunter2-secret-value"));
    }

    /// <summary>
    /// Notes are where a recovery code goes, so they are not a field a query may confirm.
    /// </summary>
    [Fact]
    public void ANoteIsNotMatched()
    {
        using var vault = Seeded();

        Assert.NotEmpty(vault.Search("PROD_DB"));

        Assert.Empty(vault.Search("recovery-code-in-the-notes"));
        Assert.Empty(vault.Search("servers recovery-code-in-the-notes"));
    }

    [Fact]
    public void AProtectedCustomFieldIsNotMatched()
    {
        var path = NewVaultPath();

        using (var vault = Seeded(path))
        {
            vault.SetFields(new EntryName("servers", "PROD_DB"), [new FieldWrite("Recovery code", "custom-field-secret")]);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, MasterPassword);

        Assert.NotEmpty(reopened.Search("PROD_DB"));
        Assert.Empty(reopened.Search("custom-field-secret"));
    }

    [Fact]
    public void AnEntryMatchingSeveralFieldsReportsAllOfThem()
    {
        using var vault = Seeded();

        var match = Assert.Single(vault.Search("example"), m => m.Name.Title == "PROD_DB");

        Assert.Equal(MatchedFields.Username | MatchedFields.Url, match.Fields);
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        using var vault = Seeded();

        Assert.NotEmpty(vault.Search("prod_db"));
        Assert.NotEmpty(vault.Search("PROD_db"));
    }

    /// <summary>
    /// A recycled entry is not in the vault as far as every other reader is concerned, and a search
    /// that found one would put a deleted name back on screen.
    /// </summary>
    [Fact]
    public void ARecycledEntryIsNotFound()
    {
        using var vault = Seeded();

        Assert.NotEmpty(vault.Search("PROD_DB"));
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("servers", "PROD_DB")));

        Assert.Empty(vault.Search("PROD_DB"));
        Assert.Empty(vault.Search("dba@example.test"));
    }

    /// <summary>
    /// An empty query is every entry and no claim about any field, so a caller can use one method
    /// for a filtered list and an unfiltered one.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyQueryIsEveryEntryAndNoMatchedField(string query)
    {
        using var vault = Seeded();

        var matches = vault.Search(query);

        Assert.Equal(vault.ReadEntries().Count, matches.Count);
        Assert.All(matches, match => Assert.Equal(MatchedFields.None, match.Fields));
    }

    [Fact]
    public void AQueryNothingHoldsFindsNothing()
    {
        using var vault = Seeded();

        Assert.Empty(vault.Search("no-entry-has-this"));
    }

    /// <summary>
    /// A username box suggests what the vault already uses, so the list holds usernames alone, each with how many live items hold it:
    /// never a password, a note or a deleted or reserved item's.
    /// </summary>
    [Fact]
    public void UsernamesAreEachLiveUsernameOnceWithItsUsesAndNothingElse()
    {
        using var vault = Seeded();
        vault.AddEntry(new VaultEntry { Title = "Mail", Username = "dba@example.test", Password = "another-secret", GroupPath = "personal" });
        vault.AddEntry(new VaultEntry { Title = "Old", Username = "gone@example.test", Password = "p", GroupPath = "servers" });
        vault.AddEntry(new VaultEntry { Title = "token", Username = "reserved-user", Password = "p", GroupPath = ReservedGroups.Tokens });
        vault.AddEntry(new VaultEntry { Title = "Spaces", Username = "  ", Password = "p" });
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("servers", "Old")));

        var uses = vault.ReadUsernameUses();

        Assert.Equal(new Dictionary<string, int> { ["dba@example.test"] = 2 }, uses);
        Assert.DoesNotContain(uses.Keys, username => username.Contains("secret", StringComparison.Ordinal) || username.Contains("recovery", StringComparison.Ordinal));
    }

    private Vault Seeded() => Seeded(NewVaultPath());

    private static Vault Seeded(string path)
    {
        var vault = ClaimedVault.Create(path, MasterPassword);

        vault.AddEntry(new VaultEntry
        {
            Title = "PROD_DB",
            Username = "dba@example.test",
            Password = "hunter2-secret-value",
            Url = "https://db.example.test/admin",
            Notes = "recovery-code-in-the-notes",
            GroupPath = "servers",
        });

        vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "p", GroupPath = "env/billing" });

        vault.Save();
        return vault;
    }

    private string NewVaultPath() =>
        System.IO.Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
}
