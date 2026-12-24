using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The icon rail the sidebar folds to under 1100 wide, or once the person hides it: 56 px, the same places
/// as icons with the counts hidden and the agent mark kept, Security, Agents and Settings at its foot.
/// </summary>
[Trait("Level", "UI")]
public sealed class IconRailTests
{
    private static RenderedShell Narrow(string name)
    {
        var shell = new RenderedShell(name);
        shell.Window.Width = 820;
        shell.Frame();
        return shell;
    }

    private static Rect Bounds(RenderedShell shell, Control control) =>
        new(control.TranslatePoint(default, shell.Root)!.Value, control.Bounds.Size);

    private static NavItem Foot(RenderedShell shell, DestinationKind kind) =>
        shell.Shell.FootPlaces.Single(place => place.Destination.Kind == kind);

    private static ListBoxItem FootRow(RenderedShell shell, DestinationKind kind) =>
        (ListBoxItem)shell.Named<ListBox>("RailFoot").ContainerFromItem(Foot(shell, kind))!;

    private static ListBoxItem PlaceRow(RenderedShell shell, ItemPlace place) =>
        (ListBoxItem)shell.Named<ListBox>("RailNav").ContainerFromItem(shell.Shell.Place(place))!;

    private static void Key(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    private static AppCommand Command(RenderedShell shell, string header) =>
        shell.Commands.All.Single(command => command.Header == header);

    [Theory]
    [InlineData(1099)]
    [InlineData(820)]
    public Task The_rail_is_56_wide_and_keeps_every_place_as_a_named_icon(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-places-", vault => Assert.True(vault.AddTag(new EntryName(string.Empty, "github"), Favorites.Tag)));
        shell.Window.Width = width;
        shell.Frame();
        var rail = shell.Named<Border>("Rail");

        Assert.Equal(WindowChrome.RailWidth, rail.Bounds.Width);

        foreach (var (place, name, icon) in new[] { (ItemPlace.All, "All items", "layers"), (ItemPlace.Favorites, "Favorites", "star"), (ItemPlace.Environments, "Projects", "box"), (ItemPlace.Trash, "Trash", "trash") })
        {
            var row = PlaceRow(shell, place);
            Assert.Equal(name, AutomationProperties.GetName(row));
            Assert.Equal(name, ToolTip.GetTip(row));
            var drawn = row.GetVisualDescendants().OfType<KpIcon>().Single();
            Assert.Equal(icon, drawn.Icon);
            Assert.Equal(16, drawn.Size);
        }

        foreach (var (kind, name, icon) in new[] { (DestinationKind.Recommendations, "Security", "scan"), (DestinationKind.AgentActivity, "Agents", "shield"), (DestinationKind.Settings, "Settings", "settings") })
        {
            var row = FootRow(shell, kind);
            Assert.StartsWith(name, AutomationProperties.GetName(row), StringComparison.Ordinal);
            Assert.Equal(icon, row.GetVisualDescendants().OfType<KpIcon>().Single().Icon);
        }

        // The counts are hidden, and a project or folder gives way to its group's icon.
        Assert.DoesNotContain(rail.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
        Assert.Contains(shell.Shell.SidebarRows, row => row is ProjectRow);
        Assert.DoesNotContain(shell.Named<ListBox>("RailNav").GetVisualDescendants().OfType<ListBoxItem>(), row => row.DataContext is ProjectRow or FolderRow);
        Assert.True(Bounds(shell, FootRow(shell, DestinationKind.Settings)).Bottom > shell.Root.Bounds.Height - 24);
        Assert.Equal(WindowChrome.TitleBarHeight, Bounds(shell, rail).Y);
    });

    /// <summary>Counting the vault again after a change draws the rail's rows afresh, with nothing where the projects and folders are left out and each group still set apart.</summary>
    [Fact]
    public Task The_rail_keeps_its_places_together_when_the_sidebar_is_counted_again() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-again-", vault =>
        {
            foreach (var folder in new[] { "Home", "Personal", "Work" })
            {
                vault.AddEntry(new VaultEntry { Title = "one", Password = "p", GroupPath = folder });
            }
        });
        shell.Window.Width = 720;
        shell.Window.Height = 520;
        var before = Icons();
        Assert.Equal(["layers", "trash", "box", "folder"], before.Select(row => row.Split(' ')[0]));

