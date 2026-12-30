using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Search;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

[Trait("Level", "UI")]
public sealed class PaneWidthsTests
{
    private const string _project = "keypaste-services";
    private const string _item = ".env.newsletter";
    private const string _folder = "KeePassXC-Browser";

    private static void Seed(Vault vault)
    {
        foreach (var title in new[] { _item, ".env.release", ".env" })
        {
            var name = new EntryName(string.Empty, title);
            vault.AddEntry(new VaultEntry { Title = title });
            Assert.True(vault.SetFields(name, [new FieldWrite("NEWSLETTER_FROM", "news@example.test", Type: FieldType.Text)]));
            vault.AddTag(name, $"env:{_project}:dev");
        }

        vault.AddEntry(new VaultEntry { GroupPath = _folder, Title = "Example" });
    }

    private static EntriesViewModel Open(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _item);
        shell.Settle();
        return entries;
    }

    private static Rect Bounds(RenderedShell shell, Control part) =>
        new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(shell.Window)!.Value);

    /// <summary>A larger text size gives the panes widths between two pixels, where a sentence can lose a line and what stands under it must follow.</summary>
    [Fact]
    public Task What_stands_under_a_sentence_follows_it_at_every_width_as_the_window_grows() => HeadlessSession.On(() =>
    {
        var sentence = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = string.Join(' ', Enumerable.Repeat("Used DATABASE_URL from .env by rule", 30)) };
        var under = new Border { Height = 10 };
        var panes = new ListDetail { Children = { new Border(), new StackPanel { Children = { sentence, under } } } };
        var heights = new HashSet<double>();

        for (var third = 2100; third < 3600; third++)
        {
            panes.Measure(new Size(third / 3d, 500));
            // Now and then the window has grown between the two.
            panes.Arrange(new Rect(0, 0, Math.Ceiling(third / 3d) + (third % 5 == 0 ? 1 : 0), 500));
            heights.Add(sentence.DesiredSize.Height);
            Assert.Equal(sentence.DesiredSize.Height, under.Bounds.Top);
        }

        Assert.True(heights.Count > 1, "the sentence never lost a line");
    });

    [Theory]
    [InlineData(1100, false)]
    [InlineData(1100, true)]
    [InlineData(1280, false)]
    [InlineData(1280, true)]
    public Task The_title_and_its_editor_keep_the_space_before_the_actions(int width, bool editing) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-room-", Seed);
        shell.Window.Width = width;
        Open(shell);
        var pane = shell.Named<ContentControl>("EntryPane");
        // Hold the item pane at its narrowest three-pane width to check the title independently of the columns.
        if (width == 1280)
        {
            pane.Width = 660;
            shell.Settle();
            Assert.Equal(660, pane.Bounds.Width);
        }

        Assert.True(shell.Named<Button>("CopyAsDotEnv").IsEffectivelyVisible);
        if (editing)
        {
            shell.Tap(shell.Named<Button>("EditItem"));
        }

        Control shown = editing ? shell.Named<TextBox>("DraftTitle") : shell.Named<TextBlock>("EntryTitle");
        var subtitle = shell.Named<TextBlock>("ItemSubtitle");
        Assert.True(shown.IsEffectivelyVisible);
        var field = shown.FindAncestorOfType<FieldCell>()!;
        var slot = field.GetVisualDescendants().OfType<HoverActions>().Single();
        Assert.Null(field.Actions);
        var heading = Bounds(shell, shown);
        var project = Bounds(shell, subtitle);
        var toolbar = Bounds(shell, shell.Named<StackPanel>("ItemToolbar"));
        var where = $"pane {pane.Bounds.Width}, heading {heading}, project {project}, toolbar {toolbar}, slot {slot.Bounds.Width} visible {slot.IsVisible}";
        if (shown is TextBlock title)
        {
            Assert.Equal(_item, title.Text);
            Assert.False(title.TextLayout.TextLines.Any(line => line.HasCollapsed), $"the title is cut at {where}");
        }
        else
        {
            var editor = Assert.IsType<TextBox>(shown);
            Assert.True(editor.Focus(NavigationMethod.Tab));
            Assert.Equal(_item, editor.Text);
        }

        Assert.Equal(_project, subtitle.Text);
        Assert.False(subtitle.TextLayout.TextLines.Any(line => line.HasCollapsed), $"the project is cut at {where}");
        Assert.Equal(project.Left, heading.Left);
        Assert.True(Math.Abs(project.Right - heading.Right) <= 1, $"the title reserves room for missing actions at {where}");
        Assert.True(heading.Right < toolbar.Left, where);
        Assert.True(toolbar.Right <= Bounds(shell, pane).Right, where);
        var actions = editing ? new[] { "CancelEdit", "SaveEdit" } : ["CopyAsDotEnv", "EditItem", "ShareItem", "FavoriteItem", "EntryMenu"];
        var previous = heading.Right;
        foreach (var name in actions)
        {
            var button = shell.Named<Button>(name);
            var bounds = Bounds(shell, button);
            Assert.True(button.IsEffectivelyVisible && bounds.Width > 0 && bounds.Height > 0, name);
            Assert.True(bounds.Left > previous && toolbar.Contains(bounds), $"{name} overlaps a neighbour at {where}");
            Assert.Equal(toolbar.Center.Y, bounds.Center.Y, 1);
            previous = bounds.Right;
        }

        if (!editing)
        {
            Assert.True(shell.Named<Button>(actions[0]).Focus(NavigationMethod.Tab));
            foreach (var name in actions.Skip(1))
            {
                shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                RenderedShell.Drain();
                Assert.True(shell.Named<Button>(name).IsFocused, $"Tab missed {name} at {width}");
            }
        }

        Assert.Null(shell.Clipboard.Content);
    });

    [Fact]
    public Task The_sidebar_and_list_grow_together_and_yield_to_the_rail_and_back_button() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-widths-", Seed);
        Open(shell);
        var edit = shell.Named<Button>("EditItem");
        Assert.True(edit.Focus(NavigationMethod.Tab));
        var list = shell.Named<Border>("ListColumn");
        var pane = shell.Named<ContentControl>("EntryPane");
        foreach (var (width, sidebar, items) in new[]
        {
            (1280, 244, 320), (1190, 226, 276), (1100, 208, 232),
            (1099, 56, 320), (860, 56, 320), (859, 56, 0), (1100, 208, 232), (1440, 244, 320),
        })
        {
            shell.Window.Width = width;
            shell.Settle();
            var rail = width < WindowChrome.RailBelow;
            Assert.Equal(rail, shell.Named<Border>("Rail").IsEffectivelyVisible);
            Assert.NotEqual(rail, shell.Named<Border>("Sidebar").IsEffectivelyVisible);
            Assert.Equal(sidebar, shell.Named<Border>(rail ? "Rail" : "Sidebar").Bounds.Width);
            Assert.Equal(items > 0, list.IsEffectivelyVisible);
            if (items > 0)
            {
                Assert.Equal(sidebar, Bounds(shell, list).Left);
                Assert.Equal(items, list.Bounds.Width);
            }

            Assert.Equal(sidebar + items, Bounds(shell, pane).Left);
            Assert.Equal(width - sidebar - items, pane.Bounds.Width);
            Assert.Equal(items == 0, shell.Named<Button>("BackToList").IsEffectivelyVisible);
            Assert.True(edit.IsFocused, $"the Edit button lost focus at {width}");
        }
    });

    [Fact]
    public Task Spacing_yields_before_the_names_counts_and_marks() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sidebar-insets-", Seed, new string('n', 100) + ".kdbx");
        var entries = Open(shell);
        var agents = shell.Shell.FootPlaces.Single(place => place.Destination.Kind == DestinationKind.AgentActivity);
        agents.HasAgentMark = true;
        agents.DotLive = true;
        agents.Waiting = 2;
        agents.Count = "2";
        ShowRecentAccess(entries.Selected!);
        shell.Settle();
        var sidebar = shell.Named<Border>("Sidebar");
        var heading = shell.Named<Button>("VaultHeading");
        var vault = shell.Named<TextBlock>("VaultTitle");
        var chevron = heading.GetVisualDescendants().OfType<KpIcon>().Single();
        var nav = shell.Named<ListBox>("Nav");
        var foot = (ListBoxItem)shell.Named<ListBox>("FootNav").ContainerFromItem(agents)!;
        var project = nav.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == _project);
        var folder = nav.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == _folder);
        var row = project.FindAncestorOfType<ListBoxItem>()!;
        var count = folder.FindAncestorOfType<ListBoxItem>()!.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("place-count"));
        var icon = row.GetVisualDescendants().OfType<KpIcon>().Single();
        var originalSize = project.FontSize;

        foreach (var (width, inset, padding, gap) in new[] { (1280, 10, 12, 8), (1190, 8, 10, 7), (1100, 6, 8, 6), (1280, 10, 12, 8) })
        {
            shell.Window.Width = width;
            shell.Settle();
            Assert.True(Bounds(shell, heading).Contains(Bounds(shell, chevron)),
                $"the vault menu arrow {Bounds(shell, chevron)} leaves its button {Bounds(shell, heading)} at {width}");
            Assert.True(Bounds(shell, vault).Right < Bounds(shell, chevron).Left);
            Assert.Equal(shell.Session.VaultPath, ToolTip.GetTip(heading));
            Assert.Equal(inset, Bounds(shell, row).Left);
            Assert.Equal(padding, Bounds(shell, icon).Left - Bounds(shell, row).Left);
            Assert.Equal(gap, Bounds(shell, project).Left - Bounds(shell, icon).Right);
            Assert.Equal(gap, Bounds(shell, count).Left - Bounds(shell, folder).Right);
            Assert.Equal(originalSize, project.FontSize);
            Assert.Equal("1", count.Text);
            foreach (var label in new[] { project, count, folder })
            {
                Assert.True(label.IsEffectivelyVisible && Bounds(shell, sidebar).Contains(Bounds(shell, label)));
                Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{label.Text} is cut at {width}"));
            }

            var mark = foot.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "AgentsMark");
            Assert.True(mark.IsEffectivelyVisible && Bounds(shell, foot).Contains(Bounds(shell, mark)));
            Assert.Contains("2 waiting", AutomationProperties.GetName(foot), StringComparison.Ordinal);
            var waiting = foot.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == "2");
            Assert.True(Bounds(shell, waiting).Left > Bounds(shell, mark).Right);
            var access = shell.Named<Border>("ListColumn").GetVisualDescendants().OfType<Border>()
                .Single(mark => mark.Name == "RowAgentMark" && ReferenceEquals(mark.DataContext, entries.Selected));
            Assert.True(access.IsEffectivelyVisible && Bounds(shell, shell.Named<Border>("ListColumn")).Contains(Bounds(shell, access)));
            Assert.NotEmpty(AutomationProperties.GetName(access)!);
        }
    });

    [Fact]
    public Task Every_list_in_the_shell_uses_the_available_room_and_a_locked_vault_keeps_the_full_sidebar() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-place-widths-", secondVault: "other");
        shell.Window.Width = 1100;
        foreach (var kind in new[]
        {
            DestinationKind.Settings, DestinationKind.Diagnostics, DestinationKind.Log, DestinationKind.Recommendations,
            DestinationKind.Sharing, DestinationKind.AgentActivity, DestinationKind.Trash, DestinationKind.Entries,
        })
        {
            shell.Shell.Current = Destinations.Of(kind);
            shell.Settle();
            var side = shell.Named<Border>("Sidebar");
            var content = shell.Named<Border>("ContentArea");
            var split = content.FindDescendantOfType<ListDetail>();
            Assert.Equal(208, side.Bounds.Width);
            Assert.NotNull(split);
            Assert.True(split.Children[0].IsEffectivelyVisible);
            Assert.Equal(232, split.Children[0].Bounds.Width);
            Assert.Equal(660, split.Children[1].Bounds.Width);
            Assert.Equal(side.Bounds.Width, Bounds(shell, split).Left);

            var search = Bounds(shell, shell.Named<Control>("SearchBar"));
            Assert.InRange(Math.Abs(search.Center.X - (shell.Window.Bounds.Width / 2)), 0, 0.5);
        }

        var other = shell.Shell.VaultMenuRows.Single(row => row.Title == "other");
        await shell.Shell.LockAloneAsync(other.Vault);
        shell.Shell.ShowVaultFromMenuCommand.Execute(other);
        shell.Settle();
        Assert.True(shell.Shell.VaultInView.IsLocked);
        Assert.Null(shell.Named<Border>("ContentArea").FindDescendantOfType<ListDetail>());
        Assert.Equal(244, shell.Named<Border>("Sidebar").Bounds.Width);
    });

    [Fact]
    public Task A_named_connection_keeps_its_mark_and_state_beside_its_name() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-agent-room-");
        using var sample = new AgentsSample().WithClaude();
        shell.Shell.AgentsOf = _ => (sample, sample);
        shell.Show<AgentsViewModel>(DestinationKind.AgentActivity);
        var agents = shell.Named<ListBox>("AgentRows");
        shell.Settle();
        var agent = Assert.IsType<AgentListRow>(Assert.Single(agents.Items));
        var mark = agents.GetVisualDescendants().OfType<Border>().Single(part => part.Classes.Contains("agent-mark"));
        var state = agents.GetVisualDescendants().OfType<TextBlock>().Single(part => part.Classes.Contains("row-state"));
        foreach (var width in new[] { 1280, 1100, 1280 })
        {
            shell.Window.Width = width;
            shell.Settle();
            Assert.True(agent.InSession && mark.IsEffectivelyVisible);
            Assert.True(mark.Bounds.Width > 0 && Bounds(shell, mark).Right < Bounds(shell, state).Left,
                $"mark {Bounds(shell, mark)} against state {Bounds(shell, state)} at {width}");
            Assert.True(Bounds(shell, agents).Contains(Bounds(shell, state)));
            Assert.Equal(agent.State, state.Text);
            Assert.DoesNotContain(state.TextLayout.TextLines, line => line.HasCollapsed);
        }
    });

    [Fact]
    public Task A_longer_item_name_keeps_its_agent_mark_and_warning_in_the_list() => HeadlessSession.On(() =>
    {
        const string title = ".env.release-candidate";
        using var shell = new RenderedShell("keypaste-list-marks-", vault => vault.AddEntry(new VaultEntry { Title = title }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = entries.Rows.Single(item => item.Title == title);
        ShowRecentAccess(row);
        row.NeedsAttention = true;
        shell.Settle();
        var list = shell.Named<Border>("ListColumn");
        var mark = shell.Named<Border>("RowAgentMark");
        var grid = mark.GetVisualAncestors().OfType<Grid>().Single(grid => grid.Classes.Contains("item-row"));
        var dot = grid.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "AttentionDot");
        var name = grid.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("row-title"));
        foreach (var width in new[] { 1280, 1100, 1280 })
        {
            shell.Window.Width = width;
            shell.Settle();
            Assert.Equal(width == 1100 ? 232 : 320, list.Bounds.Width);
            Assert.True(Bounds(shell, name).Right < Bounds(shell, mark).Left);
            Assert.InRange(Bounds(shell, mark).Left - (Bounds(shell, name).Left + name.TextLayout.WidthIncludingTrailingWhitespace), 0, 12);
            Assert.Equal(width == 1100, name.TextLayout.TextLines.Any(line => line.HasCollapsed));
            Assert.True(mark.IsEffectivelyVisible && dot.IsEffectivelyVisible);
            Assert.True(Bounds(shell, list).Contains(Bounds(shell, mark)), $"the agent mark {Bounds(shell, mark)} leaves {Bounds(shell, list)}");
            Assert.True(Bounds(shell, list).Contains(Bounds(shell, dot)), $"the warning {Bounds(shell, dot)} leaves {Bounds(shell, list)}");
            Assert.True(Bounds(shell, dot).Left > Bounds(shell, mark).Right);
            Assert.NotNull(ToolTip.GetTip(dot));
            Assert.NotEmpty(AutomationProperties.GetName(mark)!);
        }
    });

    [Theory]
    [InlineData(null, 12, false)]
    [InlineData(_folder, 1, false)]
    [InlineData(_folder, 12, false)]
    [InlineData("A long folder name for browser integration settings", 12, false)]
    [InlineData("A long folder name for browser integration settings", 12, true)]
    public Task The_folder_title_leaves_room_for_its_count_and_the_sort_menu(string? folder, int items, bool rightToLeft) => HeadlessSession.On(() =>
    {
        using var mirrored = rightToLeft ? PseudoLocale.RightToLeft() : null;
        using var shell = new RenderedShell("keypaste-list-menu-", vault =>
        {
            for (var i = 0; i < items; i++)
            {
                vault.AddEntry(new VaultEntry { GroupPath = folder ?? _folder, Title = $"Example {i}" });
            }
        });
        if (folder is not null)
        {
            shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == folder);
            shell.Settle();
        }

        var entries = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var list = shell.Named<Border>("ListColumn");
        var title = shell.Named<TextBlock>("ListTitle");
        var count = shell.Named<TextBlock>("ListCount");
        var sort = shell.Named<Button>("SortMenu");
        var order = sort.GetVisualDescendants().OfType<TextBlock>().Single();
        var chevron = sort.GetVisualDescendants().OfType<KpIcon>().Single();
        var name = folder ?? "All items";
        var total = folder is null ? entries.Rows.Count : items;
        Assert.Equal(name, title.Text);
        Assert.Equal(name, ToolTip.GetTip(title));
        Assert.Equal(total.ToString(System.Globalization.CultureInfo.InvariantCulture), count.Text);

        CheckHeader(1280, "Recent");
        CheckHeader(1100, "Recent");
        Assert.True(sort.Focus(NavigationMethod.Tab));
        shell.Tap(chevron);
        var menu = Assert.IsAssignableFrom<MenuFlyout>(sort.Flyout);
        Assert.True(menu.IsOpen);
        Menus.Choose(menu, Menus.Rows(menu).Single(row => Equals(row.Header, "Changed")));
        CheckHeader(1100, "Changed");
        shell.Tap(order);
        Assert.True(menu.IsOpen);
        menu.Hide();
        Menus.WaitOutTheExit(menu);
        CheckHeader(1280, "Changed");

        void CheckHeader(int width, string expectedOrder)
        {
            shell.Window.Width = width;
            shell.Settle();
            Assert.Equal(width, shell.Window.Bounds.Width);
            Assert.Equal(width == 1100 ? 232 : 320, list.Bounds.Width);
            var pane = Bounds(shell, list);
            var header = Bounds(shell, sort.FindAncestorOfType<Grid>()!);
            var heading = Bounds(shell, title);
            var number = Bounds(shell, count);
            var button = Bounds(shell, sort);
            var where = $"at {width}, pane {pane}, title {heading}, count {number}, sort {button}, order {Bounds(shell, order)}, chevron {Bounds(shell, chevron)}";
            Assert.True(pane.Contains(button) && header.Contains(button), where);
            // A press briefly scales the drawn button. Its layout must still reach the trailing edge.
            Assert.Equal(header.Width, sort.Bounds.Right);
            Assert.Equal(rightToLeft ? header.Right : header.Left, rightToLeft ? heading.Right : heading.Left);
            Assert.True(title.IsEffectivelyVisible && heading.Width > 0 && pane.Contains(heading), where);
            Assert.True(count.IsEffectivelyVisible && number.Width > 0 && pane.Contains(number), where);
            Assert.Equal(8, rightToLeft ? heading.Left - number.Right : number.Left - heading.Right);
            Assert.True(rightToLeft ? number.Left >= button.Right : number.Right <= button.Left, where);
            Assert.True(order.IsEffectivelyVisible && button.Contains(Bounds(shell, order)), where);
            Assert.True(chevron.IsEffectivelyVisible && button.Contains(Bounds(shell, chevron)), where);
            Assert.Equal(expectedOrder, order.Text);
            Assert.Contains(expectedOrder, AutomationProperties.GetName(sort), StringComparison.Ordinal);
            Assert.Equal(name, ControlAutomationPeer.CreatePeerForElement(title).GetName());
            foreach (var label in new[] { count, order })
            {
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(label.TextLayout.Width <= label.Bounds.Width + 0.5, where);
            }

            var trimmed = folder is not null && (width == 1100 || folder != _folder);
            Assert.Equal(trimmed, title.TextLayout.TextLines.Any(line => line.HasCollapsed));
            Assert.True(trimmed || heading.Width <= Math.Ceiling(title.TextLayout.Width) + 1, where);
        }
    });

    [Theory]
    [InlineData("VaultHeading", false, -11)]
    [InlineData("KindMenu", false, 4)]
    [InlineData("SortMenu", true, 4)]
    [InlineData("EntryMenu", true, 4)]
    public Task Menus_follow_their_buttons_as_the_sidebar_yields(string name, bool right, int gap) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-kind-position-", Seed);
        Open(shell);
        var button = shell.Named<Button>(name);
        var (menu, _) = shell.OpenMenu(name);
        foreach (var width in new[] { 1280, 1190, 1100, 1280 })
        {
            shell.Window.Width = width;
            shell.Settle();
            CheckPosition();
        }

        menu.Hide();
        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
        shell.Window.Width = 1100;
        shell.Settle();
        Assert.Same(menu, shell.OpenMenu(name).Menu);
        CheckPosition();

        void CheckPosition()
        {
            Assert.True(menu.IsOpen);
            var chrome = Menus.Presenter(menu).GetVisualDescendants().OfType<Border>().First();
            var under = button.PointToScreen(new Point(right ? button.Bounds.Width : 0, button.Bounds.Height));
            var top = chrome.PointToScreen(new Point(right ? chrome.Bounds.Width : 0, 0));
            Assert.InRange(top.X, under.X - 1, under.X + 1);
            Assert.Equal(under.Y + gap, top.Y);
        }
    });

    /// <summary>Centred on the window at its width, or narrower where the title bar's ends leave less; once the list and the item stack, in all the room between those ends, which Windows' wider buttons take more of.</summary>
    [Theory]
    [InlineData(false, DesktopSystem.MacOS)]
    [InlineData(true, DesktopSystem.MacOS)]
    [InlineData(false, DesktopSystem.Windows)]
    [InlineData(true, DesktopSystem.Windows)]
    [InlineData(false, DesktopSystem.Linux)]
    [InlineData(true, DesktopSystem.Linux)]
    public Task A_filled_search_and_its_menu_keep_their_focus_and_alignment(bool filter, object system) => HeadlessSession.On(() =>
    {
        using var restore = new DrawnAs((DesktopSystem)system);
        using var shell = new RenderedShell("keypaste-search-position-", Seed);
        Open(shell);
        var search = shell.Named<TextBox>("TitleSearch");
        Assert.True(search.Focus(NavigationMethod.Tab));
        WindowInput.Type(shell.Window, "news");
        shell.Settle();
        if (filter)
        {
            shell.Tap(shell.Named<Button>("FilterButton"));
        }

        var popup = shell.Named<Popup>(filter ? "FilterPopup" : "DropdownPopup");
        var focused = filter ? shell.Named<TextBox>("FormTitle") : search;
        foreach (var width in new[] { 1280, 1190, 1100, 1099, 1000, 860, 859, 1280 })
        {
            shell.Window.Width = width;
            shell.Settle();
            Assert.True(focused.IsFocused && popup.IsOpen);
            Assert.Equal("news", search.Text);
            var field = Bounds(shell, search.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_BorderElement"));
            var menu = Bounds(shell, popup.Child!);
            var place = $"at {width}, field {field}, menu {menu}";
            var start = WindowChrome.ActionsAtStart ? Bounds(shell, shell.Named<StackPanel>("TitleActions")).Right : Bounds(shell, shell.Named<Grid>("TitleColumns")).Left;
            Assert.True(field.Left > start && field.Right < Bounds(shell, shell.Named<StackPanel>("TitleEnd")).Left, place);

            if (width >= WindowChrome.StackBelow || Math.Abs(field.Width - WindowChrome.SearchWidth) < 0.5)
            {
                Assert.True(width >= 1099 ? Math.Abs(field.Width - WindowChrome.SearchWidth) < 0.5 : field.Width < WindowChrome.SearchWidth + 0.5, place);
                Assert.InRange(Math.Abs((width / 2d) - field.Center.X), 0, 0.5);
            }
            else
            {
                Assert.Equal(start + Token.Of<double>("KpSearchSideGap") + WindowChrome.SearchRingInset, field.Left, 0.5);
            }

            Assert.True(Math.Abs(field.Left - SearchBarView.MenuReach - menu.Left) < 0.01, place);
            Assert.True(Math.Abs(Math.Min(SearchBarView.MenuWidth, field.Width + (2 * SearchBarView.MenuReach)) - menu.Width) < 0.01, place);
        }
    });

    [Fact]
    public Task The_title_bar_tints_follow_the_pane_edges() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-bar-panes-");
        var bar = shell.Named<Border>("TitleBar");
        foreach (var (width, sidebar, detail) in new[] { (1280, 244, 564), (1190, 226, 502), (1100, 208, 440) })
        {
            shell.Window.Width = width;
            shell.Settle();
            using var painted = new RenderTargetBitmap(new PixelSize(width, (int)bar.Bounds.Height), new Vector(96, 96));
            painted.Render(bar);
            var edges = FramePixels.Read(painted, pixels =>
            {
                var line = pixels.Row(2);
                return (line[(4 * sidebar) - 1], line[(4 * sidebar) + 3], line[(4 * detail) - 1], line[(4 * detail) + 3]);
            });
            Assert.NotEqual(edges.Item1, edges.Item2);
            Assert.Equal(edges.Item2, edges.Item3);
            Assert.NotEqual(edges.Item3, edges.Item4);
        }
    });

    /// <summary>The title bar's tints end where the panes under them do in the smallest window too, beside the rail, with the list alone or an item in its place.</summary>
    [Fact]
    public Task The_title_bar_tints_follow_the_rail_and_the_one_pane_beside_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-bar-rail-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = null;
        shell.Window.Width = 720;
        shell.Settle();
        var rail = shell.Named<Border>("SidebarTint").Bounds.Width;
        Assert.InRange(rail, 40, 80);
        Assert.Equal(720 - rail, shell.Named<Border>("ListTint").Bounds.Width);

        items.Selected = items.Rows[0];
        shell.Settle();
        Assert.Equal(rail, shell.Named<Border>("SidebarTint").Bounds.Width);
        Assert.Equal(0, shell.Named<Border>("ListTint").Bounds.Width);

        shell.Window.Width = 1280;
        shell.Settle();
        Assert.Equal(320, shell.Named<Border>("ListTint").Bounds.Width);
    });

    private static void ShowRecentAccess(EntryRow row)
    {
        var released = EntryActivity.Build(
            [], string.Empty, ApproverActivity.None,
            [new ReleaseSeen(row.Title, "claude-code", "always allowed", AppClock.Start.AddMinutes(-4))],
            AppClock.Start, [new AgentReach("claude-code", (_, _, _) => ExposureReach.Entry)]);
        row.Apply(released, AppClock.Start);
    }
}
