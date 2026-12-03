using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Navigation;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>
/// An item's plain values are text a person can select, as KeePassXC's are, and a click copies the whole value and selects
/// it; a custom field's value shows while the pointer rests on its row, which holds no button.
/// </summary>
[Trait("Level", "UI")]
public sealed class SelectableValuesTests
{
    private static (RenderedShell Shell, EntriesViewModel Entries) OnGithub()
    {
        var shell = new RenderedShell("keypaste-selectable-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        return (shell, entries);
    }

    [Fact]
    public Task A_click_on_the_username_copies_and_selects_it_and_a_drag_selects_part_of_it() => HeadlessSession.On(async () =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var username = shell.Named<SelectableTextBlock>("UsernameText");

        shell.Tap(username);
        await JourneyDriverWait(() => shell.Clipboard.Content == "me");
        Assert.Equal("me", username.SelectedText);

        // A selection copied by the Copy command goes through the clipboard that clears itself, and is never the password.
        await shell.Clipboard.TryClearAsync();
        username.Focus();
        username.SelectionStart = 0;
        username.SelectionEnd = 1;
        RenderedShell.Drain();
        Assert.Equal(1, Math.Abs(username.SelectionEnd - username.SelectionStart));
        Session.JourneyDriver.Chord(shell.Window, PhysicalKey.C);
        RenderedShell.Drain();
        await JourneyDriverWait(() => shell.Clipboard.Content == "m");
        Assert.NotEqual(RenderedShell.Current, shell.Clipboard.Content);
    });

    [Fact]
    public Task A_custom_fields_value_shows_while_the_pointer_rests_on_its_row_which_holds_no_button() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var row = shell.Window.GetVisualDescendants().OfType<PressToCopy>().Single(value => value.DataContext is EntryFieldRow { Name: "API_TOKEN" });
        var cell = row.GetVisualDescendants().OfType<RevealedValue>().Single();
        Assert.Equal([row], row.FindAncestorOfType<FieldRow>()!.GetVisualDescendants().OfType<Button>());
        shell.Window.Activate();

        shell.Hover(row);
        Assert.Equal(RenderedShell.FieldValue, cell.Rendered);

        WindowInput.Leave(shell.Window);
        Assert.False(cell.IsRevealed);
    });

    private static async Task JourneyDriverWait(Func<bool> condition) => await Session.JourneyDriver.Until(condition);
}
