using Keypaste.Core;
using Keypaste.Core.Linking;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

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
    public void The_sidebar_holds_the_vaults_places_and_its_foot_Security_Agents_and_Settings()
    {
        using var shell = Shell();

        Assert.Equal(["Security", "Agents", "Settings"], shell.FootPlaces.Select(item => item.Title));
        Assert.Equal([1, 2, 3, 4], Destinations.Places.Select(d => d.Shortcut));
        Assert.All(Destinations.All.Where(d => !d.IsPlace), d => Assert.Equal(0, d.Shortcut));
        Assert.Equal(shell.VaultInView.Title, shell.VaultHeading.Title);
        Assert.Equal(["All items 2", "Trash", "Projects", "billing", "Folders", "Work 1"], Titles(shell));
    }

    /// <summary>The kinds leave the sidebar for the list header's All kinds menu, which narrows All items, and Projects and Trash are places of their own.</summary>
    [Fact]
    public void All_kinds_narrows_All_items_to_one_kind_and_Projects_and_Trash_are_places_of_their_own()
    {
        using var shell = Shell();

        var entries = shell.ShowKind(ItemPlace.Logins);
        Assert.Equal("All items", entries.ListTitle);
        Assert.Equal("Logins", entries.KindTitle);
        Assert.Equal("test", shell.VaultHeading.Title);
        Assert.Equal(2, entries.Rows.Count);
        Assert.DoesNotContain(entries.Rows, row => row.Kind == EntryKind.Project);
        Assert.Equal(shell.Place(ItemPlace.All), shell.SelectedSidebarRow);
        Assert.Equal([true], entries.KindChoices.Where(choice => choice.Kind == ItemPlace.Logins).Select(choice => choice.IsChosen));

        // The kind holds while the screen is made again, and All kinds lists All items once more.
        shell.GoTo(2);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        entries = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Equal("Logins", entries.KindTitle);
        entries.ChooseKindCommand.Execute(ItemPlace.All);
        Assert.Equal(2, entries.Rows.Count);

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Trash);
        Assert.IsType<TrashViewModel>(shell.Content);
        Assert.False(shell.HasBack);
        Assert.Equal(shell.Place(ItemPlace.Trash), shell.SelectedSidebarRow);

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);
        Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.False(shell.HasBack);
        Assert.Equal(["billing"], Assert.IsType<EnvSetsViewModel>(shell.Content).Projects);
        Assert.Equal(shell.ProjectRowNamed("billing"), shell.SelectedSidebarRow);
        Assert.Contains(shell.SidebarRows, row => row is ProjectRow { Name: "billing" });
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

        // Taken out, it stays listed while open, as an edit keeps its item, and Favorites stays until the person goes elsewhere.
        listed.Selected = listed.Rows.Single();
        listed.Detail!.ToggleFavoriteCommand.Press();
        favorites = shell.SidebarRows.OfType<PlaceRow>().Single(row => row.IsTop && row.Place == ItemPlace.Favorites);
        Assert.Equal(string.Empty, favorites.Count);
        Assert.Equal(favorites, shell.SelectedSidebarRow);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        Assert.DoesNotContain(shell.SidebarRows, IsFavorites);
    }

    private static bool IsFavorites(object row) => row is PlaceRow { Place: ItemPlace.Favorites };

    /// <summary>Favorites waits for the vault's first starred item, which one in Trash is not.</summary>
    [Fact]
    public void Favorites_shows_from_the_first_star_and_not_for_a_starred_item_in_Trash()
    {
        using var shell = Shell();
        Assert.DoesNotContain(shell.SidebarRows, IsFavorites);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");

        entries.Detail!.ToggleFavoriteCommand.Press();
        Assert.Equal(["All items", "Favorites", "Trash", "Projects"], shell.SidebarRows.Take(4).Select(row => row.ToString()!.Split(',')[0]));

        Assert.Equal(WriteOutcome.Saved, _session.Write(vault => vault.RemoveEntry(new EntryName("Work", "github")), removed => removed == DeletionOutcome.Recycled).Outcome);
        Assert.DoesNotContain(shell.SidebarRows, IsFavorites);
    }

    /// <summary>With its last star gone, leaving Favorites for any place forgets it, so what goes back to the items by itself, such as Find, lists them all.</summary>
    [Fact]
    public void Leaving_Favorites_without_a_star_forgets_it()
    {
        using var shell = Shell();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        entries.Detail!.ToggleFavoriteCommand.Press();
        shell.SelectedSidebarRow = shell.SidebarRows.Single(IsFavorites);
        var listed = Assert.IsType<EntriesViewModel>(shell.Content);
        listed.Selected = listed.Rows.Single();
        listed.Detail!.ToggleFavoriteCommand.Press();
        Assert.Contains(shell.SidebarRows, IsFavorites);

        shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.DoesNotContain(shell.SidebarRows, IsFavorites);

        shell.FocusSearch();
        Assert.Equal(ItemPlace.All, Assert.IsType<EntriesViewModel>(shell.Content).Place);
        Assert.Equal(shell.Place(ItemPlace.All), shell.SelectedSidebarRow);
    }

    /// <summary>
    /// Details' Security's checks and Browser fill leave the item out of Security's checks and hide it from browser fill, each a mark in the
    /// vault KeePassXC reads too, and put it back, each value a choice of two.
    /// </summary>
    [Fact]
    public void Details_marks_leave_an_item_out_of_Securitys_checks_and_hide_it_from_browser_fill_and_put_it_back()
    {
        using var shell = Shell();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var github = new EntryName("Work", "github");
        var detail = entries.Detail!;
        Assert.Equal(("Checked", "Offered"), (detail.ChecksChoice.Value, detail.BrowserFillChoice.Value));
        Assert.Equal(["Checked", "Left out of Security’s checks"], detail.ChecksChoices.Select(choice => choice.Words));
        Assert.Equal(["Offered", "Hidden from browser fill"], detail.BrowserFillChoices.Select(choice => choice.Words));

        Choose(() => detail.ChecksChoice = detail.ChecksChoices[1], detail.ToggleChecksCommand);
        Choose(() => detail.BrowserFillChoice = detail.BrowserFillChoices[1], detail.ToggleBrowserFillCommand);

        Assert.Equal(new ItemExclusions(LeftOutOfChecks: true, HiddenFromBrowsers: true), _session.Unlocked!.ReadExclusions(github));
        Assert.Equal(("Left out", "scan", "Hidden", "eye-off"), (detail.ChecksChoice.Value, detail.ChecksChoice.Icon, detail.BrowserFillChoice.Value, detail.BrowserFillChoice.Icon));

        // Choosing the value in force writes nothing.
        detail.ChecksChoice = detail.ChecksChoices[1];
        Assert.False(detail.ToggleChecksCommand.IsRunning);

        Choose(() => detail.ChecksChoice = detail.ChecksChoices[0], detail.ToggleChecksCommand);
        Choose(() => detail.BrowserFillChoice = detail.BrowserFillChoices[0], detail.ToggleBrowserFillCommand);

        Assert.Equal(new ItemExclusions(false, false), _session.Unlocked!.ReadExclusions(github));
    }

    // A choice made as its list makes it, and the save it starts run to its end.
    private static void Choose(Action choose, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand writes)
    {
        choose();
        Assert.NotNull(writes.ExecutionTask);
        writes.ExecutionTask!.Finish();
    }

    /// <summary>An item a folder hides from browser fill reads Hidden, says why, and offers no change its own mark could make.</summary>
    [Fact]
    public async Task An_item_its_folder_hides_from_browser_fill_reads_Hidden_and_offers_no_change()
    {
        _session.Lock(VaultLockReason.Manual);

        // The lock writes what the unlock saw on a thread of its own; another program saving inside that save's last check and its rename is lost.
        await _session.LockFinished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        ForeignEdit.InFile(_fixture.Path_, TempVault.Password, database =>
            database.RootGroup.GetGroups(true).Single(group => group.Name == "Work").CustomData.Set("BrowserHideEntry", "true"));
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
        }

        using var shell = Shell();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var detail = entries.Detail!;

        Assert.Equal("Hidden", detail.BrowserFillChoice.Value);
        Assert.Equal("Hidden from browser fill by its folder", detail.BrowserFillTip);
        Assert.False(detail.ChoosesBrowserFill);
        Assert.False(detail.ToggleBrowserFillCommand.CanExecute(null));
    }

    /// <summary>The sidebar lists a vault's places and no group, and its All items lists the items of every group together, a project's own variables aside.</summary>
    [Fact]
    public void The_sidebar_lists_no_group_and_All_items_lists_every_groups_items_but_a_projects_variables()
    {
        using var shell = Shell();

        Assert.DoesNotContain("Groups", Titles(shell));
        Assert.DoesNotContain("?", Titles(shell));

        shell.SelectedSidebarRow = shell.Place(ItemPlace.All);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        Assert.Contains(entries.Rows, row => row.GroupPath == "Work");
        Assert.Contains(entries.Rows, row => row.GroupPath.Length == 0);
        Assert.DoesNotContain(entries.Rows, row => row.GroupPath == "env/billing");
    }

    /// <summary>An identity, an SSH key and a Wi-Fi network, which no other kind lists, are listed under Other, the All kinds menu's last.</summary>
    [Fact]
    public void Items_no_other_kind_lists_are_listed_under_Other_last_in_All_kinds()
    {
        var vault = _session.Unlocked!;
        foreach (var (title, kind) in new[] { ("deploy key", ItemKind.SshKey), ("office", ItemKind.Wifi) })
        {
            vault.AddEntry(new VaultEntry { Title = title, Password = "kind-secret", GroupPath = "Work" });
            Assert.True(vault.SetKind(new EntryName("Work", title), kind));
        }

        vault.AddEntry(new VaultEntry { Title = "me", Password = "id-secret", GroupPath = "Work" });
        Assert.True(vault.AddTag(new EntryName("Work", "me"), ItemKinds.IdentityTag));
        vault.AddEntry(new VaultEntry { Title = "wiki", Notes = "read me", GroupPath = "Work" });
        using var shell = Shell();

        Assert.Equal(["All items 6", "Trash", "Projects", "billing", "Folders", "Work 5"], Titles(shell));

        var entries = shell.ShowKind(ItemPlace.Other);
        Assert.Equal("Other", entries.KindTitle);
        Assert.Equal(["deploy key", "me", "office"], entries.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal("3", entries.ListCount);
        Assert.Equal(ItemPlace.Other, entries.KindChoices[^1].Kind);
    }

    private static IEnumerable<string> Titles(ShellViewModel shell) =>
        shell.SidebarRows.Select(row => row switch
        {
            PlaceRow place => place.Count.Length > 0 ? $"{place.Title} {place.Count}" : place.Title,
            SectionRow section => section.Title,
            ProjectRow project => project.Name,
            FolderRow folder => folder.Count.Length > 0 ? $"{folder.Name} {folder.Count}" : folder.Name,
            _ => "?",
        });

    [Fact]
    public void Each_digit_reaches_the_place_in_that_position_and_no_other_digit_does_anything()
    {
        using var shell = Shell();

        Assert.True(shell.GoTo(3));
        Assert.IsType<RecommendationsViewModel>(shell.Content);
        Assert.Equal("Security", shell.SelectedFootPlace?.Title);
        Assert.Null(shell.SelectedSidebarRow);

        Assert.True(shell.GoTo(4));
        Assert.IsType<SettingsViewModel>(shell.Content);

        Assert.True(shell.GoTo(2));
        Assert.IsType<AgentActivityViewModel>(shell.Content);
        Assert.Equal("Agents", shell.SelectedFootPlace?.Title);

        Assert.False(shell.GoTo(5));
        Assert.IsType<AgentActivityViewModel>(shell.Content);
    }

    [Fact]
    public void Security_lists_findings_shared_links_and_the_activity_log_and_keeps_security_selected()
    {
        using var shell = Shell();

        shell.Current = Destinations.Of(DestinationKind.Log);
        Assert.Equal("Security", shell.SelectedFootPlace?.Title);
        Assert.False(shell.HasBack);
        Assert.Equal("Activity log", shell.CurrentTitle);
        Assert.IsType<LogViewModel>(shell.Content);

        shell.OpenSection(SecuritySectionChoice.SharedLinks);
        Assert.IsType<SharingViewModel>(shell.Content);
        Assert.Equal("Shared links", shell.CurrentTitle);
        Assert.Equal("Security", shell.SelectedFootPlace?.Title);

        shell.OpenSection(SecuritySectionChoice.Findings);
        Assert.IsType<RecommendationsViewModel>(shell.Content);
        Assert.Equal(["Findings", "Shared links", "Activity log"], SecuritySectionChoice.All.Select(section => section.Title));
    }

    [Fact]
    public void Settings_opens_each_section_from_its_list_and_keeps_settings_selected()
    {
        using var shell = Shell();
        shell.GoTo(4);
        var settings = Assert.IsType<SettingsViewModel>(shell.Content);
        Assert.Equal(["General", "This vault", "Locking and privacy", "Browser", "Account", "About"], SettingsSectionChoice.All.Select(section => section.Title));

        shell.OpenSettings(SettingsSectionChoice.Browser);
        Assert.Same(settings, shell.Content);
        Assert.Equal(SettingsSectionChoice.Browser, settings.Section);

        shell.OpenSettings(SettingsSectionChoice.About);
        Assert.Same(settings, shell.Content);
        Assert.True(settings.ShowsAbout);

        // Diagnostics opens from About and keeps Settings selected, with no Back of the shell's own.
        settings.ShowDiagnosticsCommand.Execute(null);
        Assert.IsType<DiagnosticsViewModel>(shell.Content);
        Assert.Equal("Settings", shell.SelectedFootPlace?.Title);
        Assert.False(shell.HasBack);
        Assert.Equal(0, shell.Current.Shortcut);

        shell.OpenSettings(SettingsSectionChoice.ThisVault);
        Assert.Equal(SettingsSectionChoice.ThisVault, Assert.IsType<SettingsViewModel>(shell.Content).Section);
    }

    [Fact]
    public void Agents_opens_the_activity_log_under_security()
    {
        using var shell = Shell();
        shell.GoTo(2);

        Assert.IsType<AgentActivityViewModel>(shell.Content).OpenActivityCommand.Press();

        Assert.IsType<LogViewModel>(shell.Content);
        Assert.Equal("Security", shell.SelectedFootPlace?.Title);
    }

    [Fact]
    public void The_sidebar_counts_entries_and_lists_projects_with_their_tagged_entries()
    {
        using var shell = Shell();

        Assert.Equal("2", ((PlaceRow)shell.Place(ItemPlace.All)).Count);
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

    /// <summary>The sidebar lists every project of the vault, choosing one opens it, and the open one is the row chosen.</summary>
    [Fact]
    public void The_sidebar_lists_the_projects_and_choosing_one_switches_to_it()
    {
        ProjectVariables.Set(_session.Unlocked!, "shop", "SHOP_KEY", "shop-value");
        _session.Unlocked!.Save();
        using var shell = Shell();

        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);

        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.Equal(["billing", "shop"], shell.SidebarRows.OfType<ProjectRow>().Select(row => row.Name));
        Assert.Equal(shell.ProjectRowNamed("billing"), shell.SelectedSidebarRow);

        shell.SelectedSidebarRow = shell.ProjectRowNamed("shop");
        Assert.Equal("shop", env.OpenProject?.Name);
        Assert.Equal(shell.ProjectRowNamed("shop"), shell.SelectedSidebarRow);
        Assert.Equal(["SHOP_KEY"], env.OpenProject!.Variables.Select(row => row.Key));

        shell.SelectedSidebarRow = shell.ProjectRowNamed("billing");
        Assert.Equal("billing", env.OpenProject?.Name);
    }

    /// <summary>
    /// With one environment, a second could be neither made nor imported from a file: both lived only in the empty state, hidden
    /// once one existed. Import .env… opens New project whatever the list holds, and its folder start imports the folder's .env.
    /// </summary>
    [Fact]
    public void With_one_environment_another_can_still_be_made_or_imported_from_a_file()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fixture.Home, "second")).FullName;
        var file = Path.Combine(folder, ".env");
        File.WriteAllText(file, "SECOND_KEY=second\n");
        var picker = new FakeVaultFilePicker { DotEnvFolder = folder };
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock, picker: picker);
        shell.SelectedSidebarRow = shell.Place(ItemPlace.Environments);
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        Assert.Single(env.Projects);

        Assert.True(env.BeginImportCommand.CanExecute(null));
        env.BeginImportCommand.Execute(null);
        Assert.True(env.IsAdding);
        env.NewProject = "second";
        env.StartFolderCommand.Execute(null);

        Eventually.Holds(() => env.OpenProject?.Folder.IsReviewingMove == true, TimeSpan.FromSeconds(5), () => env.Error ?? "no review");
        var second = env.OpenProject!;
        Assert.Equal("second", second.Name);
        Assert.Equal("Import .env", second.Folder.ReviewTitle);
        Assert.Equal("dev", second.Folder.ReviewStage);
        second.Folder.ImportKeepCommand.Press();

        Assert.Null(env.Error);
        Assert.Equal(["billing", "second"], env.Projects);
        Assert.Equal(shell.ProjectRowNamed("second"), shell.SelectedSidebarRow);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void New_project_starts_a_project_and_Import_env_opens_the_import_sheet_on_it()
    {
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock, picker: new FakeVaultFilePicker());

        shell.NewProjectCommand.Press();
        Assert.True(Assert.IsType<EnvSetsViewModel>(shell.Content).IsAdding);

        shell.GoTo(1);
        Assert.False(shell.HasImportSheet);
        shell.ImportEnvCommand.Press();
        Assert.True(shell.ImportSheet?.IsDotEnv);
        Assert.Equal("billing", shell.ImportSheet?.Project);
    }

    /// <summary>A second environment is listed while it is open with nothing in it, and its first variable saves it and keeps it open.</summary>
    [Fact]
    public async Task A_second_projects_first_variable_lists_it_and_keeps_it_open()
    {
        using var shell = Shell();
        shell.SelectedSidebarRow = shell.ProjectRowNamed("billing");
        shell.NewProjectCommand.Press();
        var env = Assert.IsType<EnvSetsViewModel>(shell.Content);
        env.NewProject = "second";
        env.ConfirmAddCommand.Press();
        Assert.Equal("second", env.OpenProject?.Name);
        Assert.Equal(["billing", "second"], shell.SidebarRows.OfType<ProjectRow>().Select(row => row.Name));
        Assert.Equal("second", Assert.IsType<ProjectRow>(shell.SelectedSidebarRow).Name);

        await EnvPasting.SaveAsync(env.OpenProject!, "NEW_KEY=v1");

        Assert.Null(env.Error);
        Assert.Same(env, shell.Content);
        Assert.Equal("second", env.OpenProject?.Name);
        Assert.Equal(["billing", "second"], env.Projects);
        Assert.Equal(["billing", "second"], shell.Projects.Select(project => project.Name));
        Assert.Equal(shell.ProjectRowNamed("second"), shell.SelectedSidebarRow);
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

    /// <summary>The ready strip stays in place while a toast floats above it.</summary>
    [Fact]
    public async Task The_update_notice_stays_in_place_with_a_toast()
    {
        using var updater = new Session.QuitIntoUpdateTests.ReadyUpdater();
        using var updates = new AppUpdates(updater, new DesktopPreferences(_fixture.Home), _clock, action => action());
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clock: _clock) { Updates = updates };
        var told = 0;
        shell.PropertyChanged += (_, e) => told += e.PropertyName == nameof(ShellViewModel.ShowsUpdateNotice) ? 1 : 0;
        Assert.False(shell.ShowsUpdateNotice);

        await updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(shell.ShowsUpdateNotice);

        Assert.True(told > 0);
        var ready = told;
        shell.ShowToast("Copied the username.", ToastTone.Success);
        Assert.Single(shell.Toasts.Shown);
        Assert.True(shell.ShowsUpdateNotice);

        _clock.Advance(ToastStack.DurationOf("Copied the username."));
        Assert.True(shell.ShowsUpdateNotice);
        Assert.Empty(shell.Toasts.Shown);
        Assert.Equal(ready, told);
    }

    [Fact]
    public void A_queued_expiry_cannot_remove_a_report_held_and_restarted_or_run_an_old_action()
    {
        var queued = new Queue<Action>();
        using var reports = new ToastStack(_clock, queued.Enqueue);
        var invoked = false;
        reports.Show("Moved.", ToastTone.Success, new ToastAction("Undo", () => invoked = true));
        var toast = Assert.Single(reports.Shown);
        _clock.Advance(ToastStack.DurationOf(toast.Message));
        toast.Hold();
        toast.Release();
        queued.Dequeue()();
        Assert.Same(toast, Assert.Single(reports.Shown));
        _clock.Advance(ToastStack.DurationOf(toast.Message));
        queued.Dequeue()();
        Assert.Empty(reports.Shown);
        toast.ActCommand.Execute(null);
        Assert.False(invoked);
    }

    [Fact]
    public void Lock_withdraws_only_the_owning_vault_s_saved_copy_warnings_even_when_held()
    {
        using var reports = new ToastStack(_clock, action => action());
        reports.SavedCopy("First.", "first");
        reports.SavedCopy("Second.", "second");
        reports.IsHeld = true;
        reports.SavedCopy("Third.", "first");
        reports.KeepReportsFrom(["second"]);
        reports.IsHeld = false;
        Assert.Equal("Second.", Assert.Single(reports.Shown).Message);
        reports.KeepReportsFrom([]);
        Assert.Empty(reports.Shown);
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
        await CopyNewProjectsExampleAsync(shell);

        if (!offered)
        {
            Assert.DoesNotContain(shell.Toasts.Shown, toast => toast.HasOffer);
            return;
        }

        var shown = Assert.Single(shell.Toasts.Shown);
        Assert.Equal("Link the keypaste command…", shown.OfferLabel);

        shown.ActCommand.Execute(null);

        var settings = Assert.IsType<SettingsViewModel>(shell.Content);
        await (settings.LinkCliCommand.ExecutionTask ?? Task.CompletedTask);
        Assert.Equal(1, link.Links);
        Assert.Equal($"{FakeCliLink.Location} now runs this app's keypaste.", Assert.Single(shell.Toasts.Shown).Message);
    }

    private static async Task CopyNewProjectsExampleAsync(ShellViewModel shell)
    {
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Content);
        projects.BeginAddCommand.Execute(null);
        projects.NewProject = "billing-api";
        projects.StartBlankCommand.Execute(null);
        Assert.True(projects.OpenProject!.Setup.IsVisible);
        await projects.OpenProject!.Setup.CopyCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Copying_a_run_command_offers_no_link_where_the_platform_needs_none()
    {
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: _clock);
        shell.Current = Destinations.Of(DestinationKind.EnvSets);

        await CopyNewProjectsExampleAsync(shell);

        Assert.Empty(shell.Toasts.Shown);
    }

    [Fact]
    public void Without_an_authority_the_agents_row_has_a_dot_that_is_not_live()
    {
        using var shell = Shell();
        var agents = shell.FootPlaces.Single(item => item.Destination.Kind == DestinationKind.AgentActivity);

        Assert.False(shell.AgentsServing);
        Assert.True(agents.HasDot);
        Assert.False(agents.DotLive);
        Assert.Equal("Agents · Not answering agents", agents.RailTip);
        Assert.False(shell.FootPlaces.Single(item => item.Destination.Kind == DestinationKind.Recommendations).HasDot);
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
        share.CancelCommand.Execute(null);
        Assert.False(shell.HasShare);

        shell.Current = Destinations.Of(DestinationKind.Sharing);
        var links = Assert.IsType<SharingViewModel>(shell.Content);
        await links.RefreshCommand.PressAsync();
        Assert.Single(links.Rows);
        Assert.False(shell.ShowsHeader);
    }

    /// <summary>A link is recorded in the copy of the vault open once the service has answered, not the one it was asked from.</summary>
    [Fact]
    public async Task A_link_answered_after_a_reload_is_recorded_in_the_open_vault()
    {
        var answered = new TaskCompletionSource();
        using var server = new FakeShareServer { Now = _clock.GetUtcNow(), Held = answered.Task };
        TestAccount.SignIn(_fixture.Home);
        using var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: _clock)
        {
            ShareTransport = server,
        };
        shell.ShareCommand.Press(new EntryName("env/billing", "STRIPE_KEY"));
        var creating = shell.Share!.CreateCommand.ExecuteAsync(null);

        Assert.Equal(ReloadOutcome.Reloaded, _session.Reload().Outcome);
        answered.SetResult();
        await creating;

        Assert.True(shell.Share!.IsMade, shell.Share.Error);
        Assert.Single(new ShareStore(_session.Unlocked!).List());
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

    /// <summary>A save that ends after the lock goes on to show its screen, which would keep the shell.</summary>
    [Fact]
    public void A_disposed_shell_builds_no_screen()
    {
        var shell = Shell();
        shell.Dispose();
        Assert.Null(shell.Content);

        shell.GoTo(2);

        Assert.Null(shell.Content);
    }

    private ShellViewModel Shell() => new(_session, _fixture.Home, authority: null, clock: _clock);
}
