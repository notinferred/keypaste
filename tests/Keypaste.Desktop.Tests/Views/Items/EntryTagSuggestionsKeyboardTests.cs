using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Edit's tag box offers the vault's project tags as one is typed, and Return adds the highlighted one. What is half typed stays typed until Return or Save adds it or a lock drops it.</summary>
[Trait("Level", "UI")]
public sealed class EntryTagSuggestionsKeyboardTests
{
    [Fact]
    public Task Typing_offers_a_project_tag_that_Down_and_Return_add() =>
        HeadlessSession.On(() =>
        {
            using var shell = Shell();
            var item = HalfTyped(shell);
            var box = shell.Named<AutoCompleteBox>("EditTag");

            Press(shell, PhysicalKey.ArrowDown);
            Assert.Equal("env:billing:prod", item.DraftTag);
            Assert.Empty(item.DraftTags);

            Press(shell, PhysicalKey.Enter);
            Assert.False(box.IsDropDownOpen);
            Assert.Equal("env:billing:prod", Assert.Single(item.DraftTags).Tag);
            Assert.Empty(item.DraftTag);
            Assert.True(box.IsKeyboardFocusWithin);
        });

    [Fact]
    public Task A_click_elsewhere_keeps_a_half_typed_tag_that_only_Save_adds() =>
        HeadlessSession.On(() =>
        {
            using var shell = Shell();
            var item = HalfTyped(shell);
            var box = shell.Named<AutoCompleteBox>("EditTag");

            shell.Tap(shell.Named<UsernameBox>("DraftUsername"));
            shell.Tap(shell.Named<UsernameBox>("DraftUsername"));
            Assert.False(box.IsKeyboardFocusWithin);
            Assert.False(box.IsDropDownOpen);
            Assert.True(item.IsEditing);
            Assert.Equal("prod", item.DraftTag);
            Assert.Empty(item.DraftTags);

            item.SaveCommand.Press();
            shell.Settle();
            Assert.False(item.IsEditing);
            Assert.Equal(["prod"], shell.Session.Unlocked!.Tags(item.Name));
        });

    [Fact]
    public Task A_lock_drops_a_half_typed_tag_in_an_item_and_in_a_new_one() =>
        HeadlessSession.On(() =>
        {
            using (var shell = Shell())
            {
                var item = HalfTyped(shell);
                item.AddTagCommand.Press();
                WindowInput.Type(shell.Window, "prod");
                var box = shell.Named<AutoCompleteBox>("EditTag");
                shell.PressLock();
                AssertDropped(shell, box, item.DraftTag, item.DraftTags.Count, item.TagSuggestions.Count);
            }

            using (var shell = Shell())
            {
                var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
                entries.BeginAddCommand.Press();
                var form = entries.NewItem!;
                form.AddFieldCommand.Execute(NewItemField.Tags);
                shell.Settle();
                var box = shell.Named<AutoCompleteBox>("NewItemTag");
                box.GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
                WindowInput.Type(shell.Window, "travel");
                WindowInput.Enter(shell.Window);
                WindowInput.Type(shell.Window, "prod");
                Assert.Equal("prod", form.DraftTag);
                Assert.Single(form.ShownTags);
                shell.PressLock();
                Assert.Null(entries.NewItem);
                AssertDropped(shell, box, form.DraftTag, form.ShownTags.Count, form.TagSuggestions.Count);
            }
        });

    private static void AssertDropped(RenderedShell shell, AutoCompleteBox box, string typed, int tags, int suggestions)
    {
        Assert.Empty(typed);
        Assert.Equal(0, tags);
        Assert.Equal(0, suggestions);
        Assert.False(box.IsDropDownOpen);
        Assert.True(string.IsNullOrEmpty(box.Text), "the closed editor still holds what was typed");
        Assert.DoesNotContain(shell.Window.GetVisualDescendants(), visual => visual is TextBox { Text: "prod" });
    }

    private static RenderedShell Shell() => new(
        "keypaste-tag-suggestions-",
        vault => ProjectVariables.Set(vault, "billing", "prod", "PROD_KEY", "SENTINEL-PROD-VALUE-2c7a19"));

    /// <summary>Edits an item with no tag and types part of a project's, with the suggestions open.</summary>
    private static EntryDetailViewModel HalfTyped(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        var box = shell.Named<AutoCompleteBox>("EditTag");
        box.GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        shell.Window.KeyTextInput("prod");
        RenderedShell.Drain();
        Assert.True(box.IsDropDownOpen);
        Assert.Equal("prod", entries.Detail.DraftTag);
        return entries.Detail;
    }

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
