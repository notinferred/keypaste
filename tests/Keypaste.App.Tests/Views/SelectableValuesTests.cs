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
/// An item's plain values are text a person can select, as KeePassXC's are, and a click still copies the whole value; a
/// custom field's Reveal and ⋯ show only while its row is hovered, focused or revealed, and its shield, a state, always.
/// </summary>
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
    public Task A_click_on_the_username_copies_it_and_a_drag_selects_part_of_it() => HeadlessSession.On(async () =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var username = shell.Named<SelectableTextBlock>("UsernameText");

        shell.Tap(username);
        await JourneyDriverWait(() => shell.Clipboard.Content == "me");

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
    public Task A_custom_fields_actions_show_on_hover_and_its_shield_always() => HeadlessSession.On(() =>
    {
        var (shell, _) = OnGithub();
        using var _ = shell;
        var actions = shell.Window.GetVisualDescendants().OfType<StackPanel>().Where(panel => panel.Name == "FieldActions").ToList();
        Assert.NotEmpty(actions);
        Assert.All(actions, panel => Assert.Equal(0, panel.Opacity));
        var shield = shell.Window.GetVisualDescendants().OfType<Control>().First(control => control.Name == "FieldProtected" && control.IsEffectivelyVisible);
        Assert.Equal(1, shield.Opacity);

        var row = actions[0].FindAncestorOfType<FieldRow>()!;
        shell.Hover(row);
        Assert.Equal(1, actions[0].Opacity);

        WindowInput.Leave(shell.Window);
        Assert.Equal(0, actions[0].Opacity);

        // Revealed, its Hide stays in reach after the pointer leaves.
        shell.Tap(actions[0].GetVisualDescendants().OfType<RevealButton>().First());
        WindowInput.Leave(shell.Window);
        Assert.Equal(1, actions[0].Opacity);
    });

    private static async Task JourneyDriverWait(Func<bool> condition) => await Session.JourneyDriver.Until(condition);
}
