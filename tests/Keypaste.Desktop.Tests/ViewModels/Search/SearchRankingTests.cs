using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Search;

/// <summary>Items' search finds words separately and puts the items titled as the whole search in Top results, the rest in the list's own order.</summary>
[Trait("Level", "Integration")]
public sealed class SearchRankingTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-search-ranking-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Repeated_titles_keep_their_ties_and_an_all_exact_list_keeps_its_original_order()
    {
        var path = Path.Combine(_directory, "vault.kdbx");
        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "North Desk", GroupPath = "East" });
            vault.AddEntry(new VaultEntry { Title = "NORTH DESK", GroupPath = "West" });
            vault.AddEntry(new VaultEntry { Title = "North Desk archive" });
            vault.AddEntry(new VaultEntry { Title = "North Desk notes" });
            Assert.True(vault.AddTag(new EntryName("East", "North Desk"), "active"));
            Assert.True(vault.AddTag(new EntryName("West", "NORTH DESK"), "active"));
            vault.Save();
        }

        using var screens = new UnlockedScreens(path, _master);
        var entries = screens.Entries;
        entries.Search = "  north   desk  ";
        var rows = entries.ListedRows;
        Assert.Equal(2, rows.OfType<ListSection>().Count());
        Assert.Equal(4, entries.Rows.Count);
        var exact = entries.Rows.Where(row => row.GroupPath is "East" or "West").ToList();
        Assert.Equal(2, exact.Count);
        Assert.Equal(exact.Select(row => row.Uuid), rows.OfType<EntryRow>().Take(2).Select(row => row.Uuid));
        Assert.Equal(entries.Rows.Except(exact).Select(row => row.Uuid), rows.OfType<EntryRow>().Skip(2).Select(row => row.Uuid));

        entries.Search = "north desk tag:active";
        Assert.Equal(2, entries.Rows.Count);
        Assert.Empty(entries.ListedRows.OfType<ListSection>());
        Assert.Equal(entries.Rows.Select(row => row.Uuid), entries.ListedRows.OfType<EntryRow>().Select(row => row.Uuid));

        entries.Search = "   ";
        Assert.False(entries.IsSearching);
    }

    [Fact]
    public void Words_are_found_separately_and_Top_results_hold_the_items_titled_as_the_search()
    {
        var path = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "Pipeline", GroupPath = "GitHub", Password = "a" });
            vault.AddEntry(new VaultEntry { Title = "Mygithub mirror", Password = "b" });
            vault.AddEntry(new VaultEntry { Title = "GitHub", GroupPath = "Prod", Password = "c" });
            vault.AddEntry(new VaultEntry { Title = "Login", Url = "https://github.com", Password = "d" });
            vault.AddEntry(new VaultEntry { Title = "GitHub Actions", GroupPath = "Staging", Password = "e" });
            vault.Save();
        }

        using var screens = new UnlockedScreens(path, _master);
        var entries = screens.Entries;

        entries.Search = "github prod";
        Assert.Equal(["GitHub"], entries.Rows.Select(row => row.Title));

        entries.Search = "github";
        var top = entries.ListedRows.SkipWhile(row => row is not ListSection { Title: "Top results" }).Skip(1).TakeWhile(row => row is not ListSection).OfType<EntryRow>();
        Assert.Equal(["GitHub"], top.Select(row => row.Title));
        var rest = entries.ListedRows.SkipWhile(row => row is not ListSection { Title: "All results" }).Skip(1).OfType<EntryRow>();
        Assert.Equal(entries.Rows.Where(row => row.Title != "GitHub").Select(row => row.Title), rest.Select(row => row.Title));
    }
}
