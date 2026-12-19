using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// How Items' list is arranged: one list, or a section a folder, each folding away; and accounts on one site folded into one row. Each only
/// shows: nothing here moves an item or reads a value.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ListArrangementTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory;
    private readonly string _vaultPath;

    public ListArrangementTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-list-arrangement-").FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = "gmail", Username = "maya@gmail.com", Password = "a", Url = "https://mail.google.com", GroupPath = "Personal" });
        vault.AddEntry(new VaultEntry { Title = "google work", Username = "maya@acme.dev", Password = "b", Url = "https://accounts.google.com", GroupPath = "Work" });
        vault.AddEntry(new VaultEntry { Title = "aws", Username = "maya", Password = "c", Url = "https://console.aws.amazon.com", GroupPath = "Work/AWS" });
        vault.AddEntry(new VaultEntry { Title = "wiki", Notes = "read me" });
        vault.Save();
    }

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

    private UnlockedScreens New() => new(_vaultPath, _master);

    private static List<string> Drawn(EntriesViewModel entries) =>
    [
        .. entries.ListedRows.Select(row => row switch
        {
            ListSection section => section.IsProject ? $"[{UseText.ProjectSection(section.Title)}]" : $"[{section.Title}]",
            SiteRow site => $"<{site.Site} {site.Rows.Count}>",
            EntryRow entry => entries.IsUnderSite(entry) ? $"  {entry.Title}" : entry.Title,
            _ => throw new InvalidOperationException(row.GetType().Name),
        }),
    ];

    [Fact]
    public void The_list_starts_as_one_list_with_accounts_on_one_site_folded_into_one_row()
    {
        using var screens = New();
        var entries = screens.Entries;

        Assert.Equal(ListGrouping.None, entries.Grouping);
        var drawn = Drawn(entries);
        Assert.DoesNotContain(entries.ListedRows, row => row is ListSection);
        Assert.Contains("<google.com 2>", drawn);
        Assert.DoesNotContain("gmail", drawn);
        Assert.Contains("aws", drawn);
        Assert.Equal(4, entries.Rows.Count);
    }

    [Fact]
    public void A_same_site_row_unfolds_to_list_each_account_under_it_and_folds_back()
    {
        using var screens = New();
        var entries = screens.Entries;
        var site = entries.ListedRows.OfType<SiteRow>().Single();
        Assert.False(site.IsExpanded);
        Assert.Equal("maya@acme.dev, maya@gmail.com", string.Join(", ", site.Accounts.Split(", ").Order(StringComparer.Ordinal)));

        entries.ToggleSiteCommand.Execute(site);

        var drawn = Drawn(entries);
        var at = drawn.IndexOf("<google.com 2>");
        Assert.Equal(["  gmail", "  google work"], drawn.Skip(at + 1).Take(2).Order(StringComparer.Ordinal));

        entries.ToggleSiteCommand.Execute(entries.ListedRows.OfType<SiteRow>().Single());
        Assert.DoesNotContain("  gmail", Drawn(entries));
    }

    [Fact]
    public void A_section_folds_its_rows_away_and_stays_folded_as_the_list_is_read_again()
    {
        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        var personal = entries.ListedRows.OfType<ListSection>().First();
        Assert.Equal("Personal", personal.Title);

        entries.ToggleSectionCommand.Execute(personal);

        Assert.Equal(["[Personal]", "[Work]", "google work"], Drawn(entries).Take(3));
        Assert.True(entries.ListedRows.OfType<ListSection>().First().IsCollapsed);

        screens.Vault.AddEntry(new VaultEntry { Title = "new one", Password = "d", GroupPath = "Personal" });
        entries.Reload();

        Assert.Equal(["[Personal]", "[Work]"], Drawn(entries).Take(2));
        Assert.Equal(5, entries.Rows.Count);
    }

    [Fact]
    public void Choosing_an_item_hidden_by_a_fold_brings_it_into_view()
    {
        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().First());

        entries.Selected = entries.Rows.Single(row => row.Title == "gmail");

        var drawn = Drawn(entries);
        Assert.Equal(["[Personal]", "gmail"], drawn.Take(2));
        Assert.Contains(entries.ListedRows, row => ReferenceEquals(row, entries.Selected));
    }

    /// <summary>Recent, the list's own order, counts the person's own copy as a use: the item copied from comes first, before the items never used.</summary>
    [Fact]
    public void Recent_puts_the_item_the_person_copied_from_first()
    {
        using var screens = New();
        var entries = screens.Entries;
        Assert.NotEqual("wiki", entries.Rows[0].Title);

        Assert.True(screens.Vault.CountUse(new EntryName(string.Empty, "wiki"), DateTimeOffset.UtcNow.AddMinutes(5)));
        entries.Reload();

        Assert.Equal(new TableOrder(TableStates.Recent, Descending: true), entries.Table.Order);
        Assert.Equal("wiki", entries.Rows[0].Title);
    }

    /// <summary>Grouping again keeps the chosen item in view: one that lands in a folded same-site row opens it.</summary>
    [Fact]
    public void Grouping_again_keeps_the_chosen_item_in_view()
    {
        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        entries.Selected = entries.Rows.Single(row => row.Title == "gmail");

        entries.GroupByCommand.Execute(ListGrouping.None);

        Assert.Contains(entries.ListedRows, row => ReferenceEquals(row, entries.Selected));
    }

    [Fact]
    public void Group_by_folder_shows_each_group_path_as_one_folder_and_the_root_last()
    {
        using var screens = New();
        var entries = screens.Entries;

        entries.GroupByCommand.Execute(ListGrouping.Folder);

        Assert.Equal(["[Personal]", "gmail", "[Work]", "google work", "[Work / AWS]", "aws", "[No folder]", "wiki"], Drawn(entries));
    }

    [Fact]
    public void Group_by_none_after_folder_draws_no_section()
    {
        using var screens = New();
        var entries = screens.Entries;

        entries.GroupByCommand.Execute(ListGrouping.Folder);
        Assert.NotEmpty(entries.ListedRows.OfType<ListSection>());

        entries.GroupByCommand.Execute(ListGrouping.None);
        Assert.DoesNotContain(entries.ListedRows, row => row is ListSection);
        Assert.Contains("<google.com 2>", Drawn(entries));
    }

    [Fact]
    public void The_menu_marks_the_grouping_and_the_sort_in_force()
    {
        using var screens = New();
        var entries = screens.Entries;

        var choices = entries.OrderChoices;
        // Its groups split by lines, as A12 draws them.
        Assert.Equal(["Sort by", "Recent", "Name", "Kind", "Changed", "-", "Ascending", "Descending", "-", "Group by", "None", "Folder"], choices.Select(choice => choice.Name));
        Assert.False(choices[0].IsChoice);
        Assert.False(choices[9].IsChoice);
        Assert.Equal(["Recent", "Descending", "None"], choices.Where(choice => choice.Mark == "check").Select(choice => choice.Name));

        var folder = choices.Single(choice => choice.Name == "Folder");
        folder.Command!.Execute(folder.Parameter);

        Assert.Equal(ListGrouping.Folder, entries.Grouping);
        Assert.Equal("check", entries.OrderChoices.Single(choice => choice.Name == "Folder").Mark);
        Assert.Null(entries.OrderChoices.Single(choice => choice.Name == "None").Mark);

        var ascending = entries.OrderChoices.Single(choice => choice.Name == "Ascending");
        ascending.Command!.Execute(ascending.Parameter);
        Assert.Equal(["Recent", "Ascending", "Folder"], entries.OrderChoices.Where(choice => choice.Mark == "check").Select(choice => choice.Name));
    }

    /// <summary>Return chooses the first item the list draws and the arrows walk the drawn order, sections and same-site rows included, not the sort's flat order.</summary>
    [Fact]
    public void Return_and_the_arrows_choose_in_the_order_the_list_draws()
    {
        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);

        entries.ChooseFirstMatch();
        Assert.Equal("gmail", entries.Selected?.Title);

        entries.MoveChoice(1);
        Assert.Equal("google work", entries.Selected?.Title);
        entries.MoveChoice(1);
        Assert.Equal("aws", entries.Selected?.Title);
        entries.MoveChoice(-1);
        Assert.Equal("google work", entries.Selected?.Title);
    }

    /// <summary>Arrowing through a fold opens only what holds the choice, for as long as it holds it, and the person's folds come back when the search clears.</summary>
    [Fact]
    public void Choosing_through_folds_opens_only_what_holds_the_choice_and_clearing_the_search_folds_it_again()
    {
        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);

        foreach (var section in entries.ListedRows.OfType<ListSection>().ToList())
        {
            entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().Single(drawn => drawn.Key == section.Key));
        }

        var folded = Drawn(entries);
        entries.Search = "g";

        foreach (var _ in entries.Rows)
        {
            entries.MoveChoice(1);
            Assert.Contains(entries.ListedRows, row => ReferenceEquals(row, entries.Selected));
        }

        Assert.NotEmpty(entries.Arrangement.Collapsed);
        Assert.Empty(entries.Arrangement.Expanded);

        entries.Search = string.Empty;

        Assert.Equal(folded, Drawn(entries));
    }

    /// <summary>A heading and a same-site row say whether they are folded, since a screen reader reads a row by its name.</summary>
    [Fact]
    public void A_heading_and_a_same_site_row_say_whether_they_are_folded()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "gmail old", Username = "maya.old@gmail.com", Password = "e", Url = "https://mail.google.com", GroupPath = "Personal" });
            vault.Save();
        }

        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        var personal = entries.ListedRows.OfType<ListSection>().First();

        Assert.Equal("Personal, 2 items, open", personal.ToString());
        Assert.Equal("google.com, 2 accounts, folded", entries.ListedRows.OfType<SiteRow>().Single().ToString());

        entries.ToggleSectionCommand.Execute(personal);
        Assert.Equal("Personal, 2 items, folded", entries.ListedRows.OfType<ListSection>().First().ToString());
    }

    /// <summary>
    /// Under Group by Folder, a project's own group reads as the project's name marked as a project, a folder named like it keeps a section of its
    /// own, and keypaste's reserved groups never show.
    /// </summary>
    [Fact]
    public void A_projects_group_reads_as_the_project_beside_a_folder_of_its_name_and_reserved_groups_never_show()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "STRIPE_KEY", Password = "sk", GroupPath = EnvConvention.GroupPath("acme-api") });
            vault.AddEntry(new VaultEntry { Title = "runbook", Notes = "steps", GroupPath = "acme-api" });
            vault.Save();
        }

        using var screens = New();
        var entries = screens.Entries;
        entries.GroupByCommand.Execute(ListGrouping.Folder);

        var drawn = Drawn(entries);
        var project = $"[{UseText.ProjectSection("acme-api")}]";
        Assert.Equal("runbook", drawn[drawn.IndexOf("[acme-api]") + 1]);
        Assert.Equal("STRIPE_KEY", drawn[drawn.IndexOf(project) + 1]);
        var titles = entries.ListedRows.OfType<ListSection>().Select(section => section.Title).ToList();
        Assert.DoesNotContain(titles, title => title.StartsWith("env", StringComparison.Ordinal) || title.StartsWith(ReservedGroups.Root, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("env/acme-api", entries.Rows.Single(row => row.Title == "STRIPE_KEY").GroupPath);
    }
}
