using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>An item with no title shows its site without the scheme, else its username, in the list and its header; search finds it by either, and it stays unnamed.</summary>
[Trait("Level", "Integration")]
public sealed class UnnamedItemsTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;

    public UnnamedItemsTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-unnamed-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = string.Empty, Username = "sam@northwind.dev", Password = "site-password", Url = "https://northwind.dev/login", GroupPath = "sites" });
        vault.AddEntry(new VaultEntry { Title = string.Empty, Username = "router-admin", Password = "router-password", GroupPath = "home" });
        vault.AddEntry(new VaultEntry { Title = string.Empty, Password = "bare-password", GroupPath = "bare" });
        vault.AddEntry(new VaultEntry { Title = "github", Username = "sam", Password = "github-password", Url = "https://github.com" });
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_list_and_the_header_show_its_site_else_its_username_muted_and_the_title_stays_empty()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var rows = context.Entries.Rows;

        var site = rows.Single(row => row.GroupPath == "sites");
        var router = rows.Single(row => row.GroupPath == "home");
        var bare = rows.Single(row => row.GroupPath == "bare");
        var github = rows.Single(row => row.Title == "github");

        Assert.Equal(("northwind.dev", true), (site.DisplayTitle, site.IsUnnamed));
        Assert.Equal(("router-admin", true), (router.DisplayTitle, router.IsUnnamed));
        Assert.Equal((EntryNameSanitizer.Placeholder, true), (bare.DisplayTitle, bare.IsUnnamed));
        Assert.Equal(("github", false), (github.DisplayTitle, github.IsUnnamed));

        var detail = context.Open(site.Name);
        Assert.Equal(("northwind.dev", true), (detail.DisplayTitle, detail.IsUnnamed));
        Assert.Equal(string.Empty, context.Vault.ReadEntries().Single(entry => entry.GroupPath == "sites").Title);
    }

    [Theory]
    [InlineData("northwind")]
    [InlineData("sam@northwind")]
    [InlineData("router-admin")]
    public void Search_finds_it_by_its_site_or_its_username(string query)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);

        context.Entries.Search = query;

        Assert.Contains(context.Entries.Rows, row => row.IsUnnamed);
        Assert.DoesNotContain(context.Entries.Rows, row => row.Title == "github");
    }
}
