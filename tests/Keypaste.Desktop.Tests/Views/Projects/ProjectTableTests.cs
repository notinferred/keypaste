using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A project's table as a person uses it: the pointer, the keyboard and a screen reader, in the drawn window.</summary>
[Trait("Level", "UI")]
public sealed class ProjectTableTests
{
    [Fact]
    public Task A_click_opens_a_cell_and_Tab_Enter_and_Escape_do_what_a_table_does() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);

        WindowInput.Tap(shell.Window, Cell(shell, "SESSION_SECRET", "staging"));
        Assert.Same(table.Find("SESSION_SECRET")!["staging"], table.Editing);
        WindowInput.Type(shell.Window, "typed-in-staging");
        Press(shell, PhysicalKey.Tab);
        Assert.Equal("prod", table.Editing?.Environment);
        Assert.Equal("typed-in-staging", table.Find("SESSION_SECRET")!["staging"].Read());

        WindowInput.Type(shell.Window, "never-kept");
        WindowInput.Escape(shell.Window);
        Assert.Null(table.Editing);
        Assert.False(table.Find("SESSION_SECRET")!["prod"].IsChanged);
        Assert.Equal("prod", Focused(shell)?.Cell?.Environment);

        // Typing on a cell starts its value again, and Enter keeps it.
        WindowInput.Type(shell.Window, "new");
        WindowInput.Enter(shell.Window);
        Assert.Null(table.Editing);
        Assert.Equal("new", table.Find("SESSION_SECRET")!["prod"].Read());
        Assert.Equal(2, table.ChangeCount);
        Assert.Contains("changed", Cell(shell, "SESSION_SECRET", "prod").Classes);
    });

    [Fact]
    public Task The_arrows_walk_the_keys_and_an_open_keys_lines_and_one_Tab_reaches_the_table() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        var grid = shell.Named<TableGrid>("Table");
        grid.Focus("EMAIL_FROM", null);
        Assert.Single(shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.TableKeyButton>(), key => key.IsTabStop);
        Press(shell, PhysicalKey.ArrowRight);
        Assert.Equal("EMAIL_FROM", table.OpenedKey);
        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal(("EMAIL_FROM", "staging"), grid.Spot);
        Assert.Same(Cell(shell, "EMAIL_FROM", "staging"), shell.Window.FocusManager!.GetFocusedElement());

        Press(shell, PhysicalKey.ArrowRight);
        Assert.IsType<Button>(shell.Window.FocusManager.GetFocusedElement());
        Press(shell, PhysicalKey.Escape);
        Assert.Equal("staging", Focused(shell)?.Cell?.Environment);
        Press(shell, PhysicalKey.Delete);
        Assert.False(Focused(shell)!.Cell!.HasValue);

        Press(shell, PhysicalKey.Escape);
        Assert.Equal(("EMAIL_FROM", null), grid.Spot);
        Press(shell, PhysicalKey.Escape);
        Assert.Null(table.OpenedKey);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal(("JWT_SIGNING_KEY", null), grid.Spot);
        Assert.IsType<Keypaste.Desktop.Controls.TableKeyButton>(shell.Window.FocusManager.GetFocusedElement());
    });

    /// <summary>From one environment to the same key in every other is one press, and back is one, on the same row.</summary>
    [Fact]
    public Task A_keys_name_opens_it_in_every_environment_and_the_way_back_keeps_its_row() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Open("staging");
        shell.Settle();
        var grid = shell.Named<TableGrid>("Table");
        grid.Focus("SESSION_SECRET", "staging");
        Press(shell, PhysicalKey.ArrowLeft);
        var name = Assert.IsType<Keypaste.Desktop.Controls.TableKeyButton>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.Equal("SESSION_SECRET, open in All", AutomationProperties.GetName(name));

        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal((true, "SESSION_SECRET"), (table.IsAll, table.OpenedKey));
        name = Assert.IsType<Keypaste.Desktop.Controls.TableKeyButton>(shell.Window.FocusManager.GetFocusedElement());
        var peer = Assert.IsAssignableFrom<Avalonia.Automation.Provider.IExpandCollapseProvider>(ControlAutomationPeer.CreatePeerForElement(name));
        Assert.Equal(ExpandCollapseState.Expanded, peer.ExpandCollapseState);

        table.Open("prod");
        shell.Settle();
        Assert.Equal("SESSION_SECRET", grid.Spot?.Key);
        Assert.Equal(["prod"], Cells(shell).Select(cell => cell.Cell!.Environment).Distinct());
    });

    /// <summary>With every environment in view a mark says what each has, and never a value; an empty value isn't a missing one.</summary>
    [Fact]
    public Task Every_environment_shows_marks_and_a_press_on_a_missing_one_is_ready_to_type_in() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table, seed: vault =>
        {
            ProjectTableSample.Fill(vault);
            ProjectTableSample.Apply(vault, ProjectTableSample.Shopfront, [.. ProjectTableSample.Key(["dev"], "NODE_ENV", string.Empty)]);
        });
        Assert.Empty(Cells(shell));
        var marks = shell.Window.GetVisualDescendants().OfType<TableMark>().Select(AutomationProperties.GetName).ToList();
        Assert.Contains("NODE_ENV, dev, empty", marks);
        Assert.Contains("NODE_ENV, staging, has a value", marks);
        Assert.Contains("STRIPE_SECRET_KEY, prod, missing", marks);
        Assert.Equal(2, table.MissingCount);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("acme.dev", StringComparison.Ordinal) == true);

        WindowInput.Tap(shell.Window, shell.Window.GetVisualDescendants().OfType<TableMark>().Single(mark => AutomationProperties.GetName(mark) == "STRIPE_SECRET_KEY, prod, missing"));
        shell.Settle();
        Assert.Same(table.Find("STRIPE_SECRET_KEY")!["prod"], table.Editing);
        WindowInput.Type(shell.Window, "made-up");
        WindowInput.Enter(shell.Window);
        Assert.Equal("STRIPE_SECRET_KEY, prod, has a value, not saved", table.Find("STRIPE_SECRET_KEY")!["prod"].Label);
        Assert.Equal("in prod", table.ChangesWhere);
    });

    [Fact]
    public Task The_table_ends_at_its_last_row_under_a_notice_too() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Open("dev");
        shell.Settle();
        var grid = shell.Named<TableGrid>("Table");
        var height = grid.Bounds.Height;

        table.BeginEdit(table.Find("EMAIL_FROM")!["dev"]);
        table.EditText!.Load("orders@acme.dev");
        table.DiscardCommand.Execute(null);
        shell.Settle();

        Assert.True(Keypaste.Desktop.Controls.ToastClearance.GetFoot(grid) > 0);
        Assert.Equal(height, grid.Bounds.Height);
    });

    [Fact]
    public Task Escape_in_the_search_clears_it_and_shows_every_key_again() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        var every = table.Rows.Count;
        shell.Tap(shell.Named<Keypaste.Desktop.Controls.SearchField>("FindKey"));
        WindowInput.Type(shell.Window, "stripe");
        shell.Settle();
        Assert.Equal(2, table.Rows.Count);

        WindowInput.Escape(shell.Window);
        shell.Settle();

        Assert.Equal((every, string.Empty), (table.Rows.Count, table.Query));
        Assert.True(shell.Named<Keypaste.Desktop.Controls.SearchField>("FindKey").IsKeyboardFocusWithin);
    });

    [Fact]
    public Task An_empty_cell_offers_a_login_and_a_logins_cell_says_what_else_changes() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);

        WindowInput.Tap(shell.Window, Cell(shell, "STRIPE_SECRET_KEY", "prod"));
        WindowInput.Tap(shell.Window, shell.Named<Button>("UseLogin"));
        shell.Settle();
        var opened = Cell(shell, "STRIPE_SECRET_KEY", "prod").Opened;
        Assert.NotNull(opened);
        opened.Hide();
        shell.Settle();

        WindowInput.Tap(shell.Window, Cell(shell, "RESEND_API_KEY", "dev"));
        Assert.Equal(table.AlsoChanges, shell.Named<TextBlock>("AlsoChanges").Text);
        Assert.Contains("staging", table.AlsoChanges, StringComparison.Ordinal);
    });

    /// <summary>The app's one generator opens over the window as at an item's field, and the keyboard goes back to the cell with the value in it.</summary>
    [Fact]
    public Task Generate_opens_the_apps_one_generator_at_the_cell() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Open("staging");
        var cell = Cell(shell, "SESSION_SECRET", "staging");
        cell.Focus();
        cell.OpenMenu();
        shell.Settle();
        Menus.Choose(cell.Menu!, Menus.Item(cell.Menu!, "CellGenerate"));
        shell.Settle();

        Assert.IsType<Keypaste.Desktop.Views.Generator.GeneratorWindow>(shell.Front);
        Assert.True(shell.Shell.IsCovered, "the app's menus still act behind the generator");
        Assert.Equal(("SESSION_SECRET", true), (shell.Shell.Generators.Shown!.Place!.Name, shell.Shell.Generators.Shown.Place.Detail.EndsWith("staging", StringComparison.Ordinal)));
        Assert.False(table.HasChanges);

        shell.Tap(shell.Named<Button>("UseGenerated"));
        shell.Settle();

        Assert.True(table.HasChanges);
        Assert.False(shell.Shell.IsCovered);
        Assert.True(Cell(shell, "SESSION_SECRET", "staging").IsFocused, "the keyboard didn't go back to the cell");
    });

    /// <summary>The line under a new key says what is wrong with its name, so none of it may be cut where the window is narrowest.</summary>
    [Fact]
    public Task A_new_keys_line_is_whole_in_the_narrowest_window() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        shell.Window.Width = shell.Window.MinWidth;
        shell.Settle();
        table.AddKey(string.Empty);
        shell.Settle();
        table.NewKey!.Name = "NODE_ENV";
        Assert.False(table.FinishNewKey());
        shell.Settle();
        Whole();

        void Whole()
        {
            var said = shell.Named<TextBlock>("NewKeyNote");
            var line = said.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("table-new-foot"));
            Assert.All(said.TextLayout.TextLines, text => Assert.False(text.HasCollapsed || text.HasOverflowed, $"{said.Text} is cut off"));
            Assert.True(said.TextLayout.Height <= said.Bounds.Height + 0.5 && said.Bounds.Height <= line.Bounds.Height, $"{said.Text} has no room");
        }
    });

    /// <summary>A missing secret is where one is made most often, so the generator is offered where its value is typed. A setting is offered a login alone, as in a full cell's menu.</summary>
    [Fact]
    public Task A_missing_secret_is_offered_Generate_where_it_is_typed() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        var cell = Cell(shell, "STRIPE_SECRET_KEY", "prod");
        WindowInput.Tap(shell.Window, cell);
        shell.Settle();
        var offer = shell.Named<Button>("GenerateValue");
        Assert.Equal(Strings.Generate, ControlAutomationPeer.CreatePeerForElement(offer).GetName());
        Assert.True(shell.Named<Button>("UseLogin").IsVisible);

        WindowInput.Tap(shell.Window, offer);
        shell.Settle();
        Assert.Null(table.Editing);
        Assert.False(table.HasChanges);
        var made = shell.Shell.ProjectsInView!.OpenProject!.Generators.Shown!.Reveal();
        shell.Tap(shell.Named<Button>("UseGenerated"));
        shell.Settle();

        Assert.Equal(1, table.ChangeCount);
        Assert.Equal(made, table.Find("STRIPE_SECRET_KEY")!["prod"].Read());
        Assert.True(Cell(shell, "STRIPE_SECRET_KEY", "prod").IsFocused, "the keyboard didn't go back to the cell");

        table.Clear(table.Find("NODE_ENV")!["dev"]);
        table.BeginEdit(table.Find("NODE_ENV")!["dev"]);
        shell.Settle();
        Assert.True(shell.Named<Button>("UseLogin").IsVisible);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "GenerateValue");
    });

    /// <summary>Tab goes on to the next cell, so Down is the keyboard's way to what an empty cell offers, in the last row too.</summary>
    [Theory]
    [InlineData("STRIPE_SECRET_KEY", "prod")]
    [InlineData("STRIPE_WEBHOOK_SECRET", "staging")]
    public Task Down_goes_from_an_empty_cell_to_what_it_offers_and_Up_or_Escape_back(string key, string environment) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        Cell(shell, key, environment).Focus();
        WindowInput.Enter(shell.Window);
        shell.Settle();
        var editor = shell.Named<Keypaste.Desktop.Controls.SecretEditor>("CellEditor");
        Assert.True(editor.IsFocused);
        Assert.Equal(Strings.DownForOtherWays, ControlAutomationPeer.CreatePeerForElement(editor).GetHelpText());

        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal("GenerateValue", Holder());
        Press(shell, PhysicalKey.ArrowRight);
        Assert.Equal("UseLogin", Holder());
        Press(shell, PhysicalKey.ArrowRight);
        Press(shell, PhysicalKey.ArrowRight);
        Assert.Equal("CopyFrom", Holder());
        Press(shell, PhysicalKey.ArrowLeft);
        Press(shell, PhysicalKey.ArrowLeft);
        Assert.Equal("GenerateValue", Holder());
        Press(shell, PhysicalKey.ArrowUp);
        Assert.Equal("CellEditor", Holder());
        Press(shell, PhysicalKey.ArrowDown);
        WindowInput.Escape(shell.Window);
        Assert.Equal("CellEditor", Holder());
        Assert.Same(table.Find(key)![environment], table.Editing);

        Press(shell, PhysicalKey.ArrowDown);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.NotNull(shell.Shell.ProjectsInView!.OpenProject!.Generators.Shown);
        Assert.Null(table.Editing);

        string? Holder() => (shell.Window.FocusManager?.GetFocusedElement() as Control)?.Name;
    });

    [Fact]
    public Task Down_stays_in_a_cell_once_something_is_typed_and_Tab_goes_on_from_its_offers() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.BeginEdit(table.Find("STRIPE_WEBHOOK_SECRET")!["staging"]);
        shell.Settle();
        var editor = shell.Named<Keypaste.Desktop.Controls.SecretEditor>("CellEditor");
        WindowInput.Type(shell.Window, "typed");
        Press(shell, PhysicalKey.ArrowDown);
        Assert.True(editor.IsFocused);
        Assert.True(string.IsNullOrEmpty(ControlAutomationPeer.CreatePeerForElement(editor).GetHelpText()));

        table.CancelEdit();
        table.BeginEdit(table.Find("STRIPE_WEBHOOK_SECRET")!["staging"]);
        shell.Settle();
        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.Tab);
        Assert.Equal("prod", table.Editing?.Environment);
    });

    /// <summary>An input method's list takes Down to choose from it. None can open here, as a value being typed gives the system no input method to write to; were that to change, Down would have to wait for the list.</summary>
    [Fact]
    public Task No_input_method_opens_a_list_over_a_cell() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.BeginEdit(table.Find("STRIPE_SECRET_KEY")!["prod"]);
        shell.Settle();
        var asked = new Avalonia.Input.TextInput.TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        shell.Named<Keypaste.Desktop.Controls.SecretEditor>("CellEditor").RaiseEvent(asked);
        Assert.Null(asked.Client);
    });

    [Fact]
    public Task The_menu_key_opens_the_logins_on_an_empty_cell_and_the_menu_on_a_full_one() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _);

        var empty = Cell(shell, "STRIPE_SECRET_KEY", "prod");
        empty.Focus();
        shell.Window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        shell.Settle();
        Assert.NotNull(empty.Opened);
        Assert.Null(empty.Menu);
        empty.Opened.Hide();
        shell.Settle();

        var full = Cell(shell, "SESSION_SECRET", "dev");
        full.Focus();
        shell.Window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        shell.Settle();
        Assert.True(full.Menu?.IsOpen);
    });

    /// <summary>A hidden key's menu marks it "not secret", which shows it in every environment at once; a marked key's makes it secret again.</summary>
    [Fact]
    public Task A_keys_menu_marks_it_not_secret_and_makes_it_secret_again() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var table, seed: vault =>
        {
            ProjectTableSample.Fill(vault);
            ProjectTableEdit.Apply(vault, ProjectTableSample.Shopfront, [new ProjectTableChange(ProjectTableChangeKind.MakeSecret, "NODE_ENV")]);
        });
        Assert.All(Held(), cell => Assert.True(cell.IsHidden));

        Choose("KeyMarkNotSecret");
        await Eventually.HoldsAsync(() => table.Find("NODE_ENV")!.IsNotSecret, TimeSpan.FromSeconds(10), "the key was not marked");
        Assert.All(Held(), cell => Assert.False(cell.IsHidden));
        Assert.True(table.Find("SESSION_SECRET")!["dev"].IsHidden);

        Choose("KeyMakeSecret");
        await Eventually.HoldsAsync(() => !table.Find("NODE_ENV")!.IsNotSecret, TimeSpan.FromSeconds(10), "the key was not made secret again");
        Assert.All(Held(), cell => Assert.True(cell.IsHidden));

        IEnumerable<TableCell> Held() => table.Find("NODE_ENV")!.Cells.Where(cell => cell.HasValue);

        void Choose(string item)
        {
            var cell = Cell(shell, "NODE_ENV", "dev");
            cell.Focus();
            shell.Window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
            shell.Window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
            shell.Settle();
            var choice = Assert.Single(cell.Menu!.Items.OfType<MenuItem>(), each => each.Name == item);
            choice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            cell.Menu.Hide();
            shell.Settle();
        }
    });

    [Fact]
    public Task A_shown_secret_hides_when_another_is_shown_and_no_name_holds_one() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        var first = Reveal(shell, "SESSION_SECRET", "dev");
        Assert.True(first.IsRevealed);

        var second = Reveal(shell, "SENTRY_AUTH_TOKEN", "dev");
        Assert.True(second.IsRevealed);
        Assert.False(first.IsRevealed);

        table.Type("SESSION_SECRET", "dev", "made-up-typed");
        shell.Settle();
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>().Select(AutomationProperties.GetName), name => name?.Contains("made-up", StringComparison.Ordinal) == true);
    });

    [Fact]
    public Task It_reads_as_a_table_with_its_headings_in_the_order_it_is_drawn() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        var grid = shell.Named<TableGrid>("Table");
        var peer = ControlAutomationPeer.CreatePeerForElement(grid);
        Assert.Equal(AutomationControlType.Table, peer.GetAutomationControlType());
        Assert.Equal("shopfront", peer.GetName());

        var parts = Parts(peer).ToList();
        Assert.Equal(["Key", "dev", "staging", "prod"], parts.Where(part => part.GetAutomationControlType() == AutomationControlType.HeaderItem).Select(part => part.GetName()));
        var rows = parts.Where(part => part.GetAutomationControlType() == AutomationControlType.Group && part.GetClassName() == nameof(TableRowView)).Select(part => part.GetName()).ToList();
        Assert.Equal(table.Rows.Take(rows.Count).Select(row => row.Name), rows);

        var secret = parts.First(part => part.GetAutomationControlType() == AutomationControlType.DataItem && part.GetName().StartsWith("SESSION_SECRET", StringComparison.Ordinal)).GetName();
        Assert.Contains("dev", secret, StringComparison.Ordinal);
        Assert.DoesNotContain("made-up", secret, StringComparison.Ordinal);
    });

    /// <summary>The value goes where it is ticked to, whatever environments come, go or are renamed while a key is typed, and its box keeps the keyboard.</summary>
    [Theory]
    [InlineData("removed", "dev,prod")]
    [InlineData("renamed", "dev,qa,prod")]
    [InlineData("alone", "dev,staging,prod")]
    public Task A_new_keys_ticks_follow_the_environments(string change, string expected) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var table);
        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        table.AddKey("NEW_KEY");
        shell.Settle();
        var box = shell.Named<Keypaste.Desktop.Controls.SecretEditor>("NewKeyValue");
        box.Focus();
        WindowInput.Type(shell.Window, "made-up-");
        table.NewKey!.Tick("prod", true);
        table.NewKey.Tick("dev", false);

        switch (change)
        {
            case "removed":
                project.BeginRemoveEnvironment("staging");
                await project.ConfirmRemovalCommand.ExecuteAsync(null);
                break;
            case "renamed":
                await project.RenameEnvironmentAsync("staging", "qa");
                break;
            default:
                table.OpenCommand.Execute("prod");
                break;
        }

        shell.Settle();
        var ticks = shell.Window.GetVisualDescendants().OfType<CheckBox>().Where(tick => tick.Name == "NewKeyGoesTo").ToList();
        Assert.Equal(expected.Split(',').Select(environment => $"Put it in {environment}"), ticks.Select(AutomationProperties.GetName));
        Assert.Equal(["Put it in prod"], ticks.Where(tick => tick.IsChecked == true).Select(AutomationProperties.GetName));

        shell.Named<Keypaste.Desktop.Controls.SecretEditor>("NewKeyValue").Focus();
        WindowInput.Type(shell.Window, "prod");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal([.. table.Environments.Select(environment => environment == "prod" ? "made-up-prod" : null)], table.Find("NEW_KEY")!.Cells.Select(cell => cell.Read()));
        Assert.True(await table.SaveAllAsync());
        Assert.Equal("made-up-prod", table.ReadSaved(table.Find("NEW_KEY")!["prod"]));
    });

    /// <summary>What an open key's line was is gone with its environment, so Tab still reaches the table, on the key.</summary>
    [Fact]
    public Task The_keyboard_goes_to_the_key_when_the_line_it_was_on_is_gone() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        Cell(shell, "SESSION_SECRET", "staging").Focus();
        Assert.Equal(WriteOutcome.Saved, shell.Session.Write(vault => StageRemoval.Preview(vault, table.Project, "staging").TryApply(vault, out _), _ => true).Outcome);
        table.Reload();
        shell.Settle();

        Assert.Equal(("SESSION_SECRET", null), shell.Named<TableGrid>("Table").Spot);
        Assert.Single(shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.TableKeyButton>(), key => key.IsTabStop);
    });

    /// <summary>What says to choose where a value goes stands beside the ticks that do it.</summary>
    [Fact]
    public Task A_value_with_nowhere_to_go_shows_the_ticks_it_asks_for() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.AddKey("NEW_KEY");
        table.NewKey!.Tick("dev", false);
        table.NewKey.Value.Load("made-up");
        Assert.False(table.FinishNewKey());
        shell.Settle();

        Assert.True(shell.Named<TextBlock>("NewKeyNote").IsEffectivelyVisible);
        Assert.Equal(3, shell.Window.GetVisualDescendants().OfType<CheckBox>().Count(tick => tick.Name == "NewKeyGoesTo" && tick.IsEffectivelyVisible));
    });

    [Fact]
    public Task New_key_is_named_first_and_goes_into_the_table_with_Enter() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        WindowInput.Tap(shell.Window, shell.Named<Button>("NewKey"));
        shell.Settle();
        WindowInput.Type(shell.Window, "ALGOLIA_APP_ID");
        Press(shell, PhysicalKey.Tab);
        WindowInput.Type(shell.Window, "made-up-dev");
        Press(shell, PhysicalKey.Tab);
        Press(shell, PhysicalKey.Tab);
        Assert.Equal("Put it in staging", AutomationProperties.GetName((Control)shell.Window.FocusManager!.GetFocusedElement()!));
        Press(shell, PhysicalKey.Space);
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Null(table.NewKey);
        Assert.Equal(["made-up-dev", "made-up-dev", null], table.Find("ALGOLIA_APP_ID")!.Cells.Select(cell => cell.Read()));
        Assert.Equal("ALGOLIA_APP_ID", table.OpenedKey);
        Assert.Equal(("ALGOLIA_APP_ID", null), shell.Named<TableGrid>("Table").Spot);
    });

    [Fact]
    public Task A_dotenv_pasted_on_the_table_opens_the_check_and_saves_nothing() => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var table);
        shell.Clipboard.Plant("ALGOLIA_APP_ID=made-up\nSEARCH_LIMIT=20\n");

        await table.PasteCommand.ExecuteAsync(null);
        shell.Settle();

        var project = ((EnvSetsViewModel)shell.Shell.Content!).OpenProject!;
        Assert.Equal(["ALGOLIA_APP_ID", "SEARCH_LIMIT"], project.Import!.Lines.Select(line => line.Name));
        Assert.True(shell.Named<Button>("ConfirmImport").IsEffectivelyVisible);
        Assert.Null(table.Find("ALGOLIA_APP_ID"));
    });

    [Theory]
    [InlineData("SaveDraft", true, false)]
    [InlineData("LeaveWithout", true, true)]
    [InlineData("KeepEditing", false, true)]
    public Task Leaving_with_changes_asks_and_each_answer_does_what_it_says(string answer, bool leaves, bool keepsVault) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Type("SESSION_SECRET", "dev", "made-up-new");

        shell.Shell.Current = Destinations.All.Single(destination => destination.Kind == DestinationKind.Entries);
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);

        WindowInput.Tap(shell.Window, shell.Named<Button>(answer));
        Eventually.Holds(() =>
        {
            shell.Settle();
            return shell.Shell.Content is not EnvSetsViewModel == leaves && !shell.Shell.HasDiscardPrompt;
        }, TimeSpan.FromSeconds(10), "the answer did nothing");

        Assert.Equal(keepsVault ? "made-up-session-dev" : "made-up-new", Core.Projects.ProjectTable.ReadValue(shell.Session.Unlocked!, "shopfront", "SESSION_SECRET", "dev"));
        Assert.Equal(!leaves, table.HasChanges);
    });

    /// <summary>A question about Lock or Quit is asked in the app's window, so the generator over it goes first and the changes stay.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_question_about_Lock_or_Quit_takes_the_generators_place(bool locks) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Type("SESSION_SECRET", "dev", "made-up-new");
        table.Generate(table.Find("STRIPE_SECRET_KEY")!["prod"]);
        shell.Settle();
        Assert.NotSame(shell.Window, shell.Front);

        if (locks)
        {
            shell.PressCommand(PhysicalKey.L);
        }
        else
        {
            Assert.True(shell.Shell.AsksBeforeDroppingForm(() => { }));
        }

        shell.Settle();
        Assert.Same(shell.Window, shell.Front);
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.True(shell.Session.IsUnlocked);
        Assert.Equal(1, table.ChangeCount);
        Assert.True(shell.Window.FocusManager!.GetFocusedElement() is Visual focused && !shell.Named<Border>("ContentArea").IsVisualAncestorOf(focused), "the keyboard is behind the question");
    });

    /// <summary>Asked from the generator while the app's window is closed, the question brings that window up.</summary>
    [Fact]
    public Task A_question_about_Lock_opens_the_apps_window() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Type("SESSION_SECRET", "dev", "made-up-new");
        var opened = 0;
        var commands = new AppCommands(new AppCommandHost { Session = shell.Session, Shell = () => shell.Shell, Unlock = () => null, OpenWindow = () => opened++ });
        commands.All.Single(command => command.Header == Strings.LockLabel).Run();
        Assert.Equal((true, 1), (shell.Shell.HasDiscardPrompt, opened));
    });

    /// <summary>Generate password from the menu bar has no place to fill, whatever the open generator was for.</summary>
    [Fact]
    public Task The_menu_bars_Generate_never_keeps_a_projects_place() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Generate(table.Find("STRIPE_SECRET_KEY")!["prod"]);
        shell.Settle();
        Assert.True(shell.Shell.Generators.Shown!.Uses);

        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();

        var alone = shell.Shell.Generators.Shown!;
        Assert.Equal((false, false), (alone.Uses, alone.HasPlace));
        WindowInput.Enter(shell.Front);
        shell.Settle();
        Assert.False(table.HasChanges);

        // Pressed again, it comes forward with the same value.
        shell.Shell.OpenGeneratorCommand.Execute(null);
        Assert.Same(alone, shell.Shell.Generators.Shown);
    });

    [Fact]
    public Task Locking_by_hand_asks_and_the_idle_lock_does_not_wait() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table);
        table.Type("SESSION_SECRET", "dev", "made-up-new");
        var typed = table.Find("SESSION_SECRET")!["dev"].Draft!.Value!;

        Assert.True(shell.Shell.AsksBeforeDroppingTable(() => { }));
        Assert.True(shell.Session.IsUnlocked);

        shell.Session.Lock(VaultLockReason.Idle);
        shell.Shell.RememberDroppedEdit();

        Assert.False(shell.Session.IsUnlocked);
        Assert.Equal("shopfront", Assert.Single(shell.Shell.DroppedEdits).Item);
        table.Dispose();
        Assert.True(typed.IsZeroed);
    });

    /// <summary>A lock lets a save under way finish, so what became of it is said by the save, and by the lock only of what no save holds.</summary>
    [Theory]
    [InlineData("saved")]
    [InlineData("refused")]
    [InlineData("beside a mark")]
    [InlineData("asked after the lock")]
    public Task A_lock_names_only_the_changes_no_save_wrote(string save) => HeadlessSession.On(async () =>
    {
        using var shell = Open(out var table);
        var (path, home) = (shell.Session.VaultPath!, shell.Shell);
        ConcurrentQueue<string?> lost = [];
        shell.Session.NotSavedAtLock += (_, dropped) => lost.Enqueue(dropped.Item);
        table.Type("SESSION_SECRET", "dev", "made-up-new");
        using ManualResetEventSlim asked = new();
        using ManualResetEventSlim locked = new();
        void Lock()
        {
            Task.Run(() => shell.Session.Lock(VaultLockReason.Idle)).Wait(TimeSpan.FromSeconds(30));
            locked.Set();
        }

        if (save == "saved")
        {
            shell.Session.Saved += (_, _) => Lock();
        }
        else if (save == "asked after the lock")
        {
            Lock();
        }
        else
        {
            // Ahead of the write, which is asked while the vault is open and then finds it locked.
            _ = shell.Session.WritingAsync(() =>
            {
                asked.Wait(TimeSpan.FromSeconds(30));
                Lock();
                return true;
            });
        }

        Task saving = save == "beside a mark" ? table.SetNotSecretAsync(table.Find("SENTRY_AUTH_TOKEN")!, true) : table.SaveAllAsync();
        asked.Set();
        Assert.True(locked.Wait(TimeSpan.FromSeconds(30)));
        home.RememberDroppedEdit();
        await saving;
        await shell.Session.LockFinished;

        Assert.Equal(save is "beside a mark" or "asked after the lock" ? ["shopfront"] : [], home.DroppedEdits.Select(dropped => dropped.Item));
        Assert.Equal(save is "refused" or "beside a mark" ? ["shopfront"] : [], lost);
        using var vault = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(save == "saved" ? "made-up-new" : "made-up-session-dev", Core.Projects.ProjectTable.ReadValue(vault, "shopfront", "SESSION_SECRET", "dev"));
    });

    [Fact]
    public Task A_long_project_builds_the_rows_in_view_and_keeps_the_one_with_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var table, "large", vault => ProjectTableSample.FillLarge(vault, "large", 500));
        Assert.Equal(500, table.Rows.Count);
        Assert.InRange(shell.Window.GetVisualDescendants().OfType<TableRowView>().Count(), 5, 40);

        var grid = shell.Named<TableGrid>("Table");
        grid.Focus("SETTING_499", "prod-us");
        shell.Settle();
        Assert.Equal("SETTING_499", Focused(shell)?.Cell?.Row.Name);
        Assert.InRange(shell.Window.GetVisualDescendants().OfType<TableRowView>().Count(), 5, 40);
        Assert.Equal(["SETTING_499"], Cells(shell).Where(cell => cell.IsFocused).Select(cell => cell.Cell!.Row.Name));
    });

    private static RenderedShell Open(out ProjectTableViewModel table, string project = ProjectTableSample.Shopfront, Action<Vault>? seed = null)
    {
        var shell = new RenderedShell("keypaste-table-", seed ?? ProjectTableSample.Fill);
        shell.Window.Width = 1240;
        shell.Window.Height = 800;
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(project);
        shell.Settle();
        table = projects.OpenProject!.Table;
        return shell;
    }

    private static Keypaste.Desktop.Controls.RevealedValue Reveal(RenderedShell shell, string key, string environment)
    {
        var cell = Cell(shell, key, environment);
        cell.Focus(NavigationMethod.Directional);
        shell.Settle();
        var value = cell.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.RevealedValue>().Single();
        WindowInput.Tap(shell.Window, cell.GetVisualDescendants().OfType<Keypaste.Desktop.Controls.RevealButton>().Single());
        shell.Settle();
        return value;
    }

    private static IEnumerable<TableCellView> Cells(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<TableCellView>().Where(cell => cell.Cell is not null);

    private static TableCellView Cell(RenderedShell shell, string key, string environment) => shell.Window.TableCell(key, environment);

    private static TableCellView? Focused(RenderedShell shell) => shell.Window.FocusManager!.GetFocusedElement() as TableCellView;

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }

    private static IEnumerable<AutomationPeer> Parts(AutomationPeer peer) => peer.GetChildren().SelectMany(child => Parts(child).Prepend(child));
}
