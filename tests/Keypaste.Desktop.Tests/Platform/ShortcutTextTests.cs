using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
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

    /// <summary>Return is one sign in every menu and button on every system: the library's icon, never a character or a word.</summary>
    [Theory]
    [InlineData("Windows")]
    [InlineData("Linux")]
    [InlineData("MacOS")]
    public Task News_menu_draws_Return_as_the_icon_buttons_show(string drawnAs) => HeadlessSession.On(() => As(drawnAs, () =>
    {
        using var shell = new RenderedShell("keypaste-shortcut-text-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (_, drawn) = shell.OpenMenu("NewButton");

        var keys = drawn.GetVisualDescendants().OfType<TextBlock>().Where(text => text is { Name: "PART_InputGestureText", IsEffectivelyVisible: true }).ToList();
        var sign = Assert.Single(keys.SelectMany(text => text.GetVisualDescendants().OfType<KpIcon>()));
        Assert.Equal(ShortcutText.ReturnIcon, sign.Icon);
        Assert.True(sign is { Size: > 0, Bounds.Width: > 0, IsEffectivelyVisible: true }, "Return's sign takes no room in its row");
        Assert.DoesNotContain(keys, text => text.Text is "Enter" or "↩" or "↵");
    }));

    /// <summary>A Mac's Move to Trash draws ⌫ as the library's icon after its ⌘, since the bundled character for it lies over the mark before it.</summary>
    [Fact]
    public Task Move_to_Trash_draws_Backspace_as_an_icon_beside_its_Command() => HeadlessSession.On(() => As("MacOS", () =>
    {
        using var shell = new RenderedShell("keypaste-shortcut-trash-");
        var keys = new TextBlock();
        shell.Window.Content = keys;
        MenuKeys.SetOf(keys, new KeyGesture(Key.Back, KeyModifiers.Meta));
        shell.Settle();

        Assert.Equal("⌘", string.Concat(keys.Inlines!.OfType<Run>().Select(run => run.Text)));
        var sign = Assert.Single(keys.GetVisualDescendants().OfType<KpIcon>());
        Assert.Equal(ShortcutText.BackspaceIcon, sign.Icon);
        using var marks = new TextLayout("⌘", new Typeface(keys.FontFamily), keys.FontSize, null);
        Assert.True(sign.TranslatePoint(default, keys)!.Value.X >= marks.WidthIncludingTrailingWhitespace - 0.1, "Backspace's sign lies over the mark before it");

        MenuKeys.SetOf(keys, new KeyGesture(Key.D, KeyModifiers.Meta));
        Assert.Equal("⌘D", keys.Text);
        Assert.Empty(keys.GetVisualDescendants().OfType<KpIcon>());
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
