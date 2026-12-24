using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Every shortcut the app writes follows the system it draws itself for, in one form: ⌘K on macOS, Ctrl K on Windows and Linux.</summary>
[Trait("Level", "UI")]
public sealed class ShortcutTextTests
{
    [Theory]
    [InlineData("MacOS", "⌘K", "⌘F", "⇧⌘C", "↩", "⌃⌘K")]
    [InlineData("Windows", "Ctrl K", "Ctrl F", "Ctrl Shift C", "Enter", "Alt Shift K")]
    [InlineData("Linux", "Ctrl K", "Ctrl F", "Ctrl Shift C", "Enter", "Alt Shift K")]
    public Task Every_written_shortcut_follows_the_drawn_system(string drawnAs, string search, string find, string username, string enter, string global) => HeadlessSession.On(() => As(drawnAs, () =>
    {
        Assert.Equal(search, SearchBarViewModel.ShortcutHint);
        Assert.Equal(find, ShellViewModel.SearchShortcut);
        Assert.EndsWith(username, ShortcutText.CopyUsername, StringComparison.Ordinal);
        Assert.Equal(enter, ShortcutText.ReturnKey);
        Assert.Equal(global, ShortcutText.Global(GlobalChord.Default(DrawnSystem.IsMac), DrawnSystem.IsMac));
    }));

    [Theory]
    [InlineData("Windows", Key.N, KeyModifiers.Control, "Ctrl N")]
    [InlineData("Windows", Key.C, KeyModifiers.Control | KeyModifiers.Shift, "Ctrl Shift C")]
    [InlineData("Windows", Key.OemPlus, KeyModifiers.Control, "Ctrl +")]
    [InlineData("Windows", Key.F11, KeyModifiers.None, "F11")]
    [InlineData("Linux", Key.Delete, KeyModifiers.None, "Delete")]
    [InlineData("MacOS", Key.D, KeyModifiers.Meta, "⌘D")]
    [InlineData("MacOS", Key.Back, KeyModifiers.Meta, "⌘⌫")]
    [InlineData("MacOS", Key.G, KeyModifiers.Meta | KeyModifiers.Alt, "⌥⌘G")]
    public Task A_menu_rows_keys_take_the_same_form(string drawnAs, Key key, KeyModifiers modifiers, string written) => HeadlessSession.On(() => As(drawnAs, () =>
        Assert.Equal(written, ShortcutText.Menu(new KeyGesture(key, modifiers)))));

    [Fact]
    public Task News_menu_draws_its_keys_in_that_form() => HeadlessSession.On(() => As("Windows", () =>
    {
        using var shell = new RenderedShell("keypaste-shortcut-text-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (_, drawn) = shell.OpenMenu("NewButton");

        var keys = drawn.GetVisualDescendants().OfType<TextBlock>().Where(text => text is { Name: "PART_InputGestureText", Text.Length: > 0 }).Select(text => text.Text);
        Assert.Equal([ShortcutText.ReturnKey], keys);
    }));

    private static void As(string system, Action act)
    {
        var was = DrawnSystem.Current;
        DrawnSystem.Current = Enum.Parse<DesktopSystem>(system);

        try
        {
            act();
        }
        finally
        {
            DrawnSystem.Current = was;
        }
    }
}
