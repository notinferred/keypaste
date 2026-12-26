using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// A project's own variables are in their project and in search, not in All items: what each list and count holds, what still opens one, and
/// what its page says, with a second vault open or locked beside the first.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectVariablesTests : IDisposable
{
    private static readonly EntryName _token = new("env/billing", "API_TOKEN");

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly OpenVaults _vaults;
    private readonly AppVaultSession _personal;
    private readonly AppVaultSession _acme;

    public ProjectVariablesTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = "gh-secret-8Jw3Nq5", GroupPath = "Work" });
            Assert.True(vault.AddTag(new EntryName("Work", "github"), "env:billing"));
            Set(vault, "billing", "dev", "API_TOKEN");
            Set(vault, "billing", "prod", "API_TOKEN");
            Set(vault, "billing", "dev", "DATABASE_URL");
            vault.Save();
        }

        using (var acme = ClaimedVault.Create(AcmePath, TempVault.Password))
        {
            Set(acme, "shop", "staging", "API_TOKEN");
            acme.Save();
        }

#pragma warning disable CA2000 // The open vaults own every session and authority made here.
        _vaults = new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home),
            (_, session) => new AppAuthority(session, approverOverride: null, () => new Tests.Session.NobodyToAsk()));
#pragma warning restore CA2000
        _personal = _vaults.InView.Session;
        _acme = _vaults.Add().Session;
        Unlock(_personal, _fixture.Path_);
    }

    private string AcmePath => Path.Combine(_fixture.Home, "acme.kdbx");

    public void Dispose()
    {
        _vaults.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void All_items_and_its_count_leave_variables_out_and_the_search_field_counts_them()
    {
        using var shell = Shell();
        var items = All(shell);

        Assert.Equal(["example", "github"], Titles(items));
        Assert.Equal("2", items.ListCount);
        Assert.Equal("2", Assert.IsType<PlaceRow>(shell.Place(ItemPlace.All)).Count);
        Assert.Equal(UseText.SearchItems(5), shell.SearchPlaceholder);
        Assert.Equal(UseText.SearchItems(5), shell.SearchBar.Placeholder);
    }

    [Fact]
    public void Search_finds_a_variable_and_names_its_stage_under_it()
    {
        using var shell = Shell();
        shell.SearchBar.Run("api_token");

        var items = Items(shell);
        Assert.Equal(["API_TOKEN: billing › dev", "API_TOKEN (2): billing › prod"], items.Rows.Select(row => $"{row.Title}: {row.BelowLine}").OrderByDescending(line => line.Contains("dev", StringComparison.Ordinal)));
        Assert.All(items.Rows, row => Assert.True(row.TellsBelow));
        Assert.All(items.Rows, row => Assert.Equal((Strings.Variable, "braces"), (row.KindLabel, row.Icon)));
        Assert.Contains("billing › dev", items.Rows.Single(row => row.Title == "API_TOKEN").ToString(), StringComparison.Ordinal);
        Assert.Equal("2", items.ListCount);

        // The project's name finds its variables too, and the row says it once.
        shell.SearchBar.Run("billing");
        var found = Items(shell).Rows.Single(row => row.Title == "DATABASE_URL");
        Assert.Equal("billing › dev", found.BelowLine);
    }

    [Fact]
    public void The_search_menu_suggests_a_variable_with_its_stage()
    {
        using var shell = Shell();
        shell.SearchBar.IsFocused = true;
        shell.SearchBar.Text = "database";

        var row = Assert.Single(shell.SearchBar.Suggestions, row => row.Kind == SuggestionKind.Item);
        Assert.Equal(("DATABASE_URL", "billing › dev"), (row.Text, row.Detail));

        shell.SearchBar.ChooseCommand.Execute(row);
        Assert.Equal("DATABASE_URL", Items(shell).Detail?.Title);
    }

    /// <summary>A variable's line keeps its stages and adds what else a search found it by, marked at its place there.</summary>
    [Fact]
    public void A_variable_found_by_a_tag_of_its_own_says_so_after_its_stages()
    {
        Write(_personal, vault => vault.AddTag(vault.ReadEntries().Where(entry => entry.Title == "DATABASE_URL").Select(EntryName.Of).Single(), "legacy"));
        using var shell = Shell();
        shell.SearchBar.Run("legacy");

        var found = Assert.Single(Items(shell).Rows);
        Assert.Equal("billing › dev · tag legacy", found.BelowLine);
        Assert.Equal(["legacy"], found.BelowLineMarks.Select(span => found.BelowLine.Substring(span.Start, span.Length)));
        Assert.Equal("DATABASE_URL (billing › dev)", found.SentenceName);
    }

    /// <summary>A variable's one field has its own name, which the row already draws as the title.</summary>
    [Fact]
    public void A_variable_found_by_its_value_says_its_name_once()
    {
        Write(_personal, vault =>
        {
            NotSecretKeys.Mark(vault, "billing", "HOST_NAME");
            return new EnvStore(vault).Set("billing", "dev", "HOST_NAME", "north-7", type: FieldType.Text).Refusal is null;
        });
        using var shell = Shell();
        shell.SearchBar.IsFocused = true;
        shell.SearchBar.Text = "north-7";

        var suggested = Assert.Single(shell.SearchBar.Suggestions, row => row.Kind == SuggestionKind.Item);
        Assert.Equal(("HOST_NAME", "billing › dev"), (suggested.Text, suggested.Detail));

        shell.SearchBar.Run("north-7");
        var found = Assert.Single(Items(shell).Rows);
        Assert.Equal(("HOST_NAME", "billing › dev", string.Empty), (found.DisplayTitle, found.BelowLine, found.Why));
        Assert.True(found.IsFoundInside);
        Assert.Equal(2, found.ToString().Split("HOST_NAME").Length);
    }

    /// <summary>With nothing typed the menu lists what was last used, a variable copied from among them.</summary>
    [Fact]
    public void The_search_menu_lists_a_starred_variable_with_nothing_typed()
    {
        Star(_token);
        using var shell = Shell();
        shell.SearchBar.IsFocused = true;

        var row = Assert.Single(shell.SearchBar.Suggestions, row => row.Kind == SuggestionKind.Item);
        Assert.Equal(("API_TOKEN", "billing › dev"), (row.Text, row.Trail));
    }

    [Fact]
    public void A_starred_variable_stays_in_Favorites()
    {
        Star(_token);
        using var shell = Shell();
        var favorites = Assert.IsType<PlaceRow>(shell.Place(ItemPlace.Favorites));
        Assert.Equal("1", favorites.Count);

        shell.SelectedSidebarRow = favorites;

        var items = Items(shell);
        Assert.Equal(("API_TOKEN", "billing › dev"), (Assert.Single(items.Rows).Title, items.Rows[0].BelowLine));
        Assert.Equal("1", items.ListCount);
        Assert.Equal(["example", "github"], Titles(All(shell)));
    }

    /// <summary>What opens an item from elsewhere, as Security's findings, the log and the search menu do, opens a variable's page beside All items, which still leaves it out.</summary>
    [Fact]
    public async Task Security_lists_a_variables_finding_and_opens_it()
    {
        Write(_personal, vault => vault.SetFields(_token, [new FieldWrite("API_TOKEN", "password")]) && vault.UpdateEntry(vault.Find(_token)! with { Password = "password" }));
        using var shell = Shell();
        await shell.Recommendations.Checking;
        var finding = shell.Recommendations.Passwords.First(row => row.Finding.Entry == _token);

        finding.OpenCommand.Execute(null);

        var items = Items(shell);
        Assert.Equal("API_TOKEN", items.Detail?.Title);
        Assert.Equal("API_TOKEN", items.Selected?.Title);
        Assert.Equal("2", items.ListCount);

        items.Selected = items.Rows.Single(row => row.Title == "github");
        Assert.Equal(["example", "github"], Titles(items));
        Assert.Equal("github", items.Detail?.Title);

        shell.OpenEntry(_token with { Uuid = finding.Finding.EntryUuid }, _personal);
        items = Items(shell);
        Assert.Equal("API_TOKEN", items.Selected?.Title);
        Assert.Equal(["example", "github"], Titles(items));
        items.CloseItemCommand.Execute(null);
        Assert.Equal(["example", "github"], Titles(items));
    }

    [Fact]
    public void Saved_searches_and_tag_filters_still_find_a_variable()
    {
        Write(_personal, vault =>
        {
            vault.WriteSmartGroups([SmartGroups.New("Billing", [new SmartCondition(SmartRule.TagIs, "env:billing:prod")])]);
            return vault.AddTag(_token, "rotate");
        });
        using var shell = Shell();
        var saved = Assert.Single(shell.SavedSearches);
        Assert.Equal("1", saved.Count);

        shell.SelectedSidebarRow = saved;
        Assert.Equal(["API_TOKEN (2)"], Titles(Items(shell)));

        shell.SearchBar.Run("tag:rotate");
        Assert.Equal(["API_TOKEN"], Titles(Items(shell)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("env:billing:Prod")]
    [InlineData("env:gone")]
    public void A_variable_no_project_lists_returns_to_All_items(string? tag)
    {
        using var shell = Shell();
        _ = All(shell);

        WriteUnder(shell, _personal, vault => vault.RemoveTags(_token, ["env:billing"]) && (tag is null || vault.AddTag(_token, tag)));

        Assert.Equal(["API_TOKEN", "example", "github"], Titles(Items(shell)));
        Assert.Equal("3", Items(shell).ListCount);
        Assert.Equal("3", Assert.IsType<PlaceRow>(shell.Place(ItemPlace.All)).Count);

        WriteUnder(shell, _personal, vault => (tag is null || vault.RemoveTags(_token, [tag])) && vault.AddTag(_token, "env:billing"));
        Assert.Equal(["example", "github"], Titles(Items(shell)));
    }

    /// <summary>A kind narrows what All items holds, a variable with a website counting as no login, and a section holds only what is listed.</summary>
    [Fact]
    public void Kinds_sorts_and_groups_leave_no_variable_and_no_empty_section()
    {
        Write(_personal, vault => vault.UpdateEntry(vault.Find(_token)! with { Url = "https://api.example.com", Notes = "rotate in May" }));
        using var shell = Shell();
        var items = shell.ShowKind(ItemPlace.Logins);
        Assert.Equal(["example", "github"], Titles(items));
        Assert.Equal("2", items.ListCount);

        items.ChooseKindCommand.Execute(ItemPlace.Notes);
        Assert.Empty(items.Rows);
        Assert.Equal(string.Empty, items.ListCount);
        Assert.True(items.ShowsListMenus);
        items.ChooseKindCommand.Execute(ItemPlace.All);

        foreach (var sort in items.SortChoices)
        {
            items.SortByCommand.Execute(sort.Column);
            Assert.Equal(["example", "github"], Titles(items));
        }

        items.Grouping = ListGrouping.Folder;
        Assert.Equal(["Work 1", "No folder 1"], items.ListedRows.OfType<ListSection>().Select(section => $"{section.Title} {section.CountText}"));
    }

    [Fact]
    public async Task Deleting_restoring_and_undoing_keep_the_rule()
    {
        using var shell = Shell();
        shell.SearchBar.Run("database");
        var items = Items(shell);
        items.Selected = Assert.Single(items.Rows);

        await items.DeleteCommand.ExecuteAsync(null);
        Assert.Null(items.Selected);
        Assert.Empty(items.Rows);
        Assert.Equal(UseText.SearchItems(4), shell.SearchPlaceholder);

        shell.SearchBar.Clear();
        Assert.Equal(["example", "github"], Titles(Items(shell)));
        await Items(shell).UndoCommand.ExecuteAsync(null);

        // The restored variable's page opens, and is in no list or count of All items.
        Assert.Equal("DATABASE_URL", Items(shell).Detail?.Title);
        Assert.Equal("2", Items(shell).ListCount);
        Assert.Equal(["example", "github"], Titles(Items(shell)));

        WriteUnder(shell, _personal, vault => vault.RemoveEntry(_token, out _) == DeletionOutcome.Recycled);
        WriteUnder(shell, _personal, vault => vault.RestoreRecycled(vault.ReadRecycled().Single().Id) == RestoreOutcome.Restored);
        Assert.Equal(["example", "github"], Titles(Items(shell)));
        Assert.Equal(UseText.SearchItems(5), shell.SearchPlaceholder);
    }

    [Fact]
    public void A_new_variable_and_a_renamed_project_never_enter_All_items()
    {
        using var shell = Shell();
        _ = All(shell);

        WriteUnder(shell, _personal, vault => new EnvStore(vault).Set("billing", "dev", "NEW_KEY", "new-value").Refusal is null);
        Assert.Equal(["example", "github"], Titles(Items(shell)));
        Assert.Equal(UseText.SearchItems(6), shell.SearchPlaceholder);

        WriteUnder(shell, _personal, vault => ProjectRename.Preview(vault, "billing", "payments").TryApply(vault, out _));
        Assert.Equal(["example", "github"], Titles(Items(shell)));
        shell.SearchBar.Run("new_key");
        Assert.Equal("payments › dev", Assert.Single(Items(shell).Rows).BelowLine);
    }

    [Fact]
    public async Task A_variable_merged_from_another_computer_never_enters_All_items()
    {
        using var shell = Shell();
        _ = All(shell);

        using (var other = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            Set(other, "billing", "dev", "FROM_ELSEWHERE");
            other.AddEntry(new VaultEntry { Title = "synced", Password = "from-another-device" });
            other.Save();
        }

        var watch = _vaults.InView.Watch;
        var before = watch.Merging;

        for (var tick = 0; tick < 5 && ReferenceEquals(watch.Merging, before); tick++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        await watch.Merging.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(["example", "github", "synced"], Titles(Items(shell)));
        Assert.Equal(UseText.SearchItems(7), shell.SearchPlaceholder);
    }

    [Fact]
    public void Its_page_names_its_stage_which_opens_that_stage_in_Projects()
    {
        using var shell = Shell();
        shell.SearchBar.Run("api_token");
        Items(shell).Selected = Items(shell).Rows.Single(row => row.Title == "API_TOKEN (2)");
        var page = Items(shell).Detail!;

        Assert.True(page.IsVariable);
        Assert.Equal((Strings.Variable, "braces"), (page.KindLabel, page.KindIcon));
        Assert.True(page.ShowsEnvironments);
        Assert.False(page.HasLocationLine);
        var stage = Assert.Single(page.Environments);
        Assert.Equal("billing › prod", stage.Stage);

        stage.OpenCommand!.Execute(null);

        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        Assert.Equal(("billing", "prod"), (project.Name, project.Table.Only));
    }

    /// <summary>A project or stage renamed in Projects is what the item's page and its Details then say.</summary>
    [Fact]
    public async Task A_renamed_project_and_stage_are_what_its_page_says()
    {
        using var shell = Shell();
        var item = new EntryName("env/billing", "API_TOKEN (2)");
        item = item with { Uuid = _personal.Unlocked!.EntryUuid(item) };
        shell.OpenEntry(item, _personal);
        Assert.Equal("billing › prod", Items(shell).Detail!.StageLine);
        Items(shell).Detail!.Environments[0].OpenCommand!.Execute(null);

        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        project.BeginRenameCommand.Execute(null);
        project.RenameTo = "payments";
        await project.ConfirmRenameCommand.ExecuteAsync(null);
        project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        project.BeginRenameEnvironment("prod");
        project.EnvironmentRenameTo = "live";
        await project.ConfirmRenameEnvironmentCommand.ExecuteAsync(null);

        shell.OpenEntry(item, _personal);
        var page = Items(shell).Detail!;
        Assert.Equal("payments › live", page.StageLine);
        Assert.Equal(["payments › live"], page.ProjectLines.Cast<EnvironmentRow>().Select(line => line.Stage));
        Assert.Equal("payments › live", Items(shell).Selected!.BelowLine);
    }

    /// <summary>The same when the file changed under the open item, as a merge from another computer does.</summary>
    [Fact]
    public void A_rename_merged_while_its_page_is_open_is_what_the_page_then_says()
    {
        using var shell = Shell();
        var item = new EntryName("env/billing", "API_TOKEN (2)");
        shell.OpenEntry(item with { Uuid = _personal.Unlocked!.EntryUuid(item) }, _personal);

        WriteUnder(shell, _personal, vault => ProjectRename.Preview(vault, "billing", "payments").TryApply(vault, out _) && StageRename.Preview(vault, "payments", "prod", "live").TryApply(vault, out _));

        var page = Items(shell).Detail!;
        Assert.Equal("payments › live", page.StageLine);
        Assert.Equal(["payments › live"], page.ProjectLines.Cast<EnvironmentRow>().Select(line => line.Stage));
    }

    /// <summary>A variable whose page was open goes to Trash with its stage or project, and Items opens on no page of it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_variable_open_when_its_stage_or_project_goes_is_closed(bool wholeProject)
    {
        using var shell = Shell();
        var item = new EntryName("env/billing", "API_TOKEN (2)");
        item = item with { Uuid = _personal.Unlocked!.EntryUuid(item) };
        shell.OpenEntry(item, _personal);
        Items(shell).Detail!.Environments[0].OpenCommand!.Execute(null);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;

        if (wholeProject)
        {
            project.BeginDeleteCommand.Execute(null);
        }
        else
        {
            project.BeginRemoveEnvironment("prod");
        }

        await project.ConfirmRemovalCommand.ExecuteAsync(null);

        Assert.Equal(wholeProject, Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject is null);
        Assert.Equal(!wholeProject, shell.Projects.Any(row => row.Name == "billing"));
        Assert.DoesNotContain("API_TOKEN (2)", Titles(All(shell)));
        Assert.Null(Items(shell).Detail);
        Assert.Contains(_personal.Unlocked!.ReadRecycled(), gone => gone.Title == "API_TOKEN (2)");
    }

    /// <summary>The same when it goes under its open page, as a merge from another computer does.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stage_or_project_merged_away_closes_its_open_variable(bool wholeProject)
    {
        using var shell = Shell();
        var item = new EntryName("env/billing", "API_TOKEN (2)");
        shell.OpenEntry(item with { Uuid = _personal.Unlocked!.EntryUuid(item) }, _personal);

        WriteUnder(shell, _personal, vault => wholeProject ? ProjectDeletion.Preview(vault, "billing").TryApply(vault, out _) : StageRemoval.Preview(vault, "billing", "prod").TryApply(vault, out _));

        Assert.Null(Items(shell).Detail);
        Assert.Null(Items(shell).Selected);
    }

    /// <summary>A variable kept for what references it is in no project any more, so All items is where it is found.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_variable_kept_when_its_stage_or_project_goes_enters_All_items(bool wholeProject)
    {
        var item = new EntryName("env/billing", "API_TOKEN (2)");
        Write(_personal, vault => vault.SetFields(new EntryName("Work", "github"), [new FieldWrite("KEY", FieldReferences.To(item with { Uuid = vault.EntryUuid(item) }, "API_TOKEN"))]));
        using var shell = Shell();
        shell.OpenEntry(item with { Uuid = _personal.Unlocked!.EntryUuid(item) }, _personal);
        Items(shell).Detail!.Environments[0].OpenCommand!.Execute(null);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;

        if (wholeProject)
        {
            project.BeginDeleteCommand.Execute(null);
        }
        else
        {
            project.BeginRemoveEnvironment("prod");
        }

        await project.ConfirmRemovalCommand.ExecuteAsync(null);

        Assert.Equal(["API_TOKEN (2)", "example", "github"], Titles(All(shell)));
    }

    /// <summary>A note changes a variable's kind, never what it is, and each stage it is in is listed as its project orders them.</summary>
    [Fact]
    public void A_variable_in_several_stages_lists_each_even_with_a_note()
    {
        Write(_personal, vault => vault.AddTag(_token, "env:shop") && vault.AddTag(_token, "env:billing:staging") && vault.UpdateEntry(vault.Find(_token)! with { Notes = "rotate in May" }));
        using var shell = Shell();
        shell.OpenEntry(_token with { Uuid = _personal.Unlocked!.EntryUuid(_token) }, _personal);
        var page = Items(shell).Detail!;

        Assert.Equal(["billing › dev", "billing › staging", "shop › dev"], page.Environments.Select(stage => stage.Stage));
        Assert.Equal(Strings.Variable, page.KindLabel);
        Assert.Equal(("3 stages in 2 projects", "3 stages in 2 projects", false), (Items(shell).Selected!.BelowLine, page.StageLine, page.LinksStage));
        Assert.Equal("Move API_TOKEN (3 stages in 2 projects) to…", Items(shell).MoveTitle);
        Assert.Equal(["billing: dev, staging", "shop: dev"], page.ProjectLines.Cast<StageGroup>().Select(Line));

        page.Environments[2].OpenCommand!.Execute(null);
        Assert.Equal("shop", Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject?.Name);
    }

    /// <summary>A line says once at its end what is true of all its stages, and beside each stage what is true of that one alone.</summary>
    [Fact]
    public void A_projects_line_says_a_shared_status_once()
    {
        Write(_personal, vault => vault.AddTag(_token, "env:billing:staging") && vault.AddTag(_token, "env:shop:prod") && vault.AddTag(_token, "env:shop"));
        using var shell = Shell();
        shell.OpenEntry(_token with { Uuid = _personal.Unlocked!.EntryUuid(_token) }, _personal);

        var lines = Items(shell).Detail!.ProjectLines.Cast<StageGroup>().Select(line => line.Words.OfType<StageWord>().Select(word => (word.Stage.StageName, word.ShowsStatus, word.ShowsProtected, word.EndsLine)).ToList()).ToList();
        Assert.Equal([("dev", false, false, false), ("staging", true, false, true)], lines[0]);
        Assert.Equal([("dev", true, false, false), ("prod", false, true, true)], lines[1]);
    }

    /// <summary>Two of a name with as many stages in one project read alike beside it, so what Move and Delete name is told apart by the title.</summary>
    [Fact]
    public void Move_and_Delete_name_one_item_when_two_of_a_name_are_in_as_many_stages()
    {
        Write(_personal, vault => vault.AddTag(_token, "env:billing:staging") && vault.AddTag(new EntryName("env/billing", "API_TOKEN (2)"), "env:billing:qa"));
        using var shell = Shell();
        shell.SearchBar.Run("api_token");
        var items = Items(shell);
        Assert.All(items.Rows, row => Assert.Equal("2 stages in billing", row.BelowLine));

        foreach (var title in new[] { "API_TOKEN", "API_TOKEN (2)" })
        {
            items.Selected = items.Rows.Single(row => row.Title == title);
            Assert.Equal($"Move {title} (2 stages in billing) to…", items.MoveTitle);
            Assert.Equal($"Delete {title} (2 stages in billing) forever?", items.DeletePrompt);
        }
    }

    private static string Line(StageGroup line) =>
        $"{((ProjectWord)line.Words[0]).Name}: {string.Join(", ", line.Words.OfType<StageWord>().Select(word => word.Stage.StageName))}";

    /// <summary>A login a project uses keeps its own page, and its Projects row opens the stage too.</summary>
    [Fact]
    public void A_login_a_project_uses_is_no_variable()
    {
        using var shell = Shell();
        var items = All(shell);
        items.Selected = items.Rows.Single(row => row.Title == "github");

        Assert.False(items.Detail!.IsVariable);
        Assert.Equal("Login · Folders › Work", items.Detail.Subtitle);
        Assert.True(items.Detail.HasLocationLine);
        Assert.Single(items.Detail.Environments).OpenCommand!.Execute(null);
        Assert.Equal("billing", Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject?.Name);
    }

    [Fact]
    public void A_vault_holding_only_variables_says_so_and_offers_no_first_item()
    {
        Unlock(_acme, AcmePath);
        using var shell = Shell();
        var items = All(shell, "acme");

        Assert.Empty(items.Rows);
        Assert.True(items.ShowsListEmpty);
        Assert.False(items.ListEmptyIsVaultEmpty);
        Assert.False(items.ShowsListMenus);
        Assert.Equal(Strings.OnlyProjectVariables, items.ListEmptyNote);
        Assert.Equal("0", items.ListCount);
        Assert.Equal(UseText.SearchItems(1), shell.SearchPlaceholder);

        // An item beside them brings the list back.
        WriteUnder(shell, _acme, vault => { vault.AddEntry(new VaultEntry { Title = "door code", Password = "acme-door-7Qe" }); return true; });
        Assert.Equal(["door code"], Titles(Items(shell)));
        Assert.True(Items(shell).ShowsListMenus);
    }

    [Fact]
    public void A_search_of_All_vaults_names_each_variables_stage_and_vault_and_opens_its_own_vaults_project()
    {
        Unlock(_acme, AcmePath);
        using var shell = Shell();
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        shell.SearchBar.Text = "api_token";
        Assert.Contains("shop › staging · acme", shell.SearchBar.Suggestions.Select(row => row.Detail));
        shell.SearchBar.Run("api_token");

        var items = Items(shell);
        Assert.Equal(["billing › dev · test", "billing › prod · test", "shop › staging · acme"], items.Rows.Select(row => $"{row.BelowLine} · {row.VaultName}").Order(StringComparer.Ordinal));

        items.Selected = items.Rows.Single(row => row.VaultName == "acme");
        Assert.Single(items.Detail!.Environments).OpenCommand!.Execute(null);

        Assert.Equal("acme", shell.VaultHeading.Title);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        Assert.Equal(("shop", "staging"), (project.Name, project.Table.Only));
    }

    [Fact]
    public void A_locked_vault_beside_an_open_one_counts_and_finds_nothing_of_its_own()
    {
        using var shell = Shell();

        Assert.Equal(["example", "github"], Titles(All(shell)));
        shell.SearchBar.Run("api_token");
        Assert.Equal(2, Items(shell).Rows.Count);
        Assert.All(shell.Account.Vaults.Where(vault => vault.IsLocked), vault => Assert.Equal((0, 0), (vault.CountOf(ItemPlace.All), vault.SearchableCount)));

        // The open variable's page forgets its stages with the lock.
        Items(shell).Selected = Items(shell).Rows[0];
        var page = Items(shell).Detail!;
        _personal.Lock(VaultLockReason.Manual);
        Items(shell).Reload();
        Assert.False(page.IsVariable);
        Assert.Empty(page.Environments);
    }

    /// <summary>The number that keeps two items' titles apart in the file is no part of a variable's name: its stage tells it apart, and a screen reader hears it.</summary>
    [Fact]
    public async Task A_second_variable_of_a_name_shows_the_name_alone_and_says_its_stage()
    {
        using var shell = Shell();
        shell.SearchBar.IsFocused = true;
        shell.SearchBar.Text = "api_token";
        Assert.Equal(["API_TOKEN, billing › dev", "API_TOKEN, billing › prod"], shell.SearchBar.Suggestions.Where(row => row.Kind == SuggestionKind.Item).Select(row => row.ToString()).Order(StringComparer.Ordinal));

        // The stored title still finds it, with what is drawn marked and nothing past it.
        shell.SearchBar.Run("api_token (2)");
        var items = Items(shell);
        var row = Assert.Single(items.Rows);
        Assert.Equal(("API_TOKEN (2)", "API_TOKEN"), (row.Title, row.DisplayTitle));
        Assert.StartsWith("API_TOKEN, billing › prod", row.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(row.TitleMarks);
        Assert.All(row.TitleMarks, mark => Assert.InRange(mark.Start + mark.Length, 1, row.DisplayTitle.Length));

        items.Selected = row;
        var page = items.Detail!;
        Assert.Equal(("API_TOKEN", "API_TOKEN (2)"), (page.DisplayTitle, page.Title));
        Assert.Equal("Move API_TOKEN (billing › prod) to…", items.MoveTitle);
        page.EditCommand.Execute(null);
        Assert.Equal("API_TOKEN (2)", page.DraftTitle);
        page.CancelCommand.Execute(null);

        await items.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(UseText.MovedToTrash("API_TOKEN (billing › prod)"), items.Notice);
    }

    /// <summary>Two of a name in one stage would read the same wherever they are named, so each keeps the title the vault holds.</summary>
    [Fact]
    public async Task Two_variables_of_a_name_in_one_stage_never_read_the_same()
    {
        var second = new EntryName("env/billing", "API_TOKEN (2)");
        Write(_personal, vault => vault.RemoveTags(second, ["env:billing:prod"]) && vault.AddTag(second, "env:billing"));
        using var shell = Shell();
        shell.SearchBar.IsFocused = true;
        shell.SearchBar.Text = "api_token";
        Assert.Equal(["API_TOKEN (2), billing › dev", "API_TOKEN, billing › dev"], shell.SearchBar.Suggestions.Where(row => row.Kind == SuggestionKind.Item).Select(row => row.ToString()).Order(StringComparer.Ordinal));

        shell.SearchBar.Run("api_token");
        var items = Items(shell);
        Assert.Equal(["API_TOKEN", "API_TOKEN (2)"], items.Rows.Select(row => row.DisplayTitle).Order(StringComparer.Ordinal));

        foreach (var title in new[] { "API_TOKEN", "API_TOKEN (2)" })
        {
            items.Selected = items.Rows.Single(row => row.Title == title);
            Assert.Equal(title, items.Detail!.DisplayTitle);
            Assert.Equal($"Move {title} (billing › dev) to…", items.MoveTitle);
            Assert.Equal($"Delete {title} (billing › dev) forever?", items.DeletePrompt);
        }

        await items.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(UseText.MovedToTrash("API_TOKEN (2) (billing › dev)"), items.Notice);
        Assert.Equal("API_TOKEN", Assert.Single(items.Rows).DisplayTitle);
    }

    /// <summary>History compares what is stored: a variable shown without its number has not changed its title, and one whose number alone changed has.</summary>
    [Fact]
    public void History_says_a_variables_title_changed_only_when_the_stored_one_did()
    {
        var second = new EntryName("env/billing", "API_TOKEN (2)");
        Write(_personal, vault => vault.UpdateEntry(vault.Find(second)! with { Notes = "rotate in May" }));
        Assert.Equal((false, $"Added {Strings.Notes}"), Earlier("api_token (2)"));

        // A rename keeps no version of its own, so it shows beside the change before it.
        Write(_personal, vault => vault.RenameEntry(second, "API_TOKEN (3)", out _) == OrganizeOutcome.Renamed);
        Assert.Equal((true, $"Changed {Strings.Title} · Added {Strings.Notes}"), Earlier("api_token (3)"));

        (bool TitleDiffers, string Changes) Earlier(string search)
        {
            using var shell = Shell();
            shell.SearchBar.Run(search);
            var items = Items(shell);
            items.Selected = Assert.Single(items.Rows);
            var history = items.Detail!.History;
            history.ToggleCommand.Execute(null);
            var newest = history.Rows[0];
            return (newest.TitleDiffers, history.CurrentVersion!.What);
        }
    }

    [Fact]
    public void An_item_a_person_titled_keeps_the_title()
    {
        Write(_personal, vault => vault.RenameEntry(new EntryName("env/billing", "API_TOKEN (2)"), "Stripe (2)", out _) == OrganizeOutcome.Renamed);
        using var shell = Shell();

        var row = All(shell).Rows.Single(row => row.Title == "Stripe (2)");
        Assert.Equal("Stripe (2)", row.DisplayTitle);
    }

    /// <summary>Removing a stage's only variable leaves the item that keeps the stage: never in All items while it is empty, and reached from its project and by search.</summary>
    [Fact]
    public async Task The_emptied_item_that_keeps_a_stage_stays_out_until_it_holds_something()
    {
        using var shell = Shell();
        _ = All(shell);

        WriteUnder(shell, _personal, vault => new EnvStore(vault).Remove("billing", "prod", "API_TOKEN").Outcome == EnvRemoveOutcome.FieldRemoved);
        Assert.Equal(["example", "github"], Titles(Items(shell)));
        Assert.Equal("2", Items(shell).ListCount);

        shell.SearchBar.Run("api_token (2)");
        var items = Items(shell);
        items.Selected = Assert.Single(items.Rows);
        items.Detail!.Environments.Single().OpenCommand!.Execute(null);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject!;
        Assert.Contains("prod", project.Table.Environments);

        _ = All(shell);
        var kept = new EntryName("env/billing", "API_TOKEN (2)");
        WriteUnder(shell, _personal, vault => vault.UpdateEntry(vault.Find(kept)! with { Notes = "kept for the audit" }));
        Assert.Equal(["API_TOKEN (2)", "example", "github"], Titles(Items(shell)));

        // Emptied again it is deleted from its own page, which search opens.
        WriteUnder(shell, _personal, vault => vault.UpdateEntry(vault.Find(kept)! with { Notes = string.Empty }));
        shell.SearchBar.Run("api_token (2)");
        Items(shell).Selected = Assert.Single(Items(shell).Rows);
        await Items(shell).DeleteCommand.ExecuteAsync(null);
        Assert.Contains(_personal.Unlocked!.ReadRecycled(), item => item.Title == "API_TOKEN (2)");
    }

    private ShellViewModel Shell() => new(_personal, _fixture.Home, authority: null, clock: _clock) { Vaults = _vaults };

    private static EntriesViewModel Items(ShellViewModel shell) => Assert.IsType<EntriesViewModel>(shell.Content);

    private static EntriesViewModel All(ShellViewModel shell, string? vault = null)
    {
        if (vault is not null)
        {
            shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == vault));
        }

        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        return Items(shell);
    }

    private static IEnumerable<string> Titles(EntriesViewModel items) => items.Rows.Select(row => row.Title).Order(StringComparer.Ordinal);

    private static void Set(Vault vault, string project, string stage, string key) =>
        Assert.Null(new EnvStore(vault).Set(project, stage, key, $"value-of-{project}-{stage}-{key}").Refusal);

    private void Star(EntryName item) => Write(_personal, vault => vault.AddTag(item, Favorites.Tag));

    private static void Write(AppVaultSession session, Func<Vault, bool> change) =>
        Assert.Equal(WriteOutcome.Saved, session.Write(change, changed => changed).Outcome);

    /// <summary>A change made while the window shows its list, as a merge or the terminal makes one, which the window then reads again.</summary>
    private static void WriteUnder(ShellViewModel shell, AppVaultSession session, Func<Vault, bool> change)
    {
        Write(session, change);
        Items(shell).ShowChangeFromElsewhere();
    }

    private static void Unlock(AppVaultSession session, string path)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
    }
}
