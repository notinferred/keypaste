using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>Outside an item's own forms, the buttons that act on a box are no Tab stop either and stand in the box's menu; a card keeps its stops.</summary>
[Trait("Level", "UI")]
public sealed class BoxActionsTests
{
    private static void Press(TopLevel window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        WindowInput.Drain();
    }

    private static Control Focused(TopLevel window) => Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());

    private static List<string> Rows(Control box) =>
        [.. Assert.IsType<BoxMenu>(box.ContextFlyout).Items.OfType<MenuItem>().Select(row => row.Header as string ?? string.Empty)];

    // As the menu key asks, which the unlock screen's window hears from the system and the headless one doesn't.
    private static void OpenMenu(Control box)
    {
        box.RaiseEvent(new ContextRequestedEventArgs());
        WindowInput.Drain();
        Assert.True(box.ContextFlyout!.IsOpen, "the box's menu did not open");
    }

    private static void Choose(Control box, string words)
    {
        var menu = (BoxMenu)box.ContextFlyout!;
        Menus.Choose(menu, menu.Items.OfType<MenuItem>().Single(row => row.Header as string == words));
    }

    private static List<string> ShowsFromItsMenuAlone(TopLevel window, MaskedInput input)
    {
        const string typed = "SENTINEL-TYPED-5d1e";
        var box = input.Editor!;
        WindowInput.Click(window, box);
        WindowInput.Type(window, typed);
        Press(window, PhysicalKey.Tab);
        Assert.NotSame(input.Eye, Focused(window));

        box.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
        OpenMenu(box);
        var rows = Rows(box);
        Assert.Equal("Reveal", rows[0]);
        Assert.All(((BoxMenu)box.ContextFlyout!).Items.OfType<MenuItem>(), row => AutomationSurface.AssertNothingExposes(row, typed));
        Choose(box, "Reveal");
        Assert.True(input.GetVisualDescendants().OfType<RevealedValue>().Single().IsRevealed, "Reveal did not show the value");
        Assert.Same(box, Focused(window));
        Assert.DoesNotContain("Reveal", Rows(box));
        return rows;
    }

    [Theory]
    [InlineData("CurrentPassword")]
    [InlineData("AccessNewPassword")]
    [InlineData("AccessConfirmPassword")]
    [InlineData("ReplacementEnvValue")]
    public Task A_masked_box_in_the_app_shows_from_its_menu(string field) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-actions-");
        var rows = ShowsFromItsMenuAlone(shell.Window, shell.OpenField(field));

        if (field == "ReplacementEnvValue")
        {
            Assert.Contains("Generate a value", rows);
            Assert.False(KeyboardNavigation.GetIsTabStop(shell.Named<Button>("ReplacementEnvGenerate")));
        }
    });

    [Theory]
    [InlineData("Password")]
    [InlineData("NewPassword")]
    [InlineData("ConfirmPassword")]
    [InlineData("BackupPassword")]
    public Task A_masked_box_on_the_unlock_screen_shows_from_its_menu(string field) => HeadlessSession.On(async () =>
    {
        using var unlock = new RenderedUnlock();
        ShowsFromItsMenuAlone(unlock.Window, await unlock.OpenField(field));
    });

    /// <summary>Return held on a row of the password's menu does not go on to unlock; a fresh one does.</summary>
    [Theory]
    [InlineData("Select all")]
    [InlineData("Paste")]
    public Task Return_held_in_the_unlock_screen_s_menu_does_not_unlock(string choice) => HeadlessSession.On(async () =>
    {
        using var unlock = new RenderedUnlock();
        var password = await unlock.OpenField("Password");
        var box = password.Editor!;
        var submitted = 0;
        password.Submitted += (_, _) => submitted++;
        box.Focus(NavigationMethod.Tab);
        WindowInput.Type(unlock.Window, "wrong password");
        OpenMenu(box);

        for (var step = 0; Focused(unlock.Window) is not MenuItem { Header: string words } || words != choice; step++)
        {
            Assert.True(step < 10, $"{choice} was not reached");
            Press(unlock.Window, PhysicalKey.ArrowDown);
        }

        Hold(3);
        Menus.WaitOutTheExit((MenuFlyout)box.ContextFlyout!);
        Hold(5);
        Assert.Equal(0, submitted);
        unlock.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WindowInput.Drain();
        Press(unlock.Window, PhysicalKey.Enter);
        Assert.Equal(1, submitted);

        void Hold(int repeats)
        {
            for (var repeat = 0; repeat < repeats; repeat++)
            {
                unlock.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                WindowInput.Drain();
            }
        }
    });

    [Fact]
    public Task A_new_variable_goes_from_its_name_to_its_value_and_its_type_is_in_the_menu() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-variable-");
        var value = shell.OpenNewVariable();
        var name = shell.Named<TextBox>("NewVariableName");
        name.Focus(NavigationMethod.Tab);
        WindowInput.Type(shell.Window, "PORT");
        Press(shell.Window, PhysicalKey.Tab);
        Assert.Same(value, Focused(shell.Window));
        Press(shell.Window, PhysicalKey.Tab);
        Assert.False(shell.Named<FieldRow>("AddRow").IsKeyboardFocusWithin, $"Tab from the value stopped at {Focused(shell.Window).Name} in its row");
        Press(shell.Window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(value, Focused(shell.Window));
        Press(shell.Window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(name, Focused(shell.Window));
        Press(shell.Window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.False(shell.Named<FieldRow>("AddRow").IsKeyboardFocusWithin, "the row is a stop of its own");

        value.Focus(NavigationMethod.Tab);
        OpenMenu(value);
        Assert.Equal("Change type…", Rows(value)[0]);
    });

    [Fact]
    public Task A_search_is_cleared_from_its_menu_and_Tab_passes_its_clear_button() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-box-search-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var search = shell.Named<SearchField>("TitleSearch");
        search.Focus(NavigationMethod.Tab);
        OpenMenu(search);
        Assert.DoesNotContain("Clear search", Rows(search));
        Press(shell.Window, PhysicalKey.Escape);
        Menus.WaitOutTheExit((BoxMenu)search.ContextFlyout!);

        search.Focus(NavigationMethod.Tab);
        WindowInput.Type(shell.Window, "git");
        Press(shell.Window, PhysicalKey.Tab);
        Assert.NotEqual("PART_Clear", Focused(shell.Window).Name);
        search.Focus(NavigationMethod.Tab);
        OpenMenu(search);
        Choose(search, "Clear search");
        Assert.True(string.IsNullOrEmpty(search.Text));
        Assert.True(search.IsKeyboardFocusWithin);
    });
}
