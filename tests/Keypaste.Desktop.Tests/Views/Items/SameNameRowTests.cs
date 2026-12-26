using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>What the list draws to tell two items of one title apart.</summary>
[Trait("Level", "UI")]
public sealed class SameNameRowTests
{
    [Fact]
    public Task Items_sharing_a_title_are_told_apart_by_the_line_under_their_name_alone() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var mail = shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.Name == "RowTell" && block.IsEffectivelyVisible && block.DataContext is EntryRow { Title: "Mail" })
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
            vault.AddEntry(new VaultEntry { Title = "gitlab.com", Username = "sam@northwind.test", Url = "https://gitlab.com" });
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var github = shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.Name == "RowTell" && block.IsEffectivelyVisible && block.DataContext is EntryRow { Title: "github.com" })
            .ToList();

        Assert.Equal(["deploy@acme.test", "sam@northwind.test"], github.Select(line => line.Text).Order(StringComparer.Ordinal));

        // Each on a line of its own under its name, where the name starts (A11).
        foreach (var tell in github)
        {
            var title = RowOf(tell).GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("row-title"));
            var under = tell.TranslatePoint(default, title)!.Value;
            Assert.True(under.Y >= title.Bounds.Height - 0.5, $"{tell.Text} is {under.Y:F1} under its name's top, inside its {title.Bounds.Height:F1}");
            Assert.Equal(0, under.X, 0.5);
        }

        // A row of two lines is the kit's 48 high: 6 over and under a 13 px name and a 12 px line, each 1.4 times its size, 1 apart.
        Assert.All(github, tell => Assert.Equal(48, RowOf(tell).Bounds.Height + 12, 1));
        Assert.All(shell.Shell.EntriesInView!.Rows.Where(row => row.Title == "github.com"), row => Assert.False(row.SharesItsName));

        // A row of one line keeps its name centred in it: the name's box as tall as its line, in the row's middle.
        var lone = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("row-title") && block.DataContext is EntryRow { Title: "gitlab.com" });
        var row = RowOf(lone);
        Assert.Equal(lone.TextLayout.Height, lone.Bounds.Height, 0.5);
        var middle = lone.TranslatePoint(new Point(0, lone.Bounds.Height / 2), row)!.Value.Y;
        Assert.Equal(row.Bounds.Height / 2, middle, 0.5);
    });

    private static Grid RowOf(Visual part) => part.GetVisualAncestors().OfType<Grid>().Single(grid => grid.Classes.Contains("item-row"));

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "Mail", Username = "alice@example.test", GroupPath = "services" });
        vault.AddEntry(new VaultEntry { Title = "Mail", Username = "bob@example.test", GroupPath = "services" });
        vault.AddEntry(new VaultEntry { Title = "Forum", Username = "carol@example.test", GroupPath = "services" });
    }

}
