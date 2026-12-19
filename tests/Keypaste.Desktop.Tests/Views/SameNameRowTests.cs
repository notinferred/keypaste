using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>What the list draws to tell two items of one title apart.</summary>
[Trait("Level", "UI")]
public sealed class SameNameRowTests
{
    [Fact]
    public Task Items_sharing_a_title_are_told_apart_by_their_second_line_alone() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var mail = shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.Name == "RowSecondLine" && block.IsEffectivelyVisible && block.DataContext is EntryRow { Title: "Mail" })
            .Select(line => line.Text);

        Assert.Equal(["alice@example.test", "bob@example.test"], mail.Order());
        Assert.Equal(2, shell.Window.GetVisualDescendants().OfType<TextBlock>().Count(block => block.IsEffectivelyVisible && block.Text is "alice@example.test" or "bob@example.test"));
    });

    [Fact]
    public Task The_username_cell_holds_the_whole_username_in_its_tooltip() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var cell = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "alice@example.test" && block.IsEffectivelyVisible);

        Assert.Equal("alice@example.test", ToolTip.GetTip(cell));
    });

    /// <summary>
    /// Accounts on one site under one title, kept in two folders, are two rows of All items told apart by their usernames (A11), though their
    /// folders give them different names; nothing else in the row names the folder.
    /// </summary>
    [Fact]
    public Task Items_sharing_a_title_in_two_folders_are_told_apart_in_the_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "github.com", Username = "sam@northwind.test", Url = "https://github.com", GroupPath = "CV" });
            vault.AddEntry(new VaultEntry { Title = "github.com", Username = "deploy@acme.test", Url = "https://github.com" });
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var github = shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.Name == "RowSecondLine" && block.IsEffectivelyVisible && block.DataContext is EntryRow { Title: "github.com" })
            .Select(line => line.Text);

        Assert.Equal(["deploy@acme.test", "sam@northwind.test"], github.Order(StringComparer.Ordinal));
        Assert.All(shell.Shell.EntriesInView!.Rows.Where(row => row.Title == "github.com"), row => Assert.False(row.SharesItsName));
    });

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "Mail", Username = "alice@example.test", GroupPath = "services" });
        vault.AddEntry(new VaultEntry { Title = "Mail", Username = "bob@example.test", GroupPath = "services" });
        vault.AddEntry(new VaultEntry { Title = "Forum", Username = "carol@example.test", GroupPath = "services" });
    }

}
