using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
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
            var add = editor.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "EditAddTag");
            Assert.Equal("EditTag", input.Name);
            Assert.Contains("icon", add.Classes);
            Assert.Equal(Strings.AddTag, AutomationProperties.GetName(add));
            Assert.Equal(AutoCompleteFilterMode.ContainsOrdinal, input.FilterMode);
            Assert.Equal("env:billing:prod", input.PlaceholderText);
            Assert.False(add.IsEffectivelyEnabled);
            Assert.True(Input(input).Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            var chip = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
            Assert.Equal("work", AutomationProperties.GetName(chip));
            Assert.Equal(24, chip.Bounds.Height);
            Assert.Equal(13, chip.FontSize);
            Assert.Equal(13, chip.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "work").FontSize);
            Assert.True(chip.TranslatePoint(new Point(chip.Bounds.Width, 0), input)!.Value.X <= 0);
            Assert.True(input.IsKeyboardFocusWithin);
            Assert.InRange(row.Bounds.Height, 20, cell.Height - 16);

            var label = CheckLabel();
            var template = row.Template;
            row.Template = null;
            WindowInput.Drain();
            row.Template = template;
            WindowInput.Drain();
            Assert.NotSame(label, CheckLabel());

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
            Assert.Contains(project.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "shield-check" && icon.IsEffectivelyVisible);
            var remove = Assert.Single(project.GetVisualDescendants().OfType<Button>());
            Assert.Equal("Remove the tag billing · prod", AutomationProperties.GetName(remove));
            Assert.True(remove.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            Assert.Equal(1, remove.FindAncestorOfType<HoverActions>()!.Opacity);
            WindowInput.Enter(window);
            Assert.Empty(next.DraftTags);
            Assert.Equal("work", Assert.Single(first.DraftTags).Tag);

            Assert.True(Input(input).Focus(NavigationMethod.Tab));
            WindowInput.Type(window, "travel");
            Assert.Equal("travel", next.DraftTag);
            Assert.True(add.IsEffectivelyEnabled);
            WindowInput.Tap(window, add);
            Assert.Equal("travel", Assert.Single(next.DraftTags).Tag);
            Assert.Equal("work", Assert.Single(first.DraftTags).Tag);
            Assert.True(Input(input).Focus(NavigationMethod.Tab));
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
    public Task Long_tags_wrap_without_pushing_remove_or_add_out_of_the_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-long-tag-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        var item = items.Detail!;
        item.EditCommand.Execute(null);
        item.DraftTag = new string('a', 120);
        item.AddTagCommand.Execute(null);
        item.DraftTag = new string('b', 120);
        shell.Settle();

        var input = shell.Named<AutoCompleteBox>("EditTag");
        var editor = input.FindAncestorOfType<TagEditor>()!;
        editor.Width = 200;
        shell.Settle();
        var chip = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
        var remove = Assert.Single(chip.GetVisualDescendants().OfType<Button>());
        var add = shell.Named<Button>("EditAddTag");
        Assert.Equal(new Size(24, 24), remove.Bounds.Size);
        Assert.Equal(chip.Bounds.Height, remove.Bounds.Height);
        Assert.Equal(new Size(28, 28), add.Bounds.Size);
        Assert.True(input.Bounds.Width > 28);
        Assert.True(chip.TranslatePoint(new Point(0, chip.Bounds.Height), input)!.Value.Y <= 0);
        foreach (var button in new[] { remove, add })
        {
            var origin = button.TranslatePoint(default, editor)!.Value;
            Assert.InRange(origin.X, 0, editor.Bounds.Width - button.Bounds.Width);
            Assert.InRange(origin.Y, 0, editor.Bounds.Height - button.Bounds.Height);
        }

        Assert.True(remove.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        Assert.Empty(item.DraftTags);
        Assert.True(add.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        Assert.Equal(new string('b', 120), Assert.Single(item.DraftTags).Tag);
    });

    [Fact]
    public Task New_item_names_a_project_and_keeps_duplicate_and_malformed_tags_distinct() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-tag-editor-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        var form = items.NewItem!;
        form.AddFieldCommand.Execute(NewItemField.Tags);
        shell.Settle();
        var input = shell.Named<AutoCompleteBox>("NewItemTag");
        var editor = input.FindAncestorOfType<TagEditor>()!;
        var text = Input(input);
        var add = editor.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "EditAddTag");
        Assert.DoesNotContain("icon", add.Classes);
        Assert.Contains(add.GetVisualDescendants().OfType<TextBlock>(), word => word.Text == Strings.AddTag && word.IsEffectivelyVisible);
        Assert.Equal(Strings.Tags, AutomationProperties.GetName(text));
        Assert.Equal(AutoCompleteFilterMode.ContainsOrdinal, input.FilterMode);
        Assert.True(text.Focus(NavigationMethod.Tab));
        WindowInput.Type(shell.Window, "env:billing:prod");
        WindowInput.Enter(shell.Window);
        Assert.Equal("env:billing:prod", Assert.Single(form.ShownTags).Tag);
        Assert.True(input.IsKeyboardFocusWithin);
        var project = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>());
        Assert.Contains(project.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "billing · prod");
        Assert.Equal("env:billing:prod", ToolTip.GetTip(project));
        Assert.Equal("billing · prod, protected", AutomationProperties.GetName(project));

        WindowInput.Type(shell.Window, "env:billing:prod");
        WindowInput.Enter(shell.Window);
        Assert.Single(form.ShownTags);
        Assert.True(shell.Named<TextBlock>("NewItemTagProblem").IsEffectivelyVisible);
        form.DraftTag = "env:";
        shell.Settle();
        Assert.False(shell.Named<TextBlock>("NewItemTagProblem").IsEffectivelyVisible);
        WindowInput.Enter(shell.Window);
        var broken = Assert.Single(editor.GetVisualDescendants().OfType<TagChip>(), chip => chip.Classes.Contains("warn"));
        Assert.Contains("malformed", AutomationProperties.GetName(broken), StringComparison.Ordinal);
        Assert.Contains("puts this item in no project", Assert.IsType<string>(ToolTip.GetTip(broken)), StringComparison.Ordinal);
        Assert.Contains(broken.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "alert-triangle" && icon.IsEffectivelyVisible);
        var remove = Assert.Single(broken.GetVisualDescendants().OfType<Button>());
        shell.Hover(broken);
        Assert.Equal(1, remove.FindAncestorOfType<HoverActions>()!.Opacity);
        shell.Tap(remove);
        Assert.Equal("env:billing:prod", Assert.Single(form.ShownTags).Tag);
        Assert.True(form.ShowsTags);
    });

    private static TextBox Input(AutoCompleteBox input) => input.GetVisualDescendants().OfType<TextBox>().First();
}
