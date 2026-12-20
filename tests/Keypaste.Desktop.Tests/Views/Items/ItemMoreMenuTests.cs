using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>The item's ⋯ menu as 311 draws it: Import as variables… after Move to…, Share on the header's own button instead.</summary>
[Trait("Level", "UI")]
public sealed class ItemMoreMenuTests
{
    [Fact]
    public Task The_menu_lists_its_rows_and_imports_an_items_dotenv_text_as_variables() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-more-", vault => vault.AddEntry(new VaultEntry { Title = "settings.env", Notes = "PORT=8080\n" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        var (menu, _) = shell.OpenMenu("EntryMenu");
        var rows = Menus.Rows(menu).Where(row => row.IsVisible).ToList();
        Assert.Equal(
            [Strings.History, Strings.AddTag, Strings.Duplicate, Strings.MoveToEllipsis, Strings.ImportAsVariablesEllipsis, Strings.CopyReference, entries.Detail!.DeleteLabel],
            rows.Select(row => row.Header as string));
        Assert.DoesNotContain(rows, row => row.Header as string == Strings.Share);

        // github holds no .env text: the row stays in its place and can't run.
        Assert.False(rows.Single(row => row.Name == "ImportAsVariables").IsEffectivelyEnabled);
        menu.Hide();
        shell.Settle();

        entries.Selected = entries.Rows.Single(row => row.Title == "settings.env");
        RenderedShell.Drain();
        (menu, _) = shell.OpenMenu("EntryMenu");
        var import = Menus.Rows(menu).Single(row => row.Name == "ImportAsVariables");
        Assert.True(import.IsEffectivelyEnabled);
        import.Command!.Execute(null);
        menu.Hide();
        shell.Settle();

        // With no project yet, the import starts with New project, as Import .env does.
        Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
    });
}
