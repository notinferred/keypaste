using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class TagEditorTests
{
    [Fact]
    public Task The_item_row_places_the_editor_after_a_tag_and_rebinds_all_actions_together() => HeadlessSession.On(() =>
    {
        using var file = new TempVault();
        using var screens = new UnlockedScreens(file.Path_, TempVault.Password, home: file.Home);
        var next = screens.Open(new EntryName(string.Empty, "example"));
        next.EditCommand.Execute(null);
        next.AddFirstTagCommand.Execute(null);
        next.DraftTag = "env:billing:prod";
        next.AddTagCommand.Execute(null);

        var cell = ComponentSheet.Parts.Single(part => part.Id == "tag-editor");
        var part = cell.Build();
        using var scope = part as IDisposable;
        var window = new Window { Width = cell.Width, Height = cell.Height, Content = new Border { Padding = new Thickness(8), Child = part } };
        window.Show();
        try
        {
            WindowInput.Drain();
            var row = Assert.Single(part.GetVisualDescendants().OfType<FieldRow>());
            var first = Assert.IsType<EntryDetailViewModel>(row.DataContext);
            var editor = Assert.Single(row.GetVisualDescendants().OfType<TagEditor>());
            var input = Assert.IsType<AutoCompleteBox>(editor.Content);
            Assert.Equal("EditTag", input.Name);
            Assert.Equal(Strings.AddTag, AutomationProperties.GetName(input));
            Assert.Equal(AutoCompleteFilterMode.ContainsOrdinal, input.FilterMode);
            Assert.True(string.IsNullOrEmpty(input.PlaceholderText));
            Assert.DoesNotContain(editor.GetVisualDescendants().OfType<Button>(), button => button.Command == editor.AddCommand && button.IsEffectivelyVisible);
            Assert.True(Input(input).Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            var chip = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
            Assert.Equal("work", AutomationProperties.GetName(chip));
            Assert.Equal(24, chip.Bounds.Height);
            Assert.Equal(13, chip.FontSize);
            Assert.Equal(13, chip.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "work").FontSize);
            Assert.Equal(-6, chip.TranslatePoint(new Point(chip.Bounds.Width, 0), Input(input))!.Value.X, 0.5);
            Assert.True(input.IsKeyboardFocusWithin);
            Assert.InRange(row.Bounds.Height, 20, cell.Height - 16);
            var name = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label" && text.TemplatedParent == row);
            Assert.Equal(Middle(chip), Middle(name), 1.0);

            var label = CheckLabel();
            var template = row.Template;
            row.Template = null;
            WindowInput.Drain();
            row.Template = template;
            WindowInput.Drain();
            Assert.NotSame(label, CheckLabel());

            double Middle(Control part) => part.TranslatePoint(new Point(0, part.Bounds.Height / 2), row)!.Value.Y;

            TextBlock CheckLabel()
            {
                var visible = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label" && text.TemplatedParent == row);
                Assert.True(visible.IsEffectivelyVisible);
                Assert.Equal(Strings.Tags, visible.Text);
                Assert.Same(visible, AutomationProperties.GetLabeledBy(input));
                Assert.Same(visible, AutomationProperties.GetLabeledBy(Input(input)));
                Assert.Empty(LabelledFields.Problems(window));
                return visible;
            }

            row.DataContext = next;
            WindowInput.Drain();
            var project = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
            Assert.Equal("billing · prod, protected", AutomationProperties.GetName(project));
            Assert.Contains("mono", project.Classes);
            Assert.Contains(project.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "env:billing:prod");
            Assert.DoesNotContain(project.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon != "x" && icon.IsEffectivelyVisible);
            var remove = RemoveOf(project);
            Assert.Equal("Remove the tag billing · prod", AutomationProperties.GetName(remove));
            Assert.True(remove.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            WindowInput.Enter(window);
            Assert.Empty(next.DraftTags);
            Assert.Equal("work", Assert.Single(first.DraftTags).Tag);

            Assert.True(Input(input).Focus(NavigationMethod.Tab));
            WindowInput.Type(window, "travel");
            Assert.Equal("travel", next.DraftTag);
            WindowInput.Enter(window);
            Assert.Equal("travel", Assert.Single(next.DraftTags).Tag);
            Assert.Equal("work", Assert.Single(first.DraftTags).Tag);
            Assert.True(input.IsKeyboardFocusWithin);
            Assert.Empty(next.DraftTag);
            WindowInput.Escape(window);
            Assert.False(next.IsEditing);
            Assert.True(first.IsEditing);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Long_tags_wrap_without_pushing_remove_or_the_input_out_of_the_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-long-tag-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        var item = items.Detail!;
        item.EditCommand.Execute(null);
        item.AddFirstTagCommand.Execute(null);
        item.DraftTag = new string('a', 120);
        item.AddTagCommand.Execute(null);
        item.DraftTag = new string('b', 120);
        shell.Settle();

        var input = shell.Named<AutoCompleteBox>("EditTag");
        var editor = input.FindAncestorOfType<TagEditor>()!;
        editor.Width = 200;
        shell.Settle();
        var chip = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
        var remove = RemoveOf(chip);
        Assert.Equal(new Size(27, 24), remove.Bounds.Size);
        Assert.Equal(chip.Bounds.Height, remove.Bounds.Height);
        Assert.True(chip.TranslatePoint(new Point(0, chip.Bounds.Height), input)!.Value.Y <= 0);
        foreach (var control in new Control[] { remove, input })
        {
            var origin = control.TranslatePoint(default, editor)!.Value;
            Assert.InRange(origin.X, 0, editor.Bounds.Width - control.Bounds.Width);
            Assert.InRange(origin.Y, 0, editor.Bounds.Height - control.Bounds.Height);
        }

        Assert.True(remove.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        Assert.Empty(item.DraftTags);
        Assert.True(Input(input).Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        Assert.Equal(new string('b', 120), Assert.Single(item.DraftTags).Tag);
    });

    /// <summary>Return is the item's one way to add a tag, so an open list of suggestions must not take it.</summary>
    [Fact]
    public Task Return_adds_the_typed_or_highlighted_tag_while_suggestions_show() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-return-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var github = items.Rows.Single(row => row.Title == "github");
        Assert.True(shell.Session.Unlocked!.AddTag(items.Rows.First(row => row != github).Name, "travel"));
        items.Selected = github;
        var item = items.Detail!;
        item.EditCommand.Execute(null);
        item.AddFirstTagCommand.Execute(null);
        shell.Settle();
        var input = shell.Named<AutoCompleteBox>("EditTag");
        Assert.True(Input(input).Focus(NavigationMethod.Tab));
        Assert.Contains("travel", item.TagSuggestions);

        WindowInput.Type(shell.Window, "trav");
        shell.Settle();
        Assert.True(input.IsDropDownOpen);
        WindowInput.Enter(shell.Window);
        Assert.Equal("trav", Assert.Single(item.DraftTags).Tag);
        Assert.False(input.IsDropDownOpen);
        Assert.True(input.IsKeyboardFocusWithin);

        WindowInput.Type(shell.Window, "trave");
        shell.Settle();
        Assert.True(input.IsDropDownOpen);
        shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Equal("travel", item.DraftTag);
        WindowInput.Enter(shell.Window);
        Assert.Equal(["trav", "travel"], item.DraftTags.Select(chip => chip.Tag));
    });

    [Fact]
    public Task Edit_adds_a_tag_once_and_flags_a_malformed_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-malformed-tag-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        var item = items.Detail!;
        item.EditCommand.Execute(null);
        item.AddFirstTagCommand.Execute(null);
        shell.Settle();
        var input = shell.Named<AutoCompleteBox>("EditTag");
        var editor = input.FindAncestorOfType<TagEditor>()!;
        Assert.True(Input(input).Focus(NavigationMethod.Tab));
        WindowInput.Type(shell.Window, "env:billing:prod");
        WindowInput.Enter(shell.Window);
        var project = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
        Assert.Equal("env:billing:prod", ToolTip.GetTip(project));

        WindowInput.Type(shell.Window, "env:billing:prod");
        WindowInput.Enter(shell.Window);
        Assert.Equal("env:billing:prod", Assert.Single(item.DraftTags).Tag);

        WindowInput.Type(shell.Window, "env:");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        var broken = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>(), chip => chip.Classes.Contains("warn"));
        Assert.Contains("malformed", AutomationProperties.GetName(broken), StringComparison.Ordinal);
        Assert.Contains("puts this item in no project", Assert.IsType<string>(ToolTip.GetTip(broken)), StringComparison.Ordinal);
        Assert.Contains(broken.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "alert-triangle" && icon.IsEffectivelyVisible);
        shell.Tap(RemoveOf(broken));
        Assert.Equal("env:billing:prod", Assert.Single(item.DraftTags).Tag);
    });

    /// <summary>A tag's × stands beside its words at all times and nothing moves when it is pointed at; its target covers neither the words nor the next tag.</summary>
    [Fact]
    public Task Each_tag_shows_its_remove_beside_its_words_and_nothing_moves_when_pointed_at() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-remove-");
        var item = Editing(shell, "work", "travel");
        var chips = Chips(shell);
        shell.Hover(shell.Named<TextBox>("DraftTitle"));
        shell.Settle();
        var before = chips.Select(chip => At(shell, chip)).ToList();
        var remove = RemoveOf(chips[0]);
        var icon = remove.GetVisualDescendants().OfType<KpIcon>().Single();
        Assert.True(icon.IsEffectivelyVisible);
        Assert.All(remove.GetSelfAndVisualAncestors(), part => Assert.Equal(1, part.Opacity));
        Assert.Equal(new Size(12, 12), icon.Bounds.Size);
        var words = At(shell, chips[0].GetVisualDescendants().OfType<TextBlock>().First(text => text.IsEffectivelyVisible));
        var mark = At(shell, icon);
        var target = At(shell, remove);
        Assert.Equal(5, mark.Left - words.Right, 0.6);
        Assert.Equal(6, before[0].Right - mark.Right, 0.6);
        Assert.Equal(words.Right, target.Left, 0.6);
        Assert.Equal(before[1].Left, target.Right, 0.6);
        Assert.Equal(24, target.Height);
        Assert.Equal(Brush(remove, "KpDim"), Foreground(remove));

        shell.Hover(remove);
        shell.Settle();
        Assert.Equal(Brush(remove, "KpInk"), Foreground(remove));
        Assert.Equal(before, Chips(shell).Select(chip => At(shell, chip)));
        shell.Hover(shell.Named<TextBox>("DraftTitle"));
        Assert.True(remove.Focus(NavigationMethod.Tab));
        shell.Settle();
        Assert.Equal(Brush(remove, "KpInk"), Foreground(remove));

        item.CancelCommand.Execute(null);
        shell.Settle();
        Assert.DoesNotContain(shell.Named<FieldRow>("TagsRow").GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Classes.Contains("chip-remove"));
    });

    /// <summary>A key held while it empties the text never goes on into the tags: one tag goes for each fresh press in the empty box.</summary>
    [Fact]
    public Task A_fresh_Backspace_in_the_empty_box_removes_the_last_tag_and_a_held_one_never_does() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-backspace-");
        var item = Editing(shell, "a", "b", "c");
        var input = FocusBox(shell);

        WindowInput.Type(shell.Window, "xy");
        Hold(shell, 6);
        Assert.Equal(string.Empty, input.Text ?? string.Empty);
        Assert.Equal(["a", "b", "c"], Tags(item));

        Hold(shell, 4);
        Assert.Equal(["a", "b"], Tags(item));
        Assert.True(input.IsFocused);
        Assert.Equal("Removed the tag c", Said(shell));
        WindowInput.Backspace(shell.Window, 1);
        Assert.Equal(["a"], Tags(item));

        WindowInput.Type(shell.Window, " ");
        WindowInput.Backspace(shell.Window, 1);
        Assert.Equal(["a"], Tags(item));
        WindowInput.Backspace(shell.Window, 2);
        Assert.Empty(Tags(item));
    });

    /// <summary>Undo in the tag row brings removed tags back one at a time, each in its old place, after the box's own text and never an item from Trash.</summary>
    [Fact]
    public Task Undo_in_the_tag_row_brings_back_removed_tags_last_first_in_their_old_places() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-undo-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.First(row => row.Title != "github");
        items.DeleteCommand.Press();
        items.DeleteCommand.ExecutionTask!.Finish();
        var rows = items.Rows.Count;
        Assert.True(items.CanUndo);
        var item = Editing(shell, "a", "b", "c");

        shell.Tap(RemoveOf(Chips(shell)[1]));
        shell.Settle();
        var input = shell.Named<AutoCompleteBox>("EditTag").GetVisualDescendants().OfType<TextBox>().First();
        Assert.True(input.IsFocused);
        Assert.Equal("Removed the tag b", Said(shell));
        WindowInput.Backspace(shell.Window, 1);
        Assert.Equal(["a"], Tags(item));

        WindowInput.Type(shell.Window, "xy");
        shell.Window.KeyPressQwerty(PhysicalKey.Z, Command);
        Assert.Equal(["a"], Tags(item));
        for (var step = 0; step < 3 && input.CanUndo; step++)
        {
            shell.Commands.All.Single(command => command.Header == Strings.Undo).Run();
            shell.Settle();
        }

        Assert.Equal(string.Empty, input.Text ?? string.Empty);
        Assert.Equal(["a"], Tags(item));

        Undo(shell);
        Assert.Equal(["a", "c"], Tags(item));
        Assert.Equal("Brought back the tag c", Said(shell));
        Assert.True(RemoveOf(Chips(shell)[0]).Focus(NavigationMethod.Tab));
        Undo(shell);
        Assert.Equal(["a", "b", "c"], Tags(item));
        Assert.True(input.IsFocused);

        Undo(shell);
        Assert.True(RemoveOf(Chips(shell)[0]).Focus(NavigationMethod.Tab));
        Undo(shell);
        Assert.Equal(["a", "b", "c"], Tags(item));
        Assert.Equal(rows, items.Rows.Count);
        Assert.True(items.CanUndo);

        // A tag typed again is not brought back twice.
        input.Focus();
        WindowInput.Backspace(shell.Window, 2);
        WindowInput.Type(shell.Window, "b");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Undo(shell);
        Assert.Equal(["a", "b", "c"], Tags(item));

        WindowInput.Backspace(shell.Window, 1);
        item.CancelCommand.Execute(null);
        shell.Settle();
        item.EditCommand.Execute(null);
        item.AddFirstTagCommand.Execute(null);
        shell.Settle();
        var kept = Tags(item);
        FocusBox(shell);
        Undo(shell);
        Assert.Equal(kept, Tags(item));
        Assert.Equal(rows, items.Rows.Count);

        item.DraftTag = "d";
        item.AddTagCommand.Execute(null);
        WindowInput.Backspace(shell.Window, 1);
        Assert.True(item.RestoreTagCommand.CanExecute(null));
        shell.PressLock();
        shell.UntilLocked();
        Assert.False(item.RestoreTagCommand.CanExecute(null));
        Assert.Null(item.TagChange);
    });

    /// <summary>A malformed tag that names a protected stage is drawn in Edit, and its removal, which ends that protection, still asks at Save, whichever way it went, and not once it is back.</summary>
    [Fact]
    public Task Removing_a_protected_stages_tag_by_key_still_asks_at_Save() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-protected-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var github = items.Rows.Single(row => row.Title == "github");
        Assert.True(shell.Session.Unlocked!.AddTag(github.Name, "env:shop:Prod"));
        var item = Editing(shell);
        FocusBox(shell);
        WindowInput.Backspace(shell.Window, 1);
        Assert.Empty(Tags(item));
        item.SaveCommand.Execute(null);
        shell.Settle();
        Assert.True(item.IsConfirmingSave);
        FocusBox(shell);
        Undo(shell);
        Assert.Equal(["env:shop:Prod"], Tags(item));
        Assert.False(item.IsConfirmingSave);
        Assert.Contains("env:shop:Prod", shell.Session.Unlocked!.Tags(github.Name)!);
    });

    private static RawInputModifiers Command => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static EntryDetailViewModel Editing(RenderedShell shell, params string[] tags)
    {
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = null;
        items.Selected = items.Rows.Single(row => row.Title == "github");
        var item = items.Detail!;
        item.EditCommand.Execute(null);
        item.AddFirstTagCommand.Execute(null);
        foreach (var tag in tags)
        {
            item.DraftTag = tag;
            item.AddTagCommand.Execute(null);
        }

        shell.Settle();
        return item;
    }

    private static List<TagChip> Chips(RenderedShell shell) => [.. shell.Named<TagEditor>("TagsEditor").GetVisualDescendants().OfType<TagChip>()];

    private static Button RemoveOf(TagChip chip) =>
        chip.FindAncestorOfType<ContentPresenter>()!.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("chip-remove"));

    private static string[] Tags(EntryDetailViewModel item) => [.. item.DraftTags.Select(chip => chip.Tag)];

    private static TextBox FocusBox(RenderedShell shell)
    {
        var input = Input(shell.Named<AutoCompleteBox>("EditTag"));
        Assert.True(input.Focus(NavigationMethod.Tab));
        WindowInput.Drain();
        return input;
    }

    // A held key arrives as presses with one release at the end.
    private static void Hold(RenderedShell shell, int presses)
    {
        for (var press = 0; press < presses; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        }

        shell.Window.KeyReleaseQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        shell.Settle();
    }

    private static void Undo(RenderedShell shell)
    {
        shell.Window.KeyPressQwerty(PhysicalKey.Z, Command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Z, Command);
        shell.Settle();
    }

    private static string? Said(RenderedShell shell) =>
        shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live")).Text;

    private static Rect At(RenderedShell shell, Visual part) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(shell.Window)!.Value);

    private static Color Brush(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out var found) ? ((ISolidColorBrush)found!).Color : default;

    private static Color Foreground(Button button) => ((ISolidColorBrush)button.Foreground!).Color;

    private static TextBox Input(AutoCompleteBox input) => input.GetVisualDescendants().OfType<TextBox>().First();
}
