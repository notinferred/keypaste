using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Search;

/// <summary>Items' search finds words separately and puts its best matches by Core's score in Top results, the rest in the list's own order.</summary>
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
    public void Words_are_found_separately_and_Top_results_follow_the_score()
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
        Assert.Equal(["GitHub", "GitHub Actions", "Mygithub mirror"], top.Select(row => row.Title));
    }
}
