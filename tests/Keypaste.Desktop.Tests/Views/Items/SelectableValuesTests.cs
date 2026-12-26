using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// An item's plain values are text a person selects as in any text view: a click places the caret and copies
/// nothing, a double-click takes a word, a triple-click a line, a drag what it passes and Shift with an arrow extends from
/// the keyboard; Copy on a selection goes through the clipboard that clears itself. A masked value is never selectable text.
/// </summary>
[Trait("Level", "UI")]
public sealed class SelectableValuesTests
{
    private const string _notes = "Recovery codes are in the safe\nOrg owner: platform team";

    private static RenderedShell OnGithub(Action<Vault>? seed = null)
    {
        var shell = new RenderedShell("keypaste-selectable-", seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        shell.Frame();
        return shell;
    }

    private static void WithNotesAndTypedRegion(Vault vault) =>
        vault.EditItem(
            new EntryName(string.Empty, "github"),
            new ItemEdit { Notes = _notes, Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text)] });

    private static void Key(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    [Fact]
    public Task A_click_on_a_values_text_places_the_caret_without_opening_Edit_or_copying() => HeadlessSession.On(() =>
    {
        using var shell = OnGithub();
        var url = shell.Named<SelectableTextBlock>("UrlText");

        url.SelectionStart = url.SelectionEnd = url.Text!.Length;
        // Its start, clear of the buttons at the row's end.
        shell.Window.MouseDown(url.TranslatePoint(new Avalonia.Point(4, url.Bounds.Height / 2), shell.Window)!.Value, MouseButton.Left);
        shell.Window.MouseUp(url.TranslatePoint(new Avalonia.Point(4, url.Bounds.Height / 2), shell.Window)!.Value, MouseButton.Left);
        RenderedShell.Drain();

        Assert.Null(shell.Clipboard.Content);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), part => part.Name == "UrlEditor" && part.IsEffectivelyVisible);
        Assert.False(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Detail!.IsEditing);
        Assert.True(url.IsFocused);
        Assert.Equal(url.SelectionStart, url.SelectionEnd);
        var caret = url.SelectionEnd;
        Assert.InRange(caret, 0, 1);
        Key(shell, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Assert.Equal(url.Text.Substring(caret, 1), url.SelectedText);
        Assert.Null(shell.Clipboard.Content);
    });

    [Fact]
    public Task Shift_and_the_arrows_select_from_the_caret_and_Copy_takes_the_selection_through_the_countdown() => HeadlessSession.On(async () =>
    {
        using var shell = OnGithub();
        var username = shell.Named<SelectableTextBlock>("UsernameText");
        username.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Key(shell, PhysicalKey.Home);

        Key(shell, PhysicalKey.ArrowRight, RawInputModifiers.Shift);

        Assert.Equal("m", username.SelectedText);
        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        RenderedShell.Drain();
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content == "m");
        Assert.True(shell.Shell.Clipboard.IsCounting, "a copied selection did not go through the clipboard that clears itself");

        Key(shell, PhysicalKey.End, RawInputModifiers.Shift);
        Assert.Equal("me", username.SelectedText);
        Key(shell, PhysicalKey.ArrowLeft);
        Assert.Equal(string.Empty, username.SelectedText);
    });

    /// <summary>When the item was made and last changed, Details' Created and Changed, are text a person selects.</summary>
    [Fact]
    public Task Created_and_changed_are_selectable_text() => HeadlessSession.On(() =>
    {
        using var shell = OnGithub();

        foreach (var name in new[] { "CreatedText", "ChangedText" })
        {
            Assert.IsType<SelectableValueText>(shell.Named<Control>(name));
            Assert.True(shell.Named<Control>(name).Focusable);
        }
    });

    [Fact]
    public Task A_plain_typed_field_shows_in_the_clear_as_selectable_text_and_a_hidden_one_never_does() => HeadlessSession.On(() =>
    {
        using var shell = OnGithub(WithNotesAndTypedRegion);
        CopyableValue Row(string name) =>
            shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EntryFieldRow row && row.Name == name);

        var region = Row("Region").GetVisualDescendants().OfType<SelectableTextBlock>().Single(text => text.IsEffectivelyVisible);
        Assert.Equal(RenderedShell.PlainFieldValue, region.Text);
        Assert.False(Row("Region").RevealToggle!.IsVisible, "a plain field offers to reveal");

        var token = Row("API_TOKEN");
        Assert.DoesNotContain(token.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.IsEffectivelyVisible);
        Assert.False(token.GetVisualDescendants().OfType<RevealedValue>().Single().IsRevealed);
    });

    [Fact]
    public Task An_unprotected_field_with_no_type_stays_masked_as_an_imported_one_does() => HeadlessSession.On(() =>
    {
        using var shell = OnGithub();
        var region = shell.Window.GetVisualDescendants().OfType<CopyableValue>().Single(value => value.DataContext is EntryFieldRow { Name: "Region" });

        Assert.DoesNotContain(region.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.IsEffectivelyVisible);
        Assert.True(region.RevealToggle!.IsVisible);
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.PlainFieldValue);
    });

    [Fact]
    public Task Copy_on_a_plain_value_with_nothing_selected_copies_that_value_never_the_password() => HeadlessSession.On(async () =>
    {
        using var shell = OnGithub(WithNotesAndTypedRegion);
        var username = shell.Named<SelectableTextBlock>("UsernameText");
        username.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Assert.Equal(username.SelectionStart, username.SelectionEnd);

        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content is not null);
        Assert.Equal("me", shell.Clipboard.Content);

    });

    [Fact]
    public Task Copy_on_a_revisions_plain_value_copies_that_value_never_todays_password() => HeadlessSession.On(async () =>
    {
        const string earlier = "Earlier notes";
        using var shell = OnGithub(vault =>
        {
            vault.EditItem(new EntryName(string.Empty, "github"), new ItemEdit { Notes = earlier });
            vault.EditItem(new EntryName(string.Empty, "github"), new ItemEdit { Notes = "Later notes" });
        });
        var history = shell.Shell.Content is EntriesViewModel entries ? entries.Detail!.History : throw new InvalidOperationException("Items is not shown");
        history.ToggleCommand.Press();
        RenderedShell.Drain();
        history.Selected = history.Rows[0];
        RenderedShell.Drain();
        shell.Frame();

        var notes = shell.Named<SelectableTextBlock>("RevisionNotes");
        Assert.Equal(earlier, notes.Text);
        notes.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        await Session.JourneyDriver.Until(() => shell.Clipboard.Content is not null);

        Assert.Equal(earlier, shell.Clipboard.Content);
    });
}
