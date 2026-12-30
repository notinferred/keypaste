using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Search;

/// <summary>The search suggests the projects and environments a word names, beside the items it finds, and opens the one chosen.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ProjectsInSearchTests
{
    private const string _hidden = "zebra-hidden-value";

    private static void Seed(Vault vault)
    {
        new EnvStore(vault).Set("shopfront", "dev", "SITE_KEY", _hidden);
        new EnvStore(vault).Set("shopfront", "staging", "SITE_KEY", "made-up");
        new EnvStore(vault).Set("mobile-api", "staging", "API_URL", "made-up");
        vault.AddEntry(new VaultEntry { Title = "Shopping list", Username = "sam", Password = "made-up" });
    }

    [Fact]
    public Task A_project_is_suggested_beside_items_and_opens_when_chosen() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-project-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.Text = "shop";
        var project = Assert.Single(bar.Suggestions, row => row.Kind == SuggestionKind.Project);
        Assert.Equal(("shopfront", "Project", "box", true, "shopfront, Project"), (project.Text, project.Detail, project.Icon, project.IsMono, project.ToString()));
        Assert.Equal([new TextSpan(0, 4)], project.TextMarks);
        Assert.Contains(bar.Suggestions, row => row.Kind == SuggestionKind.Item && row.Text == "Shopping list");
        Assert.DoesNotContain(bar.Suggestions, row => row.Kind == SuggestionKind.Environment);

        bar.ChooseCommand.Execute(project);
        shell.Settle();
        Assert.Equal("shopfront", Open(shell)?.Name);
        Assert.Empty(bar.Text);
    });

    /// <summary>An environment is found by its own name, alone or with its project's, and opens on it alone.</summary>
    [Fact]
    public Task An_environment_is_suggested_by_its_name_and_opens_alone() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-stage-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.Text = "stag";
        Assert.Equal(["mobile-api › staging", "shopfront › staging"], bar.Suggestions.Where(row => row.Kind == SuggestionKind.Environment).Select(row => row.Text).Order(StringComparer.Ordinal));

        bar.Text = "shop staging";
        var stage = Assert.Single(bar.Suggestions, row => row.Kind == SuggestionKind.Environment);
        Assert.Equal(("shopfront › staging", "Environment"), (stage.Text, stage.Detail));
        Assert.Equal([new TextSpan(0, 4), new TextSpan(12, 7)], stage.TextMarks);

        bar.ChooseCommand.Execute(stage);
        shell.Settle();
        Assert.Equal(("shopfront", "staging"), (Open(shell)?.Name, Open(shell)?.Table.InView));
    });

    /// <summary>However many projects share an environment's name, items keep their place in the menu.</summary>
    [Fact]
    public Task A_name_every_project_uses_leaves_room_for_items() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-many-", vault =>
        {
            for (var at = 0; at < 12; at++)
            {
                new EnvStore(vault).Set($"app-{at}", "staging", "PORT", "80");
            }

            vault.AddEntry(new VaultEntry { Title = "staging console", Password = "made-up" });
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Text = "staging";

        Assert.Equal(3, shell.Shell.SearchBar.Suggestions.Count(row => row.Kind == SuggestionKind.Environment));
        Assert.Contains(shell.Shell.SearchBar.Suggestions, row => row.Kind == SuggestionKind.Item && row.Text == "staging console");
    });

    /// <summary>A value is never what finds a project, and no row holds one.</summary>
    [Fact]
    public Task A_hidden_value_finds_no_project_and_is_in_no_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-hidden-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.Text = "zebra";
        Assert.DoesNotContain(bar.Suggestions, row => row.Kind is SuggestionKind.Project or SuggestionKind.Environment or SuggestionKind.Item);

        bar.Text = "shopfront";
        Assert.DoesNotContain(_hidden, string.Join('\n', bar.Suggestions), StringComparison.Ordinal);
    });

    /// <summary>Searching every vault finds each one's projects and says whose each is; one that locks takes its own with it.</summary>
    [Fact]
    public Task Every_open_vaults_projects_are_found_and_none_of_a_locked_one() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        var bar = shell.Shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.ThisVault);
        bar.Text = "billing";
        Assert.Equal(["Project"], Projects(bar).Select(row => row.Detail));

        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        Assert.Equal(["Project · acme", "Project · vault"], Projects(bar).Select(row => row.Detail).Order(StringComparer.Ordinal));
        Assert.Contains(Projects(bar), row => row.IsSameAs(Projects(bar)[0]));
        Assert.False(Projects(bar)[0].IsSameAs(Projects(bar)[1]));

        bar.ChooseCommand.Execute(Projects(bar).Single(row => row.Detail.EndsWith("vault", StringComparison.Ordinal)));
        shell.Settle();
        Assert.Equal(("billing", "vault"), (Open(shell)?.Name, shell.Shell.VaultTitle));

        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        bar.Text = "billing";
        var acmes = Projects(bar).Single(row => row.Detail.EndsWith("acme", StringComparison.Ordinal));
        shell.Shell.Vaults!.LockAlone(acme);
        bar.ChooseCommand.Execute(acmes);
        shell.Settle();
        Assert.Equal("vault", shell.Shell.VaultTitle);

        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();
        bar.Text = "billin";
        Assert.DoesNotContain(Projects(bar), row => row.Detail.EndsWith("acme", StringComparison.Ordinal));
        bar.Text = "shop";
        Assert.Empty(Projects(bar));
        return Task.CompletedTask;
    });

    /// <summary>The open dropdown lets go of a vault's projects and environments as it locks, with nothing typed or pressed.</summary>
    [Fact]
    public Task An_open_dropdown_drops_a_vaults_projects_as_it_locks() => ImportWithTwoVaultsTests.WithAcmeInView((shell, acme, _) =>
    {
        shell.Shell.ShowVaultOf(shell.Session);
        shell.Settle();
        shell.Named<TextBox>("TitleSearch").Focus(NavigationMethod.Pointer);
        RenderedShell.Drain();
        var bar = shell.Shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        bar.Text = "shop";
        Assert.True(bar.IsDropdownOpen);
        Assert.Equal("Project · acme", Assert.Single(Projects(bar)).Detail);

        shell.Shell.Vaults!.LockAlone(acme);
        shell.Clock.Advance(TimeSpan.FromSeconds(1));
        shell.Settle();

        Assert.True(bar.IsFocused);
        Assert.Equal("shop", bar.Text);
        Assert.DoesNotContain(bar.Suggestions, row => row.Kind is SuggestionKind.Project or SuggestionKind.Environment);
        return Task.CompletedTask;
    });

    private static List<SearchSuggestion> Projects(SearchBarViewModel bar) => [.. bar.Suggestions.Where(row => row.Kind == SuggestionKind.Project)];

    private static EnvProjectViewModel? Open(RenderedShell shell) => (shell.Shell.Content as EnvSetsViewModel)?.OpenProject;
}