        for (var added = 1; added <= 3; added++)
        {
            var title = $"added {added}";
            shell.Session.Write(
                vault =>
                {
                    vault.AddEntry(new VaultEntry { Title = title, Password = "p", GroupPath = "Work" });
                    return true;
                },
                made => made);
            shell.Settle();
            Assert.Equal(before, Icons());
        }

        string[] Icons()
        {
            shell.Frame();
            return [.. shell.Named<ListBox>("RailNav").GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsVisible)
                .OrderBy(row => Bounds(shell, row).Y)
                .Select(row => $"{row.GetVisualDescendants().OfType<KpIcon>().SingleOrDefault()?.Icon ?? "blank"} at {Bounds(shell, row).Y}, keyboard {row.Focusable}")];
        }
    });

    [Fact]
    public Task The_chosen_place_stays_chosen_and_the_arrow_keys_walk_the_places() => HeadlessSession.On(() =>
    {
        using var shell = Narrow("keypaste-rail-keys-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();
        Assert.True(PlaceRow(shell, ItemPlace.All).IsSelected);

        PlaceRow(shell, ItemPlace.All).Focus(NavigationMethod.Directional);
        Key(shell, PhysicalKey.ArrowDown);
        Key(shell, PhysicalKey.ArrowDown);
        Assert.Equal(DestinationKind.EnvSets, shell.Shell.Current.Kind);
        Assert.True(PlaceRow(shell, ItemPlace.Environments).IsSelected);
        Key(shell, PhysicalKey.Home);
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);

        // A screen under a foot place keeps it chosen, and a project keeps Projects chosen.
        shell.Show<SharingViewModel>(DestinationKind.Sharing);
        RenderedShell.Drain();
        Assert.True(FootRow(shell, DestinationKind.Recommendations).IsSelected);

        shell.Shell.SelectedSidebarRow = shell.Shell.ProjectRowNamed("billing");
        RenderedShell.Drain();
        Assert.Equal(DestinationKind.EnvSets, shell.Shell.Current.Kind);
        Assert.False(FootRow(shell, DestinationKind.Recommendations).IsSelected);
    });

    [Fact]
    public Task A_press_on_a_place_goes_there_and_on_All_items_shows_every_item() => HeadlessSession.On(() =>
    {
        using var shell = Narrow("keypaste-rail-press-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        shell.Tap(FootRow(shell, DestinationKind.AgentActivity));
        RenderedShell.Drain();
        Assert.Equal(DestinationKind.AgentActivity, shell.Shell.Current.Kind);

        shell.Tap(PlaceRow(shell, ItemPlace.All));
        RenderedShell.Drain();
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        Assert.Equal(ItemPlace.All, ((EntriesViewModel)shell.Shell.Content!).Place);

        shell.Tap(FootRow(shell, DestinationKind.Settings));
        shell.Frame();
        Assert.Equal(DestinationKind.Settings, shell.Shell.Current.Kind);
    });

    [Fact]
    public Task The_rails_Folders_opens_a_menu_of_the_folders() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-folders-", vault => vault.AddEntry(new Core.VaultEntry { Title = "aws", Password = "x", GroupPath = "Work" }));
        shell.Window.Width = 820;
        shell.Frame();
        var label = (ListBoxItem)shell.Named<ListBox>("RailNav").ContainerFromItem(shell.Shell.SidebarRows.OfType<SectionRow>().Single(row => !row.IsPlace))!;

        shell.Tap(label);
        RenderedShell.Drain();

        var menu = Assert.IsType<ButtonMenu>(Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(label));
        var work = Assert.Single(menu.Items.OfType<MenuItem>());
        Assert.Equal("Work", work.Header);
        Menus.Choose(menu, work);
        RenderedShell.Drain();
        Assert.Equal("Work", Assert.IsType<EntriesViewModel>(shell.Shell.Content).ListTitle);
        menu.Hide();

        shell.Shell.SearchBar.Run("github");
        shell.Frame();
        shell.Tap(label);
        var again = Assert.IsType<ButtonMenu>(Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(label));
        Menus.Choose(again, Assert.Single(again.Items.OfType<MenuItem>()));
        RenderedShell.Drain();
        Assert.False(shell.Shell.SearchBar.HasSearch);
        Assert.Equal(["aws"], shell.Shell.EntriesInView!.Rows.Select(row => row.Title));
    });

    /// <summary>
    /// Leaving by the rail asks first about an Edit's changes or a form's draft that leaving would lose, such as a one-time code being set up,
    /// and Keep holds the rail's place.
    /// </summary>
    [Fact]
    public Task Leaving_by_the_rail_asks_about_an_edit_or_a_forms_draft_whose_Keep_holds_the_rails_place() => HeadlessSession.On(() =>
    {
        using var shell = Narrow("keypaste-rail-draft-");
        shell.Window.Width = 1000;
        shell.Frame();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftUsername = "half typed";
        RenderedShell.Drain();

        shell.Tap(FootRow(shell, DestinationKind.Settings));
        Assert.True(shell.Shell.HasDiscardPrompt, "the rail left an Edit's changes without asking");
        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.Equal(DestinationKind.Settings, shell.Shell.Current.Kind);
        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.NotEqual("half typed", file.Find(new EntryName(string.Empty, "github"))!.Username);
        }

        entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        entries.Detail!.BeginSetTotpCommand.Press();
        entries.Detail.NewTotp.Type('t');
        RenderedShell.Drain();

        shell.Tap(FootRow(shell, DestinationKind.Settings));
        Assert.True(shell.Shell.HasDiscardPrompt, "the rail left a form's draft without asking");
        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();

        Assert.True(entries.Detail.NewTotp.HasValue, "Keep lost the draft");
        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        Assert.True(PlaceRow(shell, ItemPlace.All).IsSelected);
        Assert.False(FootRow(shell, DestinationKind.Settings).IsSelected);
    });

    [Theory]
    [InlineData(true, false, 2, null, "Agents, Answering agents, 2 waiting", "Agents · Answering agents · 2 waiting · 1 connected")]
    [InlineData(true, false, 0, null, "Agents, Answering agents", "Agents · Answering agents · 2 waiting · 1 connected")]
    [InlineData(false, true, 0, "danger", "Agents, Refusing agents", "Agents · Refusing agents · 2 waiting · 1 connected")]
    [InlineData(false, false, 0, "stopped", "Agents, Not answering agents", "Agents · Not answering agents · 2 waiting · 1 connected")]
    public Task Agents_marks_only_warnings_and_says_every_state_in_words(bool live, bool refusing, int waiting, string? dotClass, string name, string tip) => HeadlessSession.On(() =>
    {
        using var shell = Narrow("keypaste-rail-agents-");
        var agents = Foot(shell, DestinationKind.AgentActivity);

        agents.DotLive = live;
        agents.DotDanger = refusing;
        agents.Waiting = waiting;
        agents.Detail = "2 waiting · 1 connected";
        RenderedShell.Drain();

        var row = FootRow(shell, DestinationKind.AgentActivity);
        var dot = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RailAgentsDot");
        Assert.Equal(dotClass is not null, dot.IsEffectivelyVisible);
        if (dotClass is not null)
        {
            Assert.Contains(dotClass, dot.Classes);
        }

        Assert.DoesNotContain("ok", dot.Classes);
        Assert.Equal(name, AutomationProperties.GetName(row));
        Assert.Equal(tip, ToolTip.GetTip(row));
        Assert.Equal("2 waiting · 1 connected", AutomationProperties.GetHelpText(row));
        Assert.False(FootRow(shell, DestinationKind.Settings).GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RailAgentsDot").IsEffectivelyVisible);
    });

    /// <summary>While an agent holds access, Agents draws the agent mark in the full sidebar and on the rail, and says it in words.</summary>
    [Theory]
    [InlineData(1280, "FootNav", "AgentsMark")]
    [InlineData(820, "RailFoot", "RailAgentsMark")]
    public Task Agents_draws_the_agent_mark_while_an_agent_holds_access_and_says_so(int width, string list, string mark) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-agents-access-");
        shell.Window.Width = width;
        shell.Frame();
        var agents = Foot(shell, DestinationKind.AgentActivity);
        var row = (ListBoxItem)shell.Named<ListBox>(list).ContainerFromItem(agents)!;
        Border Mark() => row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == mark);
        Assert.False(Mark().IsEffectivelyVisible);
        Assert.DoesNotContain(Resources.Strings.AnAgentHasAccess, AutomationProperties.GetName(row), StringComparison.Ordinal);

        agents.HasAgentMark = true;
        agents.DotLive = true;
        agents.Waiting = 2;
        agents.Count = "2";
        RenderedShell.Drain();

        Assert.True(Mark().IsEffectivelyVisible);
        Assert.Contains("Answering agents", AutomationProperties.GetName(row), StringComparison.Ordinal);
        Assert.Contains("Answering agents", ToolTip.GetTip(row) as string, StringComparison.Ordinal);
        Assert.Contains("2 waiting", AutomationProperties.GetName(row), StringComparison.Ordinal);
        Assert.Equal(width == 1280, row.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "2"));
        Assert.Contains(Resources.Strings.AnAgentHasAccess, AutomationProperties.GetName(row), StringComparison.Ordinal);
        Assert.Contains(Resources.Strings.AnAgentHasAccess, ToolTip.GetTip(row) as string, StringComparison.Ordinal);
    });

    /// <summary>A project says an agent has access while one holds it to an item of its own, and stops when the access ends.</summary>
    [Fact]
    public Task A_project_draws_the_agent_mark_while_an_agent_holds_access_to_one_of_its_items() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(arrange: vault =>
        {
            Assert.True(vault.AddTag(vault.ReadEntries().Select(EntryName.Of).Single(name => name.Title == "example"), "env:billing"));
            vault.AddEntry(new VaultEntry { Title = "other", Password = "p" });
            Assert.True(vault.AddTag(new EntryName(string.Empty, "other"), "env:site"));
        });
        using var shell = new ShellViewModel(agents.Authority.Session, agents.Fixture.Home, agents.Authority, clock: agents.Clock);
        var view = new ShellView { DataContext = shell };
        agents.Window.Content = view;
        ProjectRow[] Marked() => [.. shell.SidebarRows.OfType<ProjectRow>().Where(row => row.HasAgentMark)];

        Assert.NotNull((await agents.RequestAsync("password"))?.Value);
        RenderedShell.Drain();
        Assert.Empty(Marked());

        agents.Person.AlwaysAllows = true;
        Assert.NotNull((await agents.RequestAsync("password"))?.Value);
        RenderedShell.Drain();
        var billing = Assert.Single(Marked());
        Assert.Equal("billing", billing.Name);
        Assert.Contains(Resources.Strings.AnAgentHasAccess, billing.ToString(), StringComparison.Ordinal);
        var row = view.FindControl<ListBox>("Nav")!.ContainerFromItem(billing)!;
        Assert.True(row.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("agent-mark")).IsEffectivelyVisible);

        // The rail folds the projects into one icon, which carries their mark.
        agents.Window.Width = 800;
        RenderedShell.Drain();
        var mark = view.FindControl<ListBox>("RailNav")!.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RailProjectsMark" && border.DataContext is SectionRow { IsPlace: true });
        Assert.True(mark.IsEffectivelyVisible);

        shell.AccessStrip.EndCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Empty(Marked());
        Assert.DoesNotContain(shell.RailRows.OfType<SectionRow>(), section => section.HasAgentMark);
    });

    [Fact]
    public Task The_rail_shows_a_refusal_beside_access_that_lasts_until_lock() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(width: 860);
        using var shell = new ShellViewModel(agents.Authority.Session, agents.Fixture.Home, agents.Authority, clock: agents.Clock);
        var view = new ShellView { DataContext = shell };
        agents.Window.Content = view;
        agents.Person.AlwaysAllows = true;
        Assert.NotNull((await agents.RequestAsync("password"))?.Value);
        Assert.Single(agents.Authority.UntilLockedHeld());

        var writeLock = KeypasteHome.AuditPath(agents.Fixture.Home) + ".lock";
        using (new FileStream(writeLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await SessionOwnershipTests.RefusedRequestAsync(agents.Authority, agents.Fixture.Path_);
            agents.Clock.Advance(TimeSpan.FromSeconds(1));
            DrawnFrame.AssertDrawn(agents.Window);
            Assert.True(shell.AgentsRefusing);
            Assert.True(shell.AccessStrip.IsShown);
            var place = shell.FootPlaces.Single(place => place.Destination.Kind == DestinationKind.AgentActivity);
            var row = Assert.IsType<ListBoxItem>(view.FindControl<ListBox>("RailFoot")!.ContainerFromItem(place));
            var name = AutomationProperties.GetName(row);
            Assert.Contains("Refusing agents", name, StringComparison.Ordinal);
            Assert.Contains(Resources.Strings.AnAgentHasAccess, name, StringComparison.Ordinal);

            Rect Mark(string id)
            {
                var mark = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == id);
                Assert.True(mark.IsEffectivelyVisible);
                return new Rect(mark.Bounds.Size).TransformToAABB(mark.TransformToVisual(row)!.Value);
            }

            var access = Mark("RailAgentsMark");
            var refusal = Mark("RailAgentsDot");
            Assert.True(access.Width >= 8 && access.Height >= 8);
            Assert.True(refusal.Width >= 6 && refusal.Height >= 6);
            Assert.True(new Rect(row.Bounds.Size).Contains(access));
            Assert.True(new Rect(row.Bounds.Size).Contains(refusal));
            Assert.False(access.Intersects(refusal), $"access at {access}, refusal at {refusal}");
        }
    });

    /// <summary>The rail hides the counts, so Security's says itself in its name and its tooltip.</summary>
    [Fact]
    public Task Security_says_its_count_in_words_where_the_rail_hides_it() => HeadlessSession.On(() =>
    {
        using var shell = Narrow("keypaste-rail-security-");
        var security = Foot(shell, DestinationKind.Recommendations);

        security.Count = "3";
        RenderedShell.Drain();

        Assert.Equal("Security, 3", AutomationProperties.GetName(FootRow(shell, DestinationKind.Recommendations)));
        Assert.DoesNotContain(FootRow(shell, DestinationKind.Recommendations).GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(820)]
    [InlineData(1280)]
    public Task Agents_warns_with_distinct_shapes_and_shows_no_dot_when_answering(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-agents-marks-");
        shell.Window.Width = width;
        shell.Frame();
        var agents = Foot(shell, DestinationKind.AgentActivity);

        var row = Assert.IsType<ListBoxItem>(shell.Named<ListBox>(width == 820 ? "RailFoot" : "FootNav").ContainerFromItem(agents));
        var mark = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name is "RailAgentsDot" or "AgentsDot");
        bool[] ShapeWhile(bool live, bool refusing, string words)
        {
            agents.DotLive = live;
            agents.DotDanger = refusing;
            RenderedShell.Drain();
            Assert.Contains(words, AutomationProperties.GetName(row), StringComparison.Ordinal);
            Assert.Contains(words, ToolTip.GetTip(row) as string, StringComparison.Ordinal);
            Assert.Equal(!live, mark.IsEffectivelyVisible);
            var frame = shell.Frame();
            return live ? [] : frame.Shape(frame.Of(mark, shell.Window));
        }

        var refusing = ShapeWhile(live: false, refusing: true, "Refusing agents");
        ShapeWhile(live: true, refusing: false, "Answering agents");
        var stopped = ShapeWhile(live: false, refusing: false, "Not answering agents");

        // Both warnings must read against the background and differ even without colour.
        const int leastDifferentPixels = 3;
        int Difference(bool[] one, bool[] other) => one.Zip(other).Count(pair => pair.First != pair.Second);
        Assert.True(stopped.Count(pixel => pixel) >= leastDifferentPixels);
        Assert.True(refusing.Count(pixel => pixel) >= leastDifferentPixels);
        Assert.True(Difference(stopped, refusing) >= leastDifferentPixels, $"stopped and refusing differ by {Difference(stopped, refusing)} pixels of shape");
    });

    [Fact]
    public Task Hide_sidebar_folds_it_to_the_rail_says_the_way_back_and_holds_at_every_wide_width() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-hide-");
        shell.Window.Width = 1280;
        shell.Frame();
        var rail = shell.Named<Border>("Rail");
        var hide = Command(shell, "Hide sidebar");
        shell.Named<ListBox>("Nav").ContainerFromItem(shell.Shell.SelectedSidebarRow!)!.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        hide.Run();
        shell.Frame();
        RenderedShell.Drain();

        Assert.Equal("Show sidebar", hide.HeaderNow);
        Assert.True(rail.IsEffectivelyVisible);
        Assert.False(shell.Named<Border>("Sidebar").IsEffectivelyVisible);
        Assert.Equal(WindowChrome.RailWidth, shell.Named<Grid>("BodyColumns").ColumnDefinitions[0].Width.Value);
        Assert.True(PlaceRow(shell, ItemPlace.All).IsFocused, "the keyboard goes to the same place on the rail");

        shell.Window.Width = 1600;
        shell.Frame();
        Assert.False(shell.Named<Border>("Sidebar").IsEffectivelyVisible, "the choice holds at every wide width");

        hide.Run();
        shell.Frame();
        RenderedShell.Drain();

        Assert.True(shell.Named<Border>("Sidebar").IsEffectivelyVisible);
        Assert.False(shell.Shell.SidebarHidden);
        Assert.Equal(WindowChrome.SidebarWidth, shell.Named<Grid>("BodyColumns").ColumnDefinitions[0].Width.Value);
    });

    /// <summary>The sidebar stands beside every place, Agents, Security and Settings included, as the three panes do.</summary>
    [Fact]
    public Task Agents_Security_and_Settings_keep_the_sidebar() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-wide-");
        shell.Window.Width = 1280;
        shell.Frame();

        foreach (var kind in new[] { DestinationKind.AgentActivity, DestinationKind.Recommendations, DestinationKind.Settings })
        {
            shell.Shell.Current = Destinations.Of(kind);
            shell.Frame();
            Assert.True(shell.Named<Border>("Sidebar").IsEffectivelyVisible);
            Assert.True(FootRowIn(shell, "FootNav", kind).IsSelected);
            Assert.Null(shell.Named<ListBox>("Nav").SelectedItem);
        }
    });

    private static ListBoxItem FootRowIn(RenderedShell shell, string list, DestinationKind kind) =>
        (ListBoxItem)shell.Named<ListBox>(list).ContainerFromItem(Foot(shell, kind))!;

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task The_activity_logs_sentence_reads_whole_beside_the_rail(int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        using var shell = new RenderedShell("keypaste-rail-log-");
        using var home = new TempAuditHome();
        home.Append("env/dev/STRIPE_KEY");
        Directory.CreateDirectory(Path.GetDirectoryName(KeypasteHome.AuditPath(shell.Home))!);
        File.Copy(home.LogPath, KeypasteHome.AuditPath(shell.Home), overwrite: true);
        shell.Window.Width = 820 * percent / 100d;
        var log = shell.Show<LogViewModel>(DestinationKind.Log);
        log.RefreshCommand.Press();
        shell.Frame();

        var page = shell.Named<Grid>("LogPage").FindAncestorOfType<ScrollViewer>()!;
        Assert.True(page.Extent.Width <= page.Viewport.Width, "the log scrolls sideways");
        var sentence = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.IsEffectivelyVisible && block.Name == "RowSentence");
        Assert.All(sentence.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{log.Rows[0].Sentence} is cut"));
        Assert.Equal(log.Rows[0].Sentence, ToolTip.GetTip(sentence));
    });

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task A_projects_note_keeps_the_name_it_points_to_beside_the_rail(int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        using var shell = new RenderedShell("keypaste-rail-env-note-", vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", "SHARED", "value");
            ProjectVariables.Set(vault, "billing", "staging", "OTHER", "value");
        });
        shell.Window.Width = 820 * percent / 100d;
        shell.Shell.SelectedSidebarRow = shell.Shell.ProjectRowNamed("billing");
        shell.Frame();

        var note = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(block => block.IsEffectivelyVisible && block.Text == "set in staging");
        Assert.All(note.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, "the note is cut"));
        var overprints = ReachableControls.Problems(shell.Window).Where(problem => problem.Contains("overprints", StringComparison.Ordinal)).ToList();
        Assert.True(overprints.Count == 0, string.Join(Environment.NewLine, overprints));
    });

    [Fact]
    public Task Under_zoom_the_breakpoints_read_design_pixels() => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(200);
        using var shell = new RenderedShell("keypaste-rail-zoom-");
        shell.Window.Width = 2100;
        shell.Window.Height = 1100;
        shell.Frame();

        Assert.True(shell.Shell.IsNarrow);
        Assert.Equal(WindowChrome.RailWidth, shell.Named<Border>("Rail").Bounds.Width);
        Assert.Equal(16, PlaceRow(shell, ItemPlace.All).GetVisualDescendants().OfType<KpIcon>().Single().Size);

        shell.Window.Width = 2300;
        shell.Frame();
        Assert.False(shell.Shell.IsNarrow);
        Assert.True(shell.Shell.ShowsSidebar);
    });
}
