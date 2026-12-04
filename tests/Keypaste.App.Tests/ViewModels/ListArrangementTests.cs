using Keypaste.App.ViewModels;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

/// <summary>
/// How Items' list is arranged, as Outlook arranges mail: sections by date, folder, kind or website, each folding away; accounts on one site
/// folded into one row; and the switch of kinds. Each only shows: nothing here moves an item or reads a value.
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
            ListSection section => $"[{section.Title}]",
            SiteRow site => $"<{site.Site} {site.Rows.Count}>",
            EntryRow entry => entries.IsUnderSite(entry) ? $"  {entry.Title}" : entry.Title,
            _ => throw new InvalidOperationException(row.GetType().Name),
        }),
    ];

    [Fact]
    public void The_list_starts_in_date_sections_with_accounts_on_one_site_folded_into_one_row()
    {
        using var screens = New();
        var entries = screens.Entries;

        Assert.Equal(ListGrouping.Date, entries.Grouping);
        var drawn = Drawn(entries);
        Assert.Equal("[Today]", drawn[0]);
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
        var today = entries.ListedRows.OfType<ListSection>().Single();
        Assert.Equal(4, today.Count);

        entries.ToggleSectionCommand.Execute(today);

        Assert.Equal(["[Today]"], Drawn(entries));
        Assert.True(entries.ListedRows.OfType<ListSection>().Single().IsCollapsed);

        screens.Vault.AddEntry(new VaultEntry { Title = "new one", Password = "d" });
        entries.Reload();

        Assert.Equal(["[Today]"], Drawn(entries));
        Assert.Equal(5, entries.Rows.Count);
    }

    [Fact]
    public void Choosing_an_item_hidden_by_a_fold_brings_it_into_view()
    {
        using var screens = New();
        var entries = screens.Entries;
        entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().Single());

        entries.Selected = entries.Rows.Single(row => row.Title == "gmail");

        var drawn = Drawn(entries);
        Assert.Contains("[Today]", drawn);
        Assert.Contains("  gmail", drawn);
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
    public void Group_by_website_sections_by_site_and_folds_nothing_further()
    {
        using var screens = New();
        var entries = screens.Entries;

        entries.GroupByCommand.Execute(ListGrouping.Website);

        var drawn = Drawn(entries);
        Assert.Equal(["[amazon.com]", "aws", "[google.com]"], drawn.Take(3));
        Assert.Equal(["gmail", "google work"], drawn.Skip(3).Take(2).Order(StringComparer.Ordinal));
        Assert.Equal(["[No website]", "wiki"], drawn.Skip(5));
        Assert.DoesNotContain(entries.ListedRows, row => row is SiteRow);
    }

    [Fact]
    public void Group_by_kind_and_by_none()
    {
        using var screens = New();
        var entries = screens.Entries;

        entries.GroupByCommand.Execute(ListGrouping.Kind);
        Assert.Equal([EntryKinds.Label(EntryKind.Login), EntryKinds.Label(EntryKind.Note)], entries.ListedRows.OfType<ListSection>().Select(section => section.Title).Order(StringComparer.Ordinal));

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
        Assert.Equal(["Group by", "Date", "Folder", "Kind", "Website", "None", "Sort by"], choices.Take(7).Select(choice => choice.Name));
        Assert.False(choices[0].IsChoice);
        Assert.Equal("check", choices.Single(choice => choice.Name == "Date").Mark);

        var folder = choices.Single(choice => choice.Name == "Folder");
        folder.Command!.Execute(folder.Parameter);

        Assert.Equal(ListGrouping.Folder, entries.Grouping);
        Assert.Equal("check", entries.OrderChoices.Single(choice => choice.Name == "Folder").Mark);
        Assert.Null(entries.OrderChoices.Single(choice => choice.Name == "Date").Mark);
    }

    [Fact]
    public void The_switch_of_kinds_narrows_a_place_of_every_kind_and_resets_with_the_place()
    {
        using var screens = New();
        var entries = screens.Entries;
        Assert.True(entries.ShowsKindSwitch);

        entries.SelectedKindChoice = EntriesViewModel.KindChoices.Single(choice => choice.Kind == KindShown.Other);
        Assert.Equal(["wiki"], entries.Rows.Select(row => row.Title));

        entries.SelectedKindChoice = EntriesViewModel.KindChoices.Single(choice => choice.Kind == KindShown.Logins);
        Assert.Equal(3, entries.Rows.Count);

        entries.Place = ItemPlace.Logins;
        Assert.False(entries.ShowsKindSwitch);
        Assert.Equal(KindShown.All, entries.SelectedKindChoice!.Kind);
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
        entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().Single());
        entries.Search = "g";

        foreach (var _ in entries.Rows)
        {
            entries.MoveChoice(1);
            Assert.Contains(entries.ListedRows, row => ReferenceEquals(row, entries.Selected));
        }

        Assert.NotEmpty(entries.Arrangement.Collapsed);
        Assert.Empty(entries.Arrangement.Expanded);

        entries.Search = string.Empty;

        Assert.Equal(["[Today]"], Drawn(entries));
    }

    /// <summary>With the switch on a kind the place lacks, the empty list says so, rather than that the vault is empty.</summary>
    [Fact]
    public void An_empty_kind_says_the_kind_is_empty()
    {
        using var screens = New();
        var entries = screens.Entries;

        entries.SelectedKindChoice = EntriesViewModel.KindChoices.Single(choice => choice.Kind == KindShown.ApiKeys);
        Assert.Empty(entries.Rows);
        Assert.Equal(Keypaste.App.Resources.Strings.NoApiKeysHere, entries.ListEmptyNote);

        Assert.True(screens.Vault.AddTag(new EntryName("Personal", "gmail"), ItemPlaces.FavoriteTag));
        entries.Reload();
        entries.Place = ItemPlace.Favorites;
        entries.SelectedKindChoice = EntriesViewModel.KindChoices.Single(choice => choice.Kind == KindShown.Other);
        Assert.Equal(Keypaste.App.Resources.Strings.NoOtherItemsHere, entries.ListEmptyNote);
    }

    /// <summary>A heading and a same-site row say whether they are folded, since a screen reader reads a row by its name.</summary>
    [Fact]
    public void A_heading_and_a_same_site_row_say_whether_they_are_folded()
    {
        using var screens = New();
        var entries = screens.Entries;

        Assert.Equal("Today, 4 items, open", entries.ListedRows.OfType<ListSection>().Single().ToString());
        Assert.Equal("google.com, 2 accounts, folded", entries.ListedRows.OfType<SiteRow>().Single().ToString());

        entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().Single());
        Assert.Equal("Today, 4 items, folded", entries.ListedRows.OfType<ListSection>().Single().ToString());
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
