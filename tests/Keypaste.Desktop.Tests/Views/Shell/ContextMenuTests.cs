using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// Each row's context menu opens from a right-click and from Shift+F10 or the menu key, offers the row's
/// commands from the menus, and runs them on that row.
/// </summary>
[Trait("Level", "UI")]
public sealed class ContextMenuTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task An_items_menu_offers_its_commands_and_duplicates_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-item-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = Container(shell.Named<ListBox>("Rows"), entries.Rows.Single(entry => entry.Title == "github"));

        var menu = RightClick(shell.Window, row);
        Assert.Equal("github", entries.Selected?.Title);
        // The item's copies, then the ⋯ menu's rows (311): right-click offers what the ⋯ menu does.
        Assert.Equal(
            ["Copy username", "Copy password", "Copy the one-time code", "Copy website", "-", "History", "Add tag", "Duplicate", "Move to folder", "Import as variables…", "Copy reference", "-", "Move to Trash"],
            Headers(menu));
        // github holds no .env text, so Import as variables is listed and off, as the ⋯ menu lists it.
        string[] offHere = ["Copy the one-time code", "Import as variables…"];
        Assert.All(menu.Items.OfType<MenuItem>().Where(item => !offHere.Contains(item.Header as string)), item => Assert.True(item.IsEffectivelyEnabled, $"{item.Header} is off"));
        Assert.All(menu.Items.OfType<MenuItem>().Where(item => offHere.Contains(item.Header as string)), item => Assert.False(item.IsEffectivelyEnabled, $"{item.Header} is on"));
        var shared = menu.Items.OfType<MenuItem>().Skip(4).Select(Appearance).ToList();
        Assert.Equal(["history", "tag", "copy", "folder-input", "braces", "link", "trash"], shared.Select(command => command.Icon));
        Assert.Equal(["trash"], shared.Where(command => command.Danger).Select(command => command.Icon));
        Assert.Equal([null, null, AppCommands.DuplicateShown, null, null, null, AppCommands.DeleteShown], shared.Select(command => command.Keys));
        menu.Hide();

        var (more, _) = shell.OpenMenu("EntryMenu");
        Assert.Equal(shared, more.Items.OfType<MenuItem>().Select(Appearance));
        more.Hide();

        menu = FromTheKeyboard(shell.Window, row, PhysicalKey.F10, RawInputModifiers.Shift);
        Choose(menu, "Duplicate");

        Assert.Equal(2, entries.Rows.Count(entry => entry.Title.StartsWith("github", StringComparison.Ordinal)));
    });

    [Fact]
    public Task Change_kind_offers_every_kind_kept_and_keeps_the_chosen_one_as_the_items_icon() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-kind-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = Container(shell.Named<ListBox>("Rows"), entries.Rows.Single(entry => entry.Title == "github"));

        // Change kind is the app menu's Item › Change kind, since the row's menu holds the ⋯ menu's rows.
        entries.Selected = entries.Rows.Single(entry => entry.Title == "github");
        shell.Settle();
        var kinds = shell.Commands.Menus.Single(group => group.Header == "Item").Entries.OfType<AppSubmenu>().Single(submenu => submenu.Header == "Change kind").Entries().OfType<AppCommand>().ToList();

        // In New's order (310): the common kinds first, then the rest.
        Assert.Equal(["Login", "Note", "Database", "Card", "API key", "Identity", "SSH key", "Server", "Wi-Fi"], kinds.Select(item => item.Header));
        kinds.Single(item => item.Header == "API key").Run();
        shell.Settle();

        var github = entries.Rows.Single(entry => entry.Title == "github");
        Assert.Equal(EntryKind.ApiKey, github.Kind);
        Assert.Equal("key", github.Icon);
    });

    [Fact]
    public Task A_variables_menu_copies_through_the_clipboards_countdown_and_names_no_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-variable-");
        var project = shell.OpenProject();
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().First(field => field.DataContext is EnvKeyRow && field.Classes.Contains("variable-row"));

        var menu = RightClick(shell.Window, row);
        Assert.Equal(["Copy value", "Copy reference", "Replace value…", "-", "Remove key"], Headers(menu));
        Assert.Equal<(string?, bool, KeyGesture?)>(("trash", true, null), Appearance(Item(menu, "Remove key")));
        var reference = Item(menu, "Copy reference");
        Assert.Equal(((EnvKeyRow)row.DataContext!).Variable!.Reference, ToolTip.GetTip(reference));
        Assert.Equal(((EnvKeyRow)row.DataContext!).Variable!.Reference, AutomationProperties.GetHelpText(reference));
        Choose(menu, "Copy value");
        WindowInput.Drain();
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);

        Choose(RightClick(shell.Window, row), "Replace value…");
        Assert.True(project.IsReplacing);
    });

    /// <summary>Replace value… edits the value in its own row, as an item's field is edited in place: Return saves what was typed, and Escape leaves the value as it was.</summary>
    [Fact]
    public Task Replace_value_edits_the_row_in_place_where_Return_saves_and_Escape_cancels() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-key-in-place-");
        var project = shell.OpenProject();
        FieldRow Row() => shell.Window.GetVisualDescendants().OfType<FieldRow>().First(field => field.DataContext is EnvKeyRow && field.Classes.Contains("variable-row"));
        var variable = ((EnvKeyRow)Row().DataContext!).Variable!;
        var source = variable.Source;

        Choose(RightClick(shell.Window, Row()), "Replace value…");
        RenderedShell.Drain();
        var input = Row().GetVisualDescendants().OfType<MaskedInput>().Single(found => found.Name == "ReplacementEnvValue");
        Assert.True(input.IsEffectivelyVisible && input.IsKeyboardFocusWithin, "the row did not become its editor with the keyboard in it");
        Assert.Contains("field", input.Classes);
        Assert.Equal(34, input.Bounds.Height);
        Assert.False(Row().GetVisualDescendants().OfType<CopyableValue>().Single().IsEffectivelyVisible, "the value stayed beside its editor");
        WindowInput.Type(shell.Window, "first-new-value");
        WindowInput.Escape(shell.Window);
        if (shell.Shell.HasDiscardPrompt)
        {
            shell.Shell.ConfirmDiscardCommand.Press();
            RenderedShell.Drain();
        }

        Assert.False(project.IsReplacing, "Escape left the row's editor open");
        Assert.Equal(RenderedShell.EnvValue, shell.Session.Unlocked!.ReadField(source.Entry, source.Field));

        Choose(RightClick(shell.Window, Row()), "Replace value…");
        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "second-new-value");
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.False(project.IsReplacing, $"Return left the row's editor open: {project.ReplaceProblem}");
        Assert.Equal("second-new-value", shell.Session.Unlocked!.ReadField(source.Entry, source.Field));
        Assert.True(Row().GetVisualDescendants().OfType<CopyableValue>().Single().IsEffectivelyVisible, "the row did not come back to its value");
    });

    [Fact]
    public Task A_key_rows_menu_acts_on_the_row_it_opened_on_and_not_the_one_holding_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-key-rows-", vault => ProjectVariables.Set(vault, "billing", "OTHER_KEY", "other"));
        var project = shell.OpenProject();
        var rows = shell.Window.GetVisualDescendants().OfType<FieldRow>().Where(field => field.DataContext is EnvKeyRow && field.Classes.Contains("variable-row")).ToList();
        Assert.True(rows.Count >= 2, "the project needs two keys");

        rows[0].GetVisualDescendants().OfType<Button>().First(button => button.DataContext is EnvVariableRow && button.IsEffectivelyVisible).Focus();
        RenderedShell.Drain();

        Choose(RightClick(shell.Window, rows[1]), "Replace value…");

        Assert.Equal(((EnvKeyRow)rows[1].DataContext!).Variable, project.Replacing);
        Assert.True(shell.Named<MaskedInput>("ReplacementEnvValue").IsKeyboardFocusWithin, "the form did not take the keyboard");
        project.CancelReplaceCommand.Press();
    });

    [Fact]
    public Task A_rows_menu_does_not_open_behind_Edits_sheet_and_the_menus_go_off_behind_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-discard-", vault => vault.AddEntry(new VaultEntry { Title = "second", Username = "me", Password = "pw" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(entry => entry.Title == "github");
        RenderedShell.Drain();
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftUsername = "someone-else";
        RenderedShell.Drain();

        // Edit is a sheet over the window, as a dialog is, so no row's menu chooses another item under it.
        var other = entries.Rows.Single(entry => entry.Title == "second");
        Assert.Null(shell.Commands.ContextMenu(other));

        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Equal("github", entries.Selected?.Title);
        Assert.Equal("someone-else", entries.Detail.DraftUsername);
        Assert.Null(shell.Commands.ForChord(shell.Commands.Mac ? Avalonia.Input.Key.Back : Avalonia.Input.Key.Delete, shell.Commands.Mac ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.None));
        Assert.Null(shell.Commands.ContextMenu(entries.Rows.Single(entry => entry.Title == "github")));

        entries.Detail.CancelCommand.Press();
        RenderedShell.Drain();
        shell.Shell.ConfirmDiscardCommand.Press();
    });

    [Fact]
    public Task The_sheet_Share_opens_takes_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-forms-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(entry => entry.Title == "github");
        RenderedShell.Drain();

        shell.Tap(shell.Named<Button>("ShareItem"));
        RenderedShell.Drain();

        Assert.True(shell.Shell.HasShare);
        var focused = Assert.IsAssignableFrom<Visual>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.True(shell.Named<SheetBox>("ShareDialog").IsVisualAncestorOf(focused), "the keyboard stayed outside the sheet");
        shell.Shell.Share!.CancelCommand.Press();
    });

    [Fact]
    public Task A_recommendations_rows_menu_dismisses_it_and_reviews_it_again() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell(
            "keypaste-context-finding-",
            seed: vault => vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "p", Notes = "STRIPE_SECRET_KEY=sk_live_SENTINEL4f6a" }));
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var recommendations = shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        var row = recommendations.Rows.Single();
        recommendations.ChosenSection = recommendations.Sections.Single(section => ReferenceEquals(section.Finding?.Page, row));
        RenderedShell.Drain();
        var drawn = shell.Window.GetVisualDescendants().OfType<Control>().First(control => Equals(control.DataContext, row));

        var menu = RightClick(shell.Window, drawn);
        Assert.Equal(["Open item", "Move to fields", "Move to stage…", "-", "Dismiss", "Review again"], Headers(menu));
        Assert.False(Item(menu, "Review again").IsEffectivelyEnabled);
        Choose(menu, "Dismiss");

        // The first dismissal saves the vault's dismissal key, and that save checks again off the UI thread and redraws every row.
        await recommendations.Checking.ConfigureAwait(true);
        RenderedShell.Drain();

        var dismissed = recommendations.Rows.Single();
        Assert.True(dismissed.IsDismissed);

        var again = RightClick(shell.Window, shell.Window.GetVisualDescendants().OfType<Control>().First(control => Equals(control.DataContext, dismissed)));
        Assert.False(Item(again, "Move to fields").IsEffectivelyEnabled);
        Choose(again, "Review again");
        Assert.False(recommendations.Rows.Single().IsDismissed);
    });

    // A tag has no menu of its own: a right-click on one opens the item's, which leaves out Add tag as ⋯ does: the item's tags are changed in Edit.
    /// <summary>A scroll bar has no menu, neither one of its own nor that of the row or pane it lies in.</summary>
    [Fact]
    public Task A_right_click_on_a_scroll_bar_opens_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-scroll-", vault =>
        {
            for (var index = 0; index < 60; index++)
            {
                vault.AddEntry(new VaultEntry { GroupPath = $"Folder {index}", Title = $"service {index}", Password = "sample", Notes = string.Join('\n', Enumerable.Repeat("a line", 80)) });
            }
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows[0];
        shell.Settle();

        var bars = shell.Window.GetVisualDescendants().OfType<ScrollBar>().Where(bar => bar.IsEffectivelyVisible && bar.Bounds.Height > 40 && Hit(bar) is { } part && bar.IsVisualAncestorOf(part)).ToList();
        Assert.True(bars.Count >= 2, $"{bars.Count} scroll bars to press");
        Visual? Hit(ScrollBar bar) => shell.Window.InputHitTest(Centre(shell.Window, bar)) as Visual;

        foreach (var bar in bars)
        {
            var at = Centre(shell.Window, bar);
            shell.Window.MouseDown(at, MouseButton.Right);
            shell.Window.MouseUp(at, MouseButton.Right);
            RenderedShell.Drain();
            var opened = shell.Window.GetVisualDescendants().OfType<MenuFlyoutPresenter>().FirstOrDefault();
            Assert.True(opened is null, $"a right click on the scroll bar of {bar.TemplatedParent} in {bar.DataContext} opened {string.Join(", ", opened?.Items.OfType<MenuItem>().Select(item => item.Header) ?? [])}");
            Assert.DoesNotContain(bar.GetSelfAndVisualAncestors().OfType<Control>(), part => part.ContextFlyout is { IsOpen: true } || FlyoutBase.GetAttachedFlyout(part) is { IsOpen: true });
        }

        Assert.Equal(entries.Rows[0], entries.Selected);
    });

    [Fact]
    public Task A_tags_right_click_opens_the_items_menu() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(
            "keypaste-context-tag-",
            seed: vault =>
            {
                vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Tagged", Password = "p" });
                vault.AddTag(new EntryName("services", "Tagged"), "blue");
            });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "Tagged");
        RenderedShell.Drain();
        var chip = entries.Detail!.Tags.Single();
        var drawn = shell.Window.GetVisualDescendants().OfType<Control>().First(control => Equals(control.DataContext, chip) && control.IsEffectivelyVisible);

        var menu = RightClick(shell.Window, drawn);
        Assert.Contains("Copy password", Headers(menu));
        Assert.DoesNotContain(chip.RemoveLabel, Headers(menu));
        Assert.DoesNotContain("Add tag", Headers(menu));
        menu.Hide();
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        entries.Detail.DraftTags.Single().RemoveCommand!.Press();
        entries.Detail.SaveCommand.Press();
        shell.Settle();
        Assert.Empty(entries.Detail!.Tags);
    });

    [Fact]
    public Task A_Trash_rows_menu_restores_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-trash-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(entry => entry.Title == "github");
        entries.DeleteCommand.Press();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        var row = Container(shell.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.ItemsSource == trash.Rows), trash.Rows.Single());

        var menu = RightClick(shell.Window, row);
        Assert.Equal(["Restore", "-", "Delete forever", "Empty Trash"], Headers(menu));
        menu.Hide();

        Choose(FromTheKeyboard(shell.Window, row, PhysicalKey.ContextMenu, RawInputModifiers.None), "Restore");

        Assert.Empty(trash.Rows);
    });

    [Fact]
    public Task A_revisions_menu_copies_its_password() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-revision-");
        shell.Open("revision");
        var history = Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.History;
        var row = Container(shell.Named<ListBox>("Revisions"), history.Rows[0]);

        var menu = RightClick(shell.Window, row);
        Assert.Equal(["Copy this revision's password", "Restore this revision"], Headers(menu));
        menu.Hide();

        Choose(FromTheKeyboard(shell.Window, row, PhysicalKey.F10, RawInputModifiers.Shift), "Copy this revision's password");

        Assert.Equal(RenderedShell.Superseded, shell.Clipboard.Content);
    });

    /// <summary>
    /// The project open in Projects is renamed and deleted from its stage's ⋯ menu, whose commands look as they do in the app's menus.
    /// </summary>
    [Fact]
    public Task The_open_projects_menu_renames_and_deletes_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-project-");
        shell.Shell.ShowEnvironments();
        RenderedShell.Drain();
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        Assert.Equal("billing", screen.OpenProject!.Name);

        var (menu, _) = shell.OpenMenu("ProjectMore");
        Assert.Equal(
            ["Add an item to dev…", "Items in each stage…", "Rename stage…", "Export .env.keypaste…", "Rotate seal key…", "-", "Rename project…", "-", "Remove stage…", "Delete project…"],
            menu.Items.Where(item => item is not MenuItem { IsVisible: false }).Select(item => item is MenuItem { Header: string header } ? header : "-"));
        var rows = menu.Items.OfType<MenuItem>().Where(row => row.Command is not null).ToList();
        Assert.All(rows, row =>
        {
            var icon = Assert.IsType<KpIcon>(row.Icon);
            Assert.True(icon.TryFindResource("Icon." + icon.Icon, out _), $"{row.Header} has no icon");
        });
        Assert.Equal(["trash", "trash"], rows.Select(Appearance).Where(command => command.Danger).Select(command => command.Icon));
        string[] shared = ["Export .env.keypaste…", "Rename project…", "Delete project…"];
        var commands = AppMenu.Context(
        [
            .. shell.Commands.Menus.Single(group => group.Header == Strings.Project).Entries,
            shell.Commands.All.Single(command => command.Header == Strings.ExportEnvKeypasteLabel),
        ]);
        foreach (var header in shared)
        {
            Assert.Equal(Appearance(Item(menu, header)), Appearance(Item(commands, header)));
        }

        Choose(menu, "Rename project…");
        Assert.True(screen.OpenProject.IsRenaming);
        screen.OpenProject.CancelRenameCommand.Execute(null);

        var (again, _) = shell.OpenMenu("ProjectMore");
        Choose(again, "Delete project…");
        Assert.True(screen.OpenProject.IsConfirmingRemoval);
        Assert.Equal("braces", screen.OpenProject.Removal!.Rows[0].Icon);
    });

    /// <summary>With nothing to warn about, the agents list's title sits in the first 44 px under the title bar, as the items list's does, with no empty notice band above it.</summary>
    [Fact]
    public Task The_agents_list_starts_in_the_list_header_as_the_items_list_does() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsInShell.StartAsync();
        Assert.False(agents.Model.IsUnavailable || agents.Model.HasAuditRefusal || agents.Model.HasClientsProblem || agents.Model.HasWaiting);
        var agentsTop = TopOf(agents.Window, agents.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(title => title.Classes.Contains("list-title") && title.Text == Strings.Agents && title.IsEffectivelyVisible));

        agents.Shell.Current = Destinations.Of(DestinationKind.Entries);
        WindowInput.Drain();
        agents.Window.UpdateLayout();
        var itemsTop = TopOf(agents.Window, agents.Window.GetVisualDescendants().OfType<TextBlock>().Single(title => title.Name == "ListTitle"));

        // No toolbar sits over the items, so both titles sit in the list header's 44 px under the title bar.
        var header = (Top: Keypaste.Desktop.Views.Shell.WindowChrome.TitleBarHeight, Bottom: Keypaste.Desktop.Views.Shell.WindowChrome.TitleBarHeight * 2);
        Assert.InRange(itemsTop, header.Top, header.Bottom);
        Assert.InRange(agentsTop, header.Top, header.Bottom);
    });

    private static double TopOf(Window window, Control control) => control.TranslatePoint(default, window)!.Value.Y;

    /// <summary>An agent's menu opens its settings, and the menu bar's agent commands act on the agent the keyboard is in.</summary>
    [Fact]
    public Task An_agents_menu_opens_its_settings_and_the_menu_bar_reaches_the_focused_agent() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsInShell.StartAsync();
        var claude = agents.Model.Rows.Single(row => row.Key == "claude-code");
        agents.Model.Choose(agents.Model.Rows.First(row => row != claude));
        WindowInput.Drain();
        var card = agents.Card(claude);

        var menu = RightClick(agents.Window, card);
        Assert.Equal(["Rules…", "Connect Claude Code…", "Repair Claude Code…", "-", "Disconnect…"], Headers(menu));
        Choose(menu, "Rules…");
        Assert.Same(claude, agents.Model.Selected);
        WindowInput.Drain();

        agents.Model.CloseDetailCommand.Press();
        WindowInput.Drain();
        Assert.Same(claude, agents.Model.Selected);
        Choose(RightClick(agents.Window, agents.Card(claude)), "Rules…");
        Assert.True(agents.Model.IsOpened);
        WindowInput.Drain();

        var inside = agents.Window.GetVisualDescendants().OfType<Button>().First(button => button is { Name: "DisconnectTool", IsEffectivelyVisible: true });
        inside.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
        var open = FromTheKeyboard(agents.Window, inside, PhysicalKey.F10, RawInputModifiers.Shift);
        Assert.False(Item(open, "Rules…").IsEffectivelyEnabled);
        open.Hide();

        var disconnect = agents.Commands.Menus.Single(group => group.Header == "Agents").Entries.OfType<AppCommand>().Single(command => command.Header == "Disconnect…");
        Assert.True(disconnect.CanRun());
        agents.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "LockButton").Focus();
        Assert.False(disconnect.CanRun());

        agents.Model.DisconnectCommand.Press(claude);
        await agents.Model.Opening;
        WindowInput.Drain();

        // The Connect sheet covers the screen, so nothing behind it acts on an agent until it closes.
        Assert.True(agents.Model.HasSheet);
        inside.Focus(NavigationMethod.Tab);
        Assert.False(disconnect.CanRun());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Rename_takes_the_keyboard_whether_the_menu_closes_before_or_after_the_command(bool beforeClose) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rename-order-");
        var project = shell.OpenProject();
        var button = shell.Named<Button>("ProjectMore");
        Assert.True(button.Focus(NavigationMethod.Tab));
        var (menu, _) = Menus.Open(button);
        var row = Menus.Item(menu, "ProjectRename");
        Assert.True(row.Focus());
        var command = row.Command!;
        if (beforeClose)
        {
            row.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(project.IsRenaming);
            menu.Hide();
        }
        else
        {
            menu.Hide();
            Assert.True(button.Focus());
            Assert.False(project.IsRenaming);
            command.Execute(null);
        }

        shell.Settle();
        Assert.False(menu.IsOpen);
        Assert.True(project.IsRenaming);
        var name = shell.Named<TextBox>("RenameTo");
        Assert.True(name.IsFocused);
        WindowInput.Escape(shell.Window);
        Assert.False(project.IsRenaming);
        Assert.Equal("billing", project.Name);
    });

    [Fact]
    public Task A_Control_click_opens_the_menu_on_macOS() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-context-control-");
        var host = new AppCommandHost { Session = shell.Session, Shell = () => shell.Shell, Unlock = () => null, Window = () => shell.Window };
        shell.Root.Content = new ShellView { DataContext = shell.Shell, Commands = new AppCommands(host, mac: true) };
        RenderedShell.Drain();
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = Container(shell.Named<ListBox>("Rows"), entries.Rows.Single(entry => entry.Title == "github"));

        var centre = Centre(shell.Window, row);
        shell.Window.MouseDown(centre, MouseButton.Left, RawInputModifiers.Control);
        shell.Window.MouseUp(centre, MouseButton.Left, RawInputModifiers.Control);
        RenderedShell.Drain();

        Assert.True(Open(row).IsOpen);
    });

    private static Control Container(ItemsControl list, object item)
    {
        RenderedShell.Drain();
        list.ScrollIntoView(item);
        RenderedShell.Drain();
        var container = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(item));
        container.BringIntoView();
        RenderedShell.Drain();
        return container;
    }

    private static Point Centre(TopLevel window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static MenuFlyout RightClick(Window window, Control row)
    {
        window.UpdateLayout();
        var centre = Centre(window, row);
        window.MouseDown(centre, MouseButton.Right);
        window.MouseUp(centre, MouseButton.Right);
        RenderedShell.Drain();
        return Open(row);
    }

    private static MenuFlyout FromTheKeyboard(Window window, Control row, PhysicalKey key, RawInputModifiers modifiers)
    {
        if (!row.IsKeyboardFocusWithin)
        {
            row.Focus(NavigationMethod.Tab);
            RenderedShell.Drain();
        }

        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
        return Open(row);
    }

    // The menu is attached to the row it was opened on, or to a row's container the request rose through.
    private static MenuFlyout Open(Control row)
    {
        var menu = row.GetSelfAndVisualAncestors().OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().FirstOrDefault()
            ?? row.GetVisualDescendants().OfType<Control>().Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>().FirstOrDefault();
        Assert.NotNull(menu);
        Assert.True(menu.IsOpen, "the context menu is not open");
        return menu;
    }

    private static (string? Icon, bool Danger, KeyGesture? Keys) Appearance(MenuItem row) => (Assert.IsType<KpIcon>(row.Icon).Icon, row.Classes.Contains("danger"), row.InputGesture);

    private static MenuItem Item(MenuFlyout menu, string header) =>
        menu.Items.OfType<MenuItem>().Single(item => item.Header as string == header);

    private static void Choose(MenuFlyout menu, string header)
    {
        Item(menu, header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        RenderedShell.Drain();
    }

    private static IEnumerable<string> Headers(MenuFlyout menu) =>
        menu.Items.OfType<Control>().Where(item => item.IsVisible).Select(item => item is MenuItem { Header: string header } ? header : "-");

    /// <summary>The unlocked shell on Agents, with an authority serving agents and the AI tools a test's computer has.</summary>
    private sealed class AgentsInShell : IAsyncDisposable
    {
        private readonly TempVault _fixture;
        private readonly AppAuthority _authority;
        private readonly ShellViewModel _shell;

        private AgentsInShell(TempVault fixture, AppAuthority authority, ShellViewModel shell, Window window, AppCommands commands)
        {
            _fixture = fixture;
            _authority = authority;
            _shell = shell;
            Window = window;
            Commands = commands;
        }

        internal Window Window { get; }

        internal ShellViewModel Shell => _shell;

        internal AppCommands Commands { get; }

        internal AgentActivityViewModel Model => Assert.IsType<AgentActivityViewModel>(_shell.Content);

        internal static async Task<AgentsInShell> StartAsync()
        {
            var fixture = new TempVault();
            fixture.Sees();
            var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000 // The authority owns and disposes its session; the shell and window are disposed with the fixture.
            var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => new AgentsFirstLevelTests.Person());

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
            }

            var tools = new FakeTools(Path.Combine(fixture.Home, "computer")).ClaudeCode(connected: true);
            var shell = new ShellViewModel(authority.Session, fixture.Home, authority, clock: clock, post: UiThread.Post)
            {
                Tools = () => tools.Connector(),
            };
            var window = new Window { Width = 1280, Height = 900 };
            var commands = new AppCommands(new AppCommandHost { Session = authority.Session, Shell = () => shell, Unlock = () => null, Window = () => window });
#pragma warning restore CA2000
            window.Content = new ShellView { DataContext = shell, Commands = commands };
            window.Show();
            shell.Current = Destinations.Of(DestinationKind.AgentActivity);
            await Assert.IsType<AgentActivityViewModel>(shell.Content).Looking.WaitAsync(_wait, TestContext.Current.CancellationToken);
            Assert.IsType<AgentActivityViewModel>(shell.Content).Refresh();
            WindowInput.Drain();
            window.UpdateLayout();
            return new AgentsInShell(fixture, authority, shell, window, commands);
        }

        /// <summary>The agent's row on the screen.</summary>
        internal Control Card(AgentRow row) =>
            Container(Window.GetVisualDescendants().OfType<ItemsControl>().Single(list => list.Name == "AgentRows"), row);

        public ValueTask DisposeAsync()
        {
            Window.Close();
            _shell.Dispose();
            _authority.Dispose();
            _fixture.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
