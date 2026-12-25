using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A project variable as the window draws it: its stages under its name in a result and under its title, each a link to the stage, and All items without it.</summary>
[Trait("Level", "UI")]
public sealed class ProjectVariablesDrawnTests
{
    private static readonly EntryName _stripe = new("env/billing", "STRIPE_KEY");

    private const string _longProject = "acme-customer-billing-and-invoicing-platform-services";

    /// <summary>A variable in one stage links it under its title and in Details; one in several counts them under its title, and Details links each.</summary>
    [Theory]
    [InlineData("title", 1)]
    [InlineData("Details", 1)]
    [InlineData("Details", 3)]
    public Task Pressing_a_stage_on_a_variables_page_opens_it(string where, int stages) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            if (stages > 1)
            {
                Assert.True(vault.AddTag(_stripe, "env:shop:prod"));
                Assert.True(vault.AddTag(_stripe, "env:shop"));
            }
        });
        shell.Shell.SearchBar.Run("stripe");
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();

        Assert.False(shell.Named<TextBlock>("ItemSubtitle").IsEffectivelyVisible);
        Assert.Equal(stages == 1, shell.Named<Button>("VariableStage").IsEffectivelyVisible);
        Assert.Equal(stages > 1, shell.Named<TextBlock>("VariableStageCount").IsEffectivelyVisible);

        // A screen reader hears each link with its project, though the line names the project once.
        var links = where == "title" ? [shell.Named<Button>("VariableStage")] : Links(shell);
        Assert.Equal(stages == 1 ? ["billing › dev"] : ["billing › dev", "shop › dev", "shop › prod"], links.Select(AutomationProperties.GetName));

        if (stages > 1)
        {
            Assert.Equal("3 stages in 2 projects", shell.Named<TextBlock>("VariableStageCount").Text);
            Assert.Equal(["dev", "dev", "prod"], links.Select(link => ((TextBlock)link.Content!).Text));
        }

        shell.Tap(links[^1]);
        RenderedShell.Drain();

        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        Assert.Equal(stages == 1 ? ("billing", "dev") : ("shop", "prod"), (project.Name, project.SelectedProfile));
    });

    /// <summary>The page's title and tile stand where any other item's do, and long names give way inside the pane at each window's size.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task Its_header_is_an_items_header_and_long_names_stay_inside(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);
            Assert.Null(new EnvStore(vault).Set(_longProject, "staging-europe-west", "LONG_KEY", RenderedShell.EnvValue).Refusal);
        });
        shell.Window.Width = width;
        shell.Window.Height = height;
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var title = Top(shell, "TitleCell");

        shell.Shell.SearchBar.Run("stripe");
        items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();
        Assert.Equal(title, Top(shell, "TitleCell"));
        Assert.Equal(shell.Named<FieldRow>("CreatedRow").Bounds.Height, shell.Named<FieldRow>("EnvironmentsCard").Bounds.Height);

        shell.Shell.SearchBar.Run("long_key");
        items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();

        foreach (var (link, room) in new (Control, Control)[] { (shell.Named<Button>("VariableStage"), shell.Named<Grid>("VariableLine")), (Assert.Single(Links(shell)), shell.Named<ItemsControl>("EnvironmentLines")) })
        {
            AssertInside(shell, link, room);
            Assert.True(link.Bounds.Width > 20);
        }
    });

    /// <summary>
    /// Many stages and long names wrap in Details' Projects row, each project on its own line: every word whole and inside, no line ending in a
    /// separator, and a one-line row's room above and below, while the header stays one line under the title.
    /// </summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task Many_stages_wrap_in_Details_and_leave_the_header_as_any_other(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            foreach (var stage in new[] { "staging", "prod", "qa", "preview", "load-testing", "staging-europe-west", "staging-us-east" })
            {
                Assert.True(vault.AddTag(_stripe, "env:billing:" + stage));
            }

            Assert.True(vault.AddTag(_stripe, $"env:{_longProject}-{_longProject}:staging-europe-west-1-secondary"));
        });
        shell.Window.Width = width;
        shell.Window.Height = height;
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var title = Top(shell, "TitleCell");
        var header = shell.Named<TextBlock>("ItemSubtitle").Bounds.Height;

        shell.Shell.SearchBar.Run("stripe");
        items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();
        DrawnFrame.AssertDrawn(shell.Window);
        Assert.Equal((title, header), (Top(shell, "TitleCell"), shell.Named<Grid>("VariableLine").Bounds.Height));

        var room = shell.Named<ItemsControl>("EnvironmentLines");
        var words = room.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !text.Classes.Contains("separator")).ToList();
        Assert.All(words, word =>
        {
            AssertInside(shell, word, room);
            Assert.All(word.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
        });
        Assert.Contains(words, word => word.TextLayout.TextLines.Count > 1);

        var lines = room.GetVisualDescendants().OfType<SeparatedWrapPanel>().ToList();
        Assert.Equal(2, lines.Count);
        var stages = lines[0].Children;
        Assert.True(stages.Select(stage => stage.Bounds.Y).Distinct().Count() > 1, "the stages fit one line, so nothing wrapped");

        for (var at = 1; at < stages.Count; at++)
        {
            var ends = at == stages.Count - 1 || stages[at + 1].Bounds.Y > stages[at].Bounds.Y;
            var separator = stages[at].GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("separator"));
            Assert.Equal(!ends, separator is { IsVisible: true, Opacity: 1 });
        }

        var row = shell.Named<FieldRow>("EnvironmentsCard");
        var above = room.TranslatePoint(default, row)!.Value.Y;
        var below = row.Bounds.Height - room.TranslatePoint(new Point(0, room.Bounds.Height), row)!.Value.Y;
        Assert.True(above >= 9 && below >= 9, $"{above} above and {below} below");
    });

    [Fact]
    public Task A_result_draws_its_stage_under_its_name_and_says_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", OwnItem);
        Assert.DoesNotContain(Lines(shell), line => line.Whole == "billing › dev");

        shell.Shell.SearchBar.Run("stripe");
        RenderedShell.Drain();

        var line = Assert.Single(Lines(shell), line => line.Whole == "billing › dev");
        var row = line.FindAncestorOfType<ListBoxItem>()!;
        Assert.Contains("STRIPE_KEY, billing › dev", row.DataContext!.ToString(), StringComparison.Ordinal);
        Assert.True(line.TranslatePoint(new Point(0, line.Bounds.Height), row)!.Value.Y <= row.Bounds.Height);
    });

    [Fact]
    public Task A_vault_of_only_variables_says_where_they_are_with_no_menus() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "github"), out _));
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        Assert.False(shell.Named<Button>("SortMenu").IsEffectivelyVisible);
        Assert.False(shell.Named<Button>("KindMenu").IsEffectivelyVisible);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == Strings.OnlyProjectVariables);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == Strings.NoItemsYet);
    });

    /// <summary>
    /// A variable open beside All items, which leaves it out, never moves the rows a click, a key or a drag lands on: what is chosen is what is
    /// highlighted, so Move to folder and Move to Trash take the items the person chose.
    /// </summary>
    [Theory]
    [InlineData("click")]
    [InlineData("command")]
    [InlineData("shift")]
    [InlineData("arrows")]
    [InlineData("drag")]
    [InlineData("trash")]
    public Task An_open_variable_never_changes_which_items_are_chosen(string gesture) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            foreach (var title in new[] { "inwork", "middle", "zfourth" })
            {
                vault.AddEntry(new VaultEntry { Title = title, Username = "ada", Password = "a-password-7Jq2", GroupPath = title == "inwork" ? "Work" : string.Empty });
            }
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.OpenEntry(_stripe with { Uuid = shell.Session.Unlocked!.EntryUuid(_stripe) }, shell.Session);
        RenderedShell.Drain();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("STRIPE_KEY", items.Detail?.DisplayTitle);
        Assert.Equal("STRIPE_KEY", items.Selected?.DisplayTitle);

        shell.Tap(Row(shell, "github"));
        AssertChosen(shell, "github");
        Assert.Equal(["github", "inwork", "middle", "zfourth"], items.Rows.Select(row => row.Title));

        switch (gesture)
        {
            case "command":
                Click(shell, "zfourth", _command);
                AssertChosen(shell, "github", "zfourth");
                Assert.True(items.MoveChosenAsync("Work").Finish());
                RenderedShell.Drain();
                Assert.Equal(["github", "inwork", "zfourth"], shell.Session.Unlocked!.ReadEntries().Where(entry => entry.GroupPath == "Work").Select(entry => entry.Title).Order(StringComparer.Ordinal));
                break;
            case "shift":
                Click(shell, "middle", RawInputModifiers.Shift);
                AssertChosen(shell, "github", "inwork", "middle");
                break;
            case "arrows":
                foreach (var title in new[] { "inwork", "middle" })
                {
                    shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    RenderedShell.Drain();
                    AssertChosen(shell, title);
                }

                break;
            case "drag":
                Click(shell, "zfourth", _command);
                var from = Row(shell, "zfourth").TranslatePoint(new Point(40, 10), shell.Window)!.Value;
                shell.Window.MouseDown(from, MouseButton.Left);
                shell.Window.MouseMove(from + new Point(-30, 0), RawInputModifiers.LeftMouseButton);
                AssertChosen(shell, "github", "zfourth");
                break;
            case "trash":
                items.DeleteCommand.ExecuteAsync(null).Finish();
                RenderedShell.Drain();
                Assert.Equal(["github"], shell.Session.Unlocked!.ReadRecycled().Select(item => item.Title).Where(title => title != "variables"));
                break;
        }
    });

    /// <summary>
    /// Back by keyboard, where the item stands alone, goes from a variable to the list's first item, as the variable has no row there; in an
    /// empty list it goes to what the list offers, or to the sidebar's place when it offers nothing.
    /// </summary>
    [Theory]
    [InlineData("items")]
    [InlineData("variables")]
    [InlineData("search")]
    public Task Back_by_keyboard_always_leaves_something_focused(string holds) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            if (holds == "variables")
            {
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "github"), out _));
            }
        });
        shell.Window.Width = 720;
        shell.Window.Height = 520;

        // An empty result opens no item, so there the pane that hides is New item's form.
        if (holds == "search")
        {
            shell.Shell.SearchBar.Run("nothing-has-this");
            Assert.IsType<EntriesViewModel>(shell.Shell.Content).BeginAddCommand.Execute(null);
        }
        else
        {
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            shell.Shell.OpenEntry(_stripe with { Uuid = shell.Session.Unlocked!.EntryUuid(_stripe) }, shell.Session);
        }

        RenderedShell.Drain();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var back = shell.Named<Button>("BackToList");
        Assert.True(back.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Null(items.Detail);
        var focused = Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.True(focused.IsEffectivelyVisible);

        switch (holds)
        {
            case "items":
                Assert.Same(items.Rows[0], Assert.IsType<ListBoxItem>(focused).DataContext);
                break;
            case "variables":
                Assert.Same(shell.Shell.Place(ItemPlace.All), Assert.IsType<ListBoxItem>(focused).DataContext);
                break;
            default:
                Assert.Equal("ClearSearch", focused.Name);
                break;
        }
    });

    /// <summary>
    /// A variable open beside All items, which has no row for it, stays open while folders change and through their Undo, its unsaved edit too, and
    /// Back by keyboard then goes to the list's first item. Moved out of its project it is an item like any other, and Undo leaves it open as a variable.
    /// </summary>
    [Theory]
    [InlineData("rename", false)]
    [InlineData("rename", true)]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    [InlineData("move", false)]
    public Task An_open_variable_stays_open_while_folders_change(string change, bool edits) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);
            vault.AddEntry(new VaultEntry { Title = "console", Username = "ada", Password = "a-password-7Jq2", GroupPath = "Work" });
        });
        shell.Window.Width = 720;
        shell.Window.Height = 520;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.OpenEntry(_stripe with { Uuid = shell.Session.Unlocked!.EntryUuid(_stripe) }, shell.Session);
        RenderedShell.Drain();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var listed = items.Rows.Select(row => row.Title).ToList();

        if (edits)
        {
            items.Detail!.EditCommand.Execute(null);
            items.Detail.DraftUsername = "typed";
        }

        if (change == "move")
        {
            Assert.True(items.MoveChosenAsync("Work").Finish());
            Assert.Contains("STRIPE_KEY", items.Rows.Select(row => row.Title));
        }
        else
        {
            var work = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");

            if (change == "rename")
            {
                shell.Shell.RenameFolder(work);
                shell.Shell.FolderPrompt!.Name = "Job";
            }
            else
            {
                shell.Shell.DeleteFolder(work);
            }

            shell.Shell.FolderPrompt!.ConfirmCommand.Execute(null);
        }

        shell.Settle();
        AssertOpen();

        if (change != "rename")
        {
            Assert.Single(shell.Shell.Toasts.Shown).ActCommand.Execute(null);
            shell.Settle();
            AssertOpen();
        }

        Assert.Equal(listed, items.Rows.Select(row => row.Title));

        if (edits)
        {
            items.Detail!.SaveCommand.Execute(null);
            shell.Settle();
            Assert.Equal("typed", shell.Session.Unlocked!.Find(_stripe)?.Username);
            AssertOpen();
        }

        Assert.True(shell.Named<Button>("BackToList").Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Null(items.Detail);
        Assert.Same(items.Rows[0], Assert.IsType<ListBoxItem>(shell.Window.FocusManager!.GetFocusedElement()).DataContext);

        void AssertOpen()
        {
            Assert.False(shell.Shell.HasFolderPrompt);
            Assert.Equal("STRIPE_KEY", items.Selected?.DisplayTitle);
            Assert.Equal("STRIPE_KEY", items.Detail?.DisplayTitle);
            Assert.Equal(edits && items.Detail!.IsEditing ? "typed" : null, items.Detail!.IsEditing ? items.Detail.DraftUsername : null);
        }
    });

    // The headless platform's list adds a row on Control whatever the system.
    private const RawInputModifiers _command = RawInputModifiers.Control;

    private static void Click(RenderedShell shell, string title, RawInputModifiers modifiers)
    {
        var row = Row(shell, title);
        var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Left, modifiers);
        shell.Window.MouseUp(at, MouseButton.Left, modifiers);
        RenderedShell.Drain();
    }

    private static ListBoxItem Row(RenderedShell shell, string title) =>
        shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsEffectivelyVisible && row.DataContext is EntryRow item && item.Title == title);

    private static void AssertChosen(RenderedShell shell, params string[] titles)
    {
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal(titles, items.Chosen.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal(titles, shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsSelected && row.IsEffectivelyVisible && row.DataContext is EntryRow).Select(row => ((EntryRow)row.DataContext!).Title).Order(StringComparer.Ordinal));
    }

    // The shell's sample keeps the project's variables on one item of several; this gives STRIPE_KEY an item of its own, as keypaste does.
    private static void OwnItem(Vault vault)
    {
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(ProjectVariables.Home("billing"), out _));
        Assert.Null(new EnvStore(vault).Set("billing", "dev", "STRIPE_KEY", RenderedShell.EnvValue).Refusal);
        Assert.NotNull(vault.Find(_stripe));
    }

    private static List<Button> Links(RenderedShell shell) =>
        [.. shell.Named<ItemsControl>("EnvironmentLines").GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("stage") && button.IsEffectivelyVisible)];

    private static void AssertInside(RenderedShell shell, Control word, Control room)
    {
        var from = word.TranslatePoint(default, shell.Window)!.Value.X;
        var start = room.TranslatePoint(default, shell.Window)!.Value.X;
        Assert.True(from >= start - 0.5 && from + word.Bounds.Width <= start + room.Bounds.Width + 0.5, $"{from} + {word.Bounds.Width} leaves {start} + {room.Bounds.Width}");
    }

    private static List<MatchText> Lines(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<MatchText>().Where(text => text.Name == "RowTell" && text.IsEffectivelyVisible)];

    private static double Top(RenderedShell shell, string name) => shell.Named<Control>(name).TranslatePoint(default, shell.Window)!.Value.Y;
}
