using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Search;

/// <summary>
/// An item found by a value its page shows, everywhere the title bar's search reaches: the suggestions, every open vault, the filter form and a
/// saved search, each naming the field and none its value; and nowhere by a hidden value.
/// </summary>
[Trait("Level", "UI")]
public sealed class ShownSearchBarTests
{
    private const string _value = "north-7";

    private const string _hidden = "sentinel-hidden";

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "Router", GroupPath = "Work", Username = "admin", Password = _hidden + "-password" });
        Assert.True(vault.SetFields(new EntryName("Work", "Router"), [new FieldWrite("Region", _value, Protect: false, FieldType.Text), new FieldWrite("Pin", _hidden + "-pin", Protect: true, FieldType.Secret)]));
        vault.AddEntry(new VaultEntry { Title = "Old router", Password = "x" });
        Assert.True(vault.SetFields(new EntryName(string.Empty, "Old router"), [new FieldWrite("Region", _value, Protect: false, FieldType.Text)]));
        vault.Save();
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "Old router")));
    }

    private static void SeedSecond(Vault vault) =>
        Assert.True(vault.SetFields(new EntryName(string.Empty, "example"), [new FieldWrite("Site code", _value, Protect: false, FieldType.Text)]));

    private static List<SearchSuggestion> Items(SearchBarViewModel bar) =>
        [.. bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind == SuggestionKind.Item)];

    [Fact]
    public Task A_suggestion_names_the_field_whose_value_was_found_and_a_hidden_value_suggests_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-suggest-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        shell.Named<TextBox>("TitleSearch").Focus(NavigationMethod.Pointer);

        // The item in Trash holds the same value and isn't suggested.
        bar.Text = _value;
        RenderedShell.Drain();
        var found = Assert.Single(Items(bar));
        Assert.Equal(("Router", "admin · Region · in Work"), (found.Text, found.Detail));

        bar.Text = "regi";
        RenderedShell.Drain();
        found = Items(bar).Single(row => row.Text == "Router");
        Assert.Equal("admin · field Region · in Work", found.Detail);
        Assert.Equal(["Regi"], found.DetailMarks.Select(mark => found.Detail.Substring(mark.Start, mark.Length)));

        foreach (var query in new[] { _hidden, "router " + _hidden })
        {
            bar.Text = query;
            RenderedShell.Drain();
            Assert.Empty(Items(bar));
        }
    });

    /// <summary>Return in the dropdown can copy the first item's password, so it is the one the list puts first by what it is found by.</summary>
    [Fact]
    public Task An_item_found_by_names_alone_comes_before_one_partly_found_inside_in_the_suggestions_and_the_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-order-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "Vase", GroupPath = "Museum", Password = "c" });
            vault.AddEntry(new VaultEntry { Title = "North", Password = "a" });
            Assert.True(vault.SetFields(new EntryName(string.Empty, "North"), [new FieldWrite("Region", "seu-1", Protect: false, FieldType.Text)]));
            vault.AddEntry(new VaultEntry { Title = "Zeta", Url = "https://example.test/north/seu", Password = "b" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        shell.Named<TextBox>("TitleSearch").Focus(NavigationMethod.Pointer);

        bar.Text = "north seu";
        RenderedShell.Drain();
        Assert.Equal(["Zeta", "North"], Items(bar).Select(row => row.Text));
        var (names, inside) = (Items(bar)[0].Item!, Items(bar)[1].Item!);
        Assert.True(inside.IsFoundInside && inside.SearchScore > names.SearchScore, "the case no longer sets the score against the order");

        // The folder whose name holds the word being typed scores below North and still comes before it.
        Assert.Equal(["Museum", "Zeta", "North"], bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind is SuggestionKind.Item or SuggestionKind.Folder).Select(row => row.Text));

        bar.Run("north seu");
        RenderedShell.Drain();
        Assert.Equal(["Zeta", "North"], entries.Rows.Select(row => row.Title));
    });

    [Fact]
    public Task Every_open_vault_is_searched_by_what_its_items_show() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-vaults-", Seed, secondVault: "acme", seedSecond: SeedSecond);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.Run(_value);
        RenderedShell.Drain();
        Assert.Equal(["Router"], entries.Rows.Select(row => row.Title));

        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        bar.Run(_value);
        RenderedShell.Drain();

        // The list is built again to span the vaults.
        Assert.Equal([("example", "Site code"), ("Router", "Region")], Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows.Select(row => (row.Title, row.Why)).Order());
    });

    [Fact]
    public Task A_filter_left_open_drops_a_locked_vaults_choices_and_keeps_the_other_selection() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-filter-", secondVault: "acme", seedSecond: Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        bar.IsFilterOpen = true;
        bar.ShowsMoreOptions = true;
        bar.FormFolder = bar.FolderChoices.Single(choice => choice.Value == "Work");
        bar.FormField = bar.FieldChoices.Single(choice => choice.Value == "Region");
        RenderedShell.Drain();
        var folders = shell.Named<ComboBox>("FormFolder");
        var fields = shell.Named<ComboBox>("FormField");
        Assert.Equal("Work", Assert.IsType<FilterChoice>(folders.SelectedItem).Value);
        Assert.Equal("Region", Assert.IsType<FilterChoice>(fields.SelectedItem).Value);
        Assert.Contains(fields.Items.OfType<FilterChoice>(), choice => choice.Value == "Pin");

        var vaults = shell.Shell.Vaults!;
        vaults.LockAlone(vaults.All.Single(open => !ReferenceEquals(open.Session, shell.Session)));
        RenderedShell.Drain();

        Assert.True(folders.IsEffectivelyVisible && fields.IsEffectivelyVisible);
        Assert.DoesNotContain(folders.Items.OfType<FilterChoice>(), choice => choice.Value == "Work");
        Assert.DoesNotContain(fields.Items.OfType<FilterChoice>(), choice => choice.Value == "Pin");
        Assert.Equal("field:Region", bar.FormText());
        Assert.Equal(string.Empty, Assert.IsType<FilterChoice>(folders.SelectedItem).Value);
        Assert.Equal("Region", Assert.IsType<FilterChoice>(fields.SelectedItem).Value);
    });

    [Fact]
    public Task The_filter_forms_keywords_and_a_saved_search_find_it_too() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shown-saved-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.OpenFilter();
        bar.FormKeywords = _value;
        bar.ApplyFilterCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Equal(["Router"], entries.Rows.Select(row => row.Title));

        bar.OpenFilter();
        bar.SaveFilterCommand.Execute(null);
        var editor = Assert.IsType<SmartGroupEditor>(shell.Shell.SmartGroupEditor);
        editor.SaveCommand.Execute(null);
        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return shell.Shell.SmartGroupEditor is null;
            },
            TimeSpan.FromSeconds(20),
            "the saved search editor never closed on Save");

        var saved = Assert.Single(shell.Shell.SavedSearches);
        Assert.Equal(1, saved.Items);
    });
}
