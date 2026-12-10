using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Linking;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels;

/// <summary>
/// The shell around the screens: the sidebar's order and counts, the titlebar search and the toast.
/// None of these needs an Avalonia application.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ShellViewModelTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;

    public ShellViewModelTests()
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = "gh-secret", GroupPath = "Work" });

            foreach (var (title, value) in new[] { ("DATABASE_URL", "db-secret"), ("STRIPE_KEY", "stripe-secret") })
            {
                var name = new EntryName("env/billing", title);
                vault.AddEntry(new VaultEntry { Title = title, Password = value, GroupPath = name.GroupPath });
                Assert.True(vault.SetFields(name, [new FieldWrite(title, value)]));
                Assert.True(vault.AddTag(name, "env:billing"));
            }

            vault.Save();
        }

        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);

        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void The_rail_holds_the_four_places_and_the_sidebar_the_vaults_places_under_its_heading()
    {
        using var shell = Shell();

        Assert.Equal(["Items", "Agents", "Security", "Settings"], shell.RailPlaces.Select(item => item.Title));
        Assert.Equal([1, 2, 3, 4], Destinations.Places.Select(d => d.Shortcut));
        Assert.All(Destinations.All.Where(d => !d.IsPlace), d => Assert.Equal(0, d.Shortcut));
        Assert.False(shell.ShowsAccounts);
        Assert.Equal(["Favorites", shell.VaultInView.Title, "All items 4", "Logins 2", "Projects 1", "Work 1", "Trash", "Smart groups"], Titles(shell));
    }

    /// <summary>The one vault heads its places as a mail account heads its folders, and folds them away, with no account around it.</summary>
    [Fact]
    public void The_only_vaults_heading_folds_its_places()
    {
        using var shell = Shell();
        var heading = shell.SidebarRows.OfType<VaultRow>().Single();

        shell.Fold(heading, open: false);

        Assert.Equal(["Favorites", shell.VaultInView.Title, "Smart groups"], Titles(shell));
        Assert.DoesNotContain(shell.SidebarRows, row => row is AccountRow);

        shell.Fold(shell.SidebarRows.OfType<VaultRow>().Single(), open: true);

        Assert.Contains("All items 4", Titles(shell));
    }

    [Fact]
    public void Each_place_lists_its_kind_of_item_and_names_its_vault()
    {
        using var shell = Shell();

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Logins);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal("Logins", entries.ListTitle);
        Assert.Equal("test", entries.ListSubtitle);
        Assert.Equal(2, entries.Rows.Count);
        Assert.DoesNotContain(entries.Rows, row => row.Kind == EntryKind.Project);
        Assert.Equal(shell.Place(ItemPlace.Logins), shell.SelectedSidebarRow);

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Trash);
        Assert.IsType<TrashViewModel>(shell.Content);
        Assert.False(shell.HasBack);
        Assert.Equal(shell.Place(ItemPlace.Trash), shell.SelectedSidebarRow);

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);
        Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.False(shell.HasBack);
        Assert.Equal(["billing"], Assert.IsType<EnvSetsViewModel>(shell.Content).Rows.Select(row => row.Name));
        Assert.DoesNotContain(shell.SidebarRows, row => row is ProjectRow);
    }

    [Fact]
    public void The_star_tags_an_item_favorite_and_Favorites_lists_and_counts_it()
    {
        using var shell = Shell();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        Assert.False(entries.Detail!.IsFavorite);
        Assert.Equal("Add to Favorites", entries.Detail.FavoriteLabel);

        entries.Detail.ToggleFavoriteCommand.Press();

        Assert.True(entries.Detail.IsFavorite);
        Assert.Contains(ItemPlaces.FavoriteTag, _session.Unlocked!.Tags(new EntryName("Work", "github"))!);
        var favorites = shell.SidebarRows.OfType<PlaceRow>().Single(row => row.IsTop && row.Place == ItemPlace.Favorites);
        Assert.Equal("1", favorites.Count);

        shell.SelectedSidebarRow = favorites;
        var listed = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal("Favorites", listed.ListTitle);
        Assert.Equal(["github"], listed.Rows.Select(row => row.Title));

        // Taken out, it stays listed while open, as an edit keeps its item, and Favorites chosen again lists nothing.
        listed.Selected = listed.Rows.Single();
        listed.Detail!.ToggleFavoriteCommand.Press();
        favorites = shell.SidebarRows.OfType<PlaceRow>().Single(row => row.IsTop && row.Place == ItemPlace.Favorites);
        Assert.Equal(string.Empty, favorites.Count);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        shell.SelectedSidebarRow = favorites;
        Assert.Empty(Assert.IsType<EntriesViewModel>(shell.Content).Rows);
    }

    /// <summary>An item's menu leaves it out of Security's checks and hides it from browser fill, each a mark in the vault KeePassXC reads too, and puts it back.</summary>
    [Fact]
    public void An_items_menu_leaves_it_out_of_Securitys_checks_and_hides_it_from_browser_fill_and_puts_it_back()
    {
        using var shell = Shell();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var github = new EntryName("Work", "github");
        Assert.Equal(("Leave out of Security's checks", "Hide from browser fill"), (entries.Detail!.ChecksLabel, entries.Detail.BrowserFillLabel));

        entries.Detail.ToggleChecksCommand.Press();
        entries.Detail.ToggleBrowserFillCommand.Press();

        Assert.Equal(new ItemExclusions(LeftOutOfChecks: true, HiddenFromBrowsers: true), _session.Unlocked!.ReadExclusions(github));
        Assert.Equal(("Include in Security's checks", "Offer in browser fill"), (entries.Detail.ChecksLabel, entries.Detail.BrowserFillLabel));

        entries.Detail.ToggleChecksCommand.Press();
        entries.Detail.ToggleBrowserFillCommand.Press();

        Assert.Equal(new ItemExclusions(false, false), _session.Unlocked!.ReadExclusions(github));
    }

    /// <summary>An item a folder hides from browser fill says so in its menu, which offers no change its own mark could make.</summary>
    [Fact]
    public void An_item_its_folder_hides_from_browser_fill_says_so_and_offers_no_change()
    {
        _session.Lock(VaultLockReason.Manual);
        ForeignEdit.InFile(_fixture.Path_, TempVault.Password, database =>
            database.RootGroup.GetGroups(true).Single(group => group.Name == "Work").CustomData.Set("BrowserHideEntry", "true"));
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        using var shell = Shell();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");

        Assert.Equal("Hidden from browser fill by its folder", entries.Detail!.BrowserFillLabel);
        Assert.False(entries.Detail.ToggleBrowserFillCommand.CanExecute(null));
    }

    /// <summary>The sidebar lists a vault's places and no group, and its All items lists the items of every group together.</summary>
    [Fact]
    public void The_sidebar_lists_no_group_and_All_items_lists_every_groups_items()
    {
        using var shell = Shell();

        Assert.DoesNotContain("Groups", Titles(shell));
        Assert.DoesNotContain("?", Titles(shell));

        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Contains(entries.Rows, row => row.GroupPath == "env/billing");
        Assert.Contains(entries.Rows, row => row.GroupPath == "Work");
    }

    /// <summary>An identity, an SSH key and a Wi-Fi network, which no kind's place lists, are counted and listed under Other, after Notes and before Trash.</summary>
    [Fact]
    public void Items_no_kinds_place_lists_are_counted_and_listed_under_Other_before_Trash()
    {
        var vault = _session.Unlocked!;
        foreach (var (title, kind) in new[] { ("deploy key", ItemKind.SshKey), ("office", ItemKind.Wifi) })
        {
            vault.AddEntry(new VaultEntry { Title = title, Password = "kind-secret", GroupPath = "Work" });
            Assert.True(vault.SetKind(new EntryName("Work", title), kind));
        }

        vault.AddEntry(new VaultEntry { Title = "me", Password = "id-secret", GroupPath = "Work" });
        Assert.True(vault.AddTag(new EntryName("Work", "me"), FieldCategories.IdentityTag));
        vault.AddEntry(new VaultEntry { Title = "wiki", Notes = "read me", GroupPath = "Work" });
        using var shell = Shell();

        Assert.Equal(["Favorites", shell.VaultInView.Title, "All items 8", "Logins 2", "Projects 1", "Notes 1", "Other 3", "Work 5", "Trash", "Smart groups"], Titles(shell));

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Other);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal("Other", entries.ListTitle);
        Assert.Equal(["deploy key", "me", "office"], entries.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal("3", entries.ListCount);
        Assert.Equal(shell.Place(ItemPlace.Other), shell.SelectedSidebarRow);
    }

    private static IEnumerable<string> Titles(ShellViewModel shell) =>
        shell.SidebarRows.Select(row => row switch
        {
            PlaceRow place => place.Count.Length > 0 ? $"{place.Title} {place.Count}" : place.Title,
            AccountRow account => account.Title,
            VaultRow vault => vault.Title,
            ProjectRow project => project.Name,
            FolderRow folder => folder.Count.Length > 0 ? $"{folder.Name} {folder.Count}" : folder.Name,
            SmartGroupsHeading heading => heading.Title,
            _ => "?",
        });

    [Fact]
    public void Each_digit_reaches_the_place_in_that_position_and_no_other_digit_does_anything()
    {
        using var shell = Shell();

        Assert.True(shell.GoTo(3));
        Assert.IsType<RecommendationsViewModel>(shell.Content);
        Assert.Equal("Security", shell.SelectedRailPlace?.Title);
        Assert.Null(shell.SelectedSidebarRow);

        Assert.True(shell.GoTo(4));
        Assert.IsType<SettingsViewModel>(shell.Content);

        Assert.True(shell.GoTo(2));
        Assert.IsType<AgentActivityViewModel>(shell.Content);
        Assert.Equal("Agents", shell.SelectedRailPlace?.Title);

        Assert.False(shell.GoTo(5));
        Assert.IsType<AgentActivityViewModel>(shell.Content);
    }

    [Fact]
    public void A_screen_under_a_place_keeps_its_place_selected_and_goes_back_to_it()
    {
        using var shell = Shell();

        shell.Current = Destinations.Of(DestinationKind.Log);
        Assert.Equal("Agents", shell.SelectedRailPlace?.Title);
        Assert.True(shell.HasBack);
        Assert.Equal("Agents", shell.BackTitle);
        Assert.Equal("Activity", shell.CurrentTitle);
        Assert.IsType<LogViewModel>(shell.Content);

        shell.BackCommand.Press();
        Assert.IsType<AgentActivityViewModel>(shell.Content);
        Assert.False(shell.HasBack);
    }

    [Fact]
    public void Settings_opens_each_section_from_its_list_and_keeps_settings_selected()
    {
        using var shell = Shell();
        shell.GoTo(4);
        var settings = Assert.IsType<SettingsViewModel>(shell.Content);

        shell.OpenSettings(SettingsSectionChoice.Browser);
        Assert.Same(settings, shell.Content);
        Assert.Equal(SettingsSectionChoice.Browser, settings.Section);

        shell.OpenSettings(SettingsSectionChoice.ShareLinks);
        Assert.IsType<SharingViewModel>(shell.Content);
        Assert.Equal("Share links", shell.CurrentTitle);

        shell.OpenSettings(SettingsSectionChoice.Diagnostics);
        Assert.IsType<DiagnosticsViewModel>(shell.Content);
        Assert.Equal("Settings", shell.SelectedRailPlace?.Title);
        Assert.False(shell.HasBack);
        Assert.Equal(0, shell.Current.Shortcut);

        shell.OpenSettings(SettingsSectionChoice.Diagnostics);
        Assert.IsType<DiagnosticsViewModel>(shell.Content);

        shell.OpenSettings(SettingsSectionChoice.ThisVault);
        Assert.Equal(SettingsSectionChoice.ThisVault, Assert.IsType<SettingsViewModel>(shell.Content).Section);
    }

    [Fact]
    public void Agents_opens_its_activity()
    {
        using var shell = Shell();
        shell.GoTo(2);

        Assert.IsType<AgentActivityViewModel>(shell.Content).OpenActivityCommand.Press();

        Assert.IsType<LogViewModel>(shell.Content);
    }

    [Fact]
    public void The_sidebar_counts_entries_and_lists_projects_with_their_tagged_entries()
    {
        using var shell = Shell();

        Assert.Equal("4", shell.Place(ItemPlace.All).Count);
        Assert.Equal([new ProjectRow("billing", 2)], shell.Projects);
    }

    /// <summary>
    /// A project is its entries' own tags: the sidebar and Env profiles list one with no group
    /// under env, and an untagged entry under env/acme is neither a project nor a variable of acme.
    /// </summary>
    [Fact]
    public void Projects_come_from_tags_alone_and_an_untagged_env_entry_is_no_variable()
    {
        using var fixture = new TempVault();

        using (var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "OLD_KEY", Password = "old-secret", GroupPath = "env/acme" });

            foreach (var (title, tag, key) in new[] { ("Stripe", "env:acme", "STRIPE_KEY"), ("Shopify", "env:shop", "SHOPIFY_TOKEN") })
            {
                var name = new EntryName("services", title);
                vault.AddEntry(new VaultEntry { Title = title, Password = title + "-login", GroupPath = name.GroupPath });
                Assert.True(vault.SetFields(name, [new FieldWrite(key, title + "-secret")]));
                Assert.True(vault.AddTag(name, tag));
            }

            vault.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        }

        using var shell = new ShellViewModel(session, fixture.Home, authority: null, clock: _clock);

        Assert.Equal([new ProjectRow("acme", 1), new ProjectRow("shop", 1)], shell.Projects);

        shell.SelectedSidebarRow = shell.ProjectRowNamed("acme");
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);

        Assert.Equal(["acme", "shop"], env.Projects);
        Assert.Equal("acme", env.OpenProject?.Name);
        Assert.Equal(["STRIPE_KEY"], env.OpenProject!.Variables.Select(row => row.Key));
        Assert.DoesNotContain(env.OpenProject.Rows, row => row.Key == "OLD_KEY");
    }

    /// <summary>
    /// Environments lists every environment in its own column, as All items lists items, and choosing a row opens it, with one
    /// environment or several; the sidebar keeps Environments chosen.
    /// </summary>
    [Fact]
    public void Environments_lists_its_environments_and_choosing_one_switches_to_it()
    {
        ProjectVariables.Set(_session.Unlocked!, "shop", "SHOP_KEY", "shop-value");
        _session.Unlocked!.Save();
        using var shell = Shell();

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);

        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.Equal(["billing", "shop"], env.Rows.Select(row => row.Name));
        Assert.Equal(["1 stage", "1 stage"], env.Rows.Select(row => row.Subtitle));
        Assert.Equal("billing", env.SelectedRow?.Name);
        Assert.Equal(shell.Place(ItemPlace.Environments), shell.SelectedSidebarRow);

        env.SelectedRow = env.Rows[1];
        Assert.Equal("shop", env.OpenProject?.Name);
        Assert.Equal(["SHOP_KEY"], env.OpenProject!.Variables.Select(row => row.Key));

        env.SelectedRow = env.Rows[0];
        Assert.Equal("billing", env.OpenProject?.Name);

        env.ListSearch = "sh";
        Assert.Equal(["shop"], env.Rows.Select(row => row.Name));
        env.ListSearch = "nothing";
        Assert.True(env.ShowsNoMatch);
    }

    /// <summary>
    /// With one environment, a second could be neither made nor imported from a file: both lived only in the empty state, hidden
    /// once one existed. They are the list's own now, whatever it holds.
    /// </summary>
    [Fact]
    public void With_one_environment_another_can_still_be_made_or_imported_from_a_file()
    {
        var picker = new FakeVaultFilePicker { DotEnvPath = Path.Combine(_fixture.Home, "second.env") };
        File.WriteAllText(picker.DotEnvPath, "SECOND_KEY=second\n");
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock, picker: picker);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.Single(env.Rows);

        Assert.True(env.BeginImportCommand.CanExecute(null));
        env.BeginImportCommand.Execute(null);
        env.NewProject = "second";
        env.ConfirmAddCommand.Execute(null);

        var second = env.OpenProject!;
        Assert.Equal("second", second.Name);
        Eventually.Holds(() => second.Folder.IsReviewingMove, TimeSpan.FromSeconds(5), () => env.Error ?? "no review");
        Assert.Equal("Import second.env", second.Folder.ReviewTitle);
        Assert.Equal("dev", second.Folder.ReviewStage);
        second.Folder.ImportKeepCommand.Press();

        Assert.Null(env.Error);
        Assert.Equal(["billing", "second"], env.Rows.Select(row => row.Name));
        Assert.Equal("second", env.SelectedRow?.Name);
        Assert.True(File.Exists(picker.DotEnvPath));
    }

    [Fact]
    public void Items_plus_menu_starts_a_project_and_imports_into_the_first()
    {
        using var shell = Shell();

        shell.NewProjectCommand.Press();
        Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Content).IsAdding);

        shell.GoTo(1);
        shell.ImportEnvCommand.Press();
        Assert.Equal("billing", Assert.IsType<EnvSetsViewModel>(shell.Content).OpenProject?.Name);
    }

    /// <summary>
    /// New › Environment… starts a project, as File › New project does, from any place: an item of that kind on its own
    /// carries no project tag, so it never showed under Environments, which was the only way to a second project.
    /// </summary>
    [Fact]
    public void New_Environment_starts_a_project_in_Environments_rather_than_a_loose_item()
    {
        using var shell = Shell();
        shell.SelectedSidebarRow = shell.ProjectRowNamed("billing");

        shell.NewItemOfKindCommand.Press(ItemTemplate.Project);

        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.True(env.IsAdding);

        shell.GoTo(1);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.ChooseTemplateCommand.Press();
        entries.NewItem!.ChooseTemplateCommand.Press(ItemTemplate.Project);
        Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Content).IsAdding);
    }

    /// <summary>A second environment is listed while it is open with nothing in it, and its first variable saves it and keeps it open.</summary>
    [Fact]
    public async Task A_second_projects_first_variable_lists_it_and_keeps_it_open()
    {
        using var shell = Shell();
        shell.SelectedSidebarRow = shell.ProjectRowNamed("billing");
        shell.NewItemOfKindCommand.Press(ItemTemplate.Project);
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        env.NewProject = "second";
        env.ConfirmAddCommand.Press();
        Assert.Equal("second", env.OpenProject?.Name);
        Assert.Equal("second", env.SelectedRow?.Name);

        await EnvPasting.SaveAsync(env.OpenProject!, "NEW_KEY=v1");

        Assert.Null(env.Error);
        Assert.Same(env, shell.Content);
        Assert.Equal("second", env.OpenProject?.Name);
        Assert.Equal(["billing", "second"], env.Projects);
        Assert.Equal(["billing", "second"], shell.Projects.Select(project => project.Name));
        Assert.Equal("second", env.SelectedRow?.Name);
        Assert.Equal(shell.Place(ItemPlace.Environments), shell.SelectedSidebarRow);
    }

    [Fact]
    public void The_search_filters_items_and_is_kept_across_a_trip_to_another_place()
    {
        using var shell = Shell();
        shell.Search = "github";
        Assert.Equal("github", Assert.IsType<EntriesViewModel>(shell.Content).Search);

        shell.GoTo(2);
        shell.GoTo(1);

        Assert.Equal("github", shell.Search);
        Assert.Equal("github", Assert.IsType<EntriesViewModel>(shell.Content).Search);
    }

    [Fact]
    public void Find_goes_to_items_from_another_place()
    {
        using var shell = Shell();
        shell.GoTo(2);
        var searched = 0;
        shell.SearchFocusRequested += (_, _) => searched += shell.Content is EntriesViewModel ? 1 : 0;

        shell.FocusSearch();

        Assert.Equal(1, searched);
    }

    /// <summary>One toast shows at a time at the window's foot: a ready update's notice waits while a toast shows and comes back after it.</summary>
    [Fact]
    public async Task The_update_notice_gives_way_to_a_toast_and_comes_back_after_it()
    {
        using var updater = new Session.QuitIntoUpdateTests.ReadyUpdater();
        using var updates = new AppUpdates(updater, new DesktopPreferences(_fixture.Home), _clock, action => action());
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock) { Updates = updates };
        var told = 0;
        shell.PropertyChanged += (_, e) => told += e.PropertyName == nameof(ShellViewModel.ShowsUpdateNotice) ? 1 : 0;
        Assert.False(shell.ShowsUpdateNotice);

        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(shell.ShowsUpdateNotice);

        shell.ShowToast("Copied the username.", ToastTone.Success);
        Assert.False(shell.ShowsUpdateNotice);

        _clock.Advance(ToastStack.DurationOf("Copied the username."));
        Assert.True(shell.ShowsUpdateNotice);
        Assert.True(told >= 3);
    }

    [Fact]
    public void A_toast_goes_away_on_its_own()
    {
        using var shell = Shell();

        shell.ShowToast("Copied the username.", ToastTone.Success);
        Assert.NotEmpty(shell.Toasts.Shown);

        _clock.Advance(ToastStack.DurationOf("Copied the username."));

        Assert.Empty(shell.Toasts.Shown);
    }

    /// <summary>
    /// The setup prompt has an agent run <c>keypaste setup</c>, so Agents offers it only once this app's keypaste is linked
    /// into a folder on PATH; without a link it is offered only on Windows, whose installer puts keypaste on PATH.
    /// </summary>
    [Theory]
    [InlineData(CliLinkState.ThisCopy, true, true)]
    [InlineData(CliLinkState.ThisCopy, false, false)]
    [InlineData(CliLinkState.Absent, true, false)]
    [InlineData(CliLinkState.OtherCopy, true, false)]
    [InlineData(CliLinkState.Foreign, true, false)]
    public void Agents_offers_the_setup_prompt_only_once_keypaste_is_linked_on_PATH(CliLinkState state, bool onPath, bool offered)
    {
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock) { CliLink = FakeCliLink.At(state, onPath: onPath) };
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);

        Assert.Equal(offered, Assert.IsType<AgentActivityViewModel>(shell.Content).OffersSetupPrompt);
    }

    [Fact]
    public void Without_a_link_Agents_offers_the_setup_prompt_only_on_Windows()
    {
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock) { CliLink = null };
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);

        Assert.Equal(OperatingSystem.IsWindows(), Assert.IsType<AgentActivityViewModel>(shell.Content).OffersSetupPrompt);
    }

    /// <summary>
    /// Copying a run command offers Settings' Link the keypaste command only while a terminal can't find one: nothing is at
    /// the link's path and no other copy is on PATH. Windows has no link to offer, since its installer puts keypaste on PATH.
    /// </summary>
    [Theory]
    [InlineData(CliLinkState.Absent, null, true)]
    [InlineData(CliLinkState.ThisCopy, null, false)]
    [InlineData(CliLinkState.OtherCopy, null, false)]
    [InlineData(CliLinkState.Foreign, null, false)]
    [InlineData(CliLinkState.Absent, "/opt/homebrew/bin/keypaste", false)]
    public async Task Copying_a_run_command_offers_to_link_keypaste_only_where_a_terminal_cannot_find_it(CliLinkState state, string? earlierCopy, bool offered)
    {
        var link = FakeCliLink.At(state, earlierCopy: earlierCopy);
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: _clock) { CliLink = link };
        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);

        await projects.CopyRunCommandAsync("billing");

        if (!offered)
        {
            Assert.DoesNotContain(shell.Toasts.Shown, toast => toast.HasOffer);
            return;
        }

        var shown = Assert.Single(shell.Toasts.Shown);
        Assert.Equal("Link the keypaste command…", shown.Offer!.Label);

        shown.ActCommand.Execute(null);

        var settings = Assert.IsType<SettingsViewModel>(shell.Content);
        await (settings.LinkCliCommand.ExecutionTask ?? Task.CompletedTask);
        Assert.Equal(1, link.Links);
        Assert.Empty(shell.Toasts.Shown);
    }

    [Fact]
    public async Task Copying_a_run_command_offers_no_link_where_the_platform_needs_none()
    {
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: _clock);
        shell.Current = Destinations.Of(DestinationKind.EnvSets);

        await Assert.IsType<EnvSetsViewModel>(shell.Content).CopyRunCommandAsync("billing");

        Assert.Empty(shell.Toasts.Shown);
    }

    [Fact]
    public void Without_an_authority_the_agents_row_has_a_dot_that_is_not_live()
    {
        using var shell = Shell();
        var agents = shell.RailPlaces.Single(item => item.Destination.Kind == DestinationKind.AgentActivity);

        Assert.False(shell.AgentsServing);
        Assert.True(agents.HasDot);
        Assert.False(agents.DotLive);
        Assert.Equal("Agents · Not answering agents", agents.RailTip);
        Assert.False(shell.RailPlaces.Single(item => item.Destination.Kind == DestinationKind.Entries).HasDot);
    }

    [Fact]
    public async Task Share_from_an_item_is_a_dialog_that_shows_the_link_until_Done_and_lists_it_under_settings()
    {
        using var server = new FakeShareServer { Now = _clock.GetUtcNow() };
        TestAccount.SignIn(_fixture.Home);
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: _clock)
        {
            ShareTransport = server,
        };

        shell.ShareCommand.Press(new EntryName("env/billing", "STRIPE_KEY"));
        Assert.True(shell.HasShare);
        Assert.IsType<EntriesViewModel>(shell.Content);
        var share = shell.Share!;
        Assert.Equal("env/billing/STRIPE_KEY", share.SelectedWhat);

        await share.CreateCommand.PressAsync();

        Assert.True(shell.HasShare);
        Assert.True(share.IsMade);
        share.DoneCommand.Execute(null);
        Assert.False(shell.HasShare);

        shell.Current = Destinations.Of(DestinationKind.Sharing);
        var links = Assert.IsType<SharingViewModel>(shell.Content);
        await links.RefreshCommand.PressAsync();
        Assert.Single(links.Rows);
        Assert.False(shell.ShowsHeader);
    }

    [Fact]
    public void Cancel_closes_the_share_dialog_without_a_link()
    {
        using var shell = Shell();

        shell.ShareCommand.Press(new EntryName("Work", "github"));
        shell.Share!.CancelCommand.Press();

        Assert.False(shell.HasShare);
        Assert.Null(shell.Share);
    }

    private ShellViewModel Shell() => new(_session, _fixture.Home, authority: null, clock: _clock);
}
