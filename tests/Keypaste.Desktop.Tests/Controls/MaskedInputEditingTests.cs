using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// A form's password field edits as the item pane's secret editor does, since it is that editor: the caret moves with the arrows, Home,
/// End and a click. Changes replace a range in the zeroing buffer behind its dots. Cut, Copy and undo remain off.
/// </summary>
[Trait("Level", "UI")]
public sealed class MaskedInputEditingTests
{
    [Fact]
    public Task Typing_and_deleting_act_where_the_caret_stands() => HeadlessSession.On(() =>
    {
        using var buffer = new SecretBuffer();
        var (window, field) = Show(buffer);
        var editor = field.Editor!;

        WindowInput.Click(window, field);
        WindowInput.Type(window, "acd");
        Assert.Equal(3, editor.Caret);

        Key(window, PhysicalKey.ArrowLeft);
        Key(window, PhysicalKey.ArrowLeft);
        WindowInput.Type(window, "b");
        Assert.Equal("abcd", new string(buffer.Value));
        Assert.Equal(2, editor.Caret);

        Key(window, PhysicalKey.Delete);
        Assert.Equal("abd", new string(buffer.Value));

        Key(window, PhysicalKey.Home);
        Assert.Equal(0, editor.Caret);
        Key(window, PhysicalKey.Delete);
        Assert.Equal("bd", new string(buffer.Value));

        Key(window, PhysicalKey.End);
        Assert.Equal(2, editor.Caret);
        WindowInput.Backspace(window, 1);
        Assert.Equal("b", new string(buffer.Value));
        Assert.Equal("•", editor.Drawn);
    });

    [Fact]
    public Task A_click_puts_the_caret_among_the_dots_where_it_lands() => HeadlessSession.On(() =>
    {
        using var buffer = new SecretBuffer();
        var (window, field) = Show(buffer);
        var editor = field.Editor!;

        WindowInput.Click(window, field);
        WindowInput.Type(window, "abcdefgh");
        Assert.Equal(new string('•', 8), editor.Drawn);

        DrawnFrame.Capture(window);
        var start = editor.TranslatePoint(new Point(1, editor.Bounds.Height / 2), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseUp(start, MouseButton.Left);
        WindowInput.Drain();

        Assert.Equal(0, editor.Caret);
        WindowInput.Type(window, "_");
        Assert.Equal("_abcdefgh", new string(buffer.Value));
    });

    [Fact]
    public Task A_click_accounts_for_the_scroll_of_long_masks() => HeadlessSession.On(() =>
    {
        using var buffer = new SecretBuffer();
        var (window, field) = Show(buffer);
        var editor = field.Editor!;
        WindowInput.Click(window, field);
        WindowInput.Type(window, new string('a', 100));
        DrawnFrame.Capture(window);

        var end = editor.TranslatePoint(new Point(editor.Bounds.Width - 2, editor.Bounds.Height / 2), window)!.Value;
        window.MouseDown(end, MouseButton.Left);
        window.MouseUp(end, MouseButton.Left);
        WindowInput.Drain();
        Assert.Equal(buffer.Length, editor.Caret);
    });

    [Fact]
    public Task Clicking_a_mask_cannot_split_an_emoji() => HeadlessSession.On(() =>
    {
        using var buffer = new SecretBuffer();
        var (window, field) = Show(buffer);
        var editor = field.Editor!;
        WindowInput.Click(window, field);
        window.KeyTextInput("\U0001F600");
        WindowInput.Drain();
        Assert.Equal(2, editor.Caret);

        var dot = new FormattedText("•", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(editor.FontFamily), editor.FontSize, editor.Foreground);
        var middle = editor.TranslatePoint(new Point(dot.WidthIncludingTrailingWhitespace, editor.Bounds.Height / 2), window)!.Value;
        window.MouseDown(middle, MouseButton.Left);
        window.MouseUp(middle, MouseButton.Left);
        WindowInput.Drain();

        Assert.True(editor.Caret is 0 or 2);
        Key(window, editor.Caret == 0 ? PhysicalKey.Delete : PhysicalKey.Backspace, RawInputModifiers.None);
        Assert.True(buffer.IsZeroed);
    });

    [Fact]
    public Task Selecting_dots_does_not_enable_copy_cut_or_undo() => HeadlessSession.On(() =>
    {
        using var buffer = new SecretBuffer();
        var (window, field) = Show(buffer);
        WindowInput.Click(window, field);
        WindowInput.Type(window, "secret");

        foreach (var key in new[] { PhysicalKey.A, PhysicalKey.C, PhysicalKey.X, PhysicalKey.Z, PhysicalKey.Y })
        {
            Key(window, key, RawInputModifiers.Control);
        }

        Key(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal("secret", new string(buffer.Value));
        Assert.Equal(5, field.Editor!.Caret);
        Assert.Equal(5, field.Editor.SelectionLength);

        var menu = (PointerMenu)field.Editor.ContextFlyout!;
        Assert.All(menu.Items.OfType<MenuItem>().Where(item => (string?)item.Header is "Cut" or "Copy"), item => Assert.False(item.IsEnabled));
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => (string?)item.Header == Resources.Strings.SelectAll);
        Key(window, PhysicalKey.Backspace);
        Assert.True(buffer.Value.SequenceEqual("t"));
        Assert.Equal(0, field.Editor.Caret);
    });

    private static (Window Window, MaskedInput Field) Show(SecretBuffer buffer)
    {
        var field = new MaskedInput { Width = 300 };
        field.Sink = new FormSecret(() => buffer, edit => { edit(); field.MaskedLength = buffer.Length; }, _ => Task.CompletedTask);
        var window = new MainWindow { Width = 480, Height = 240 };
        window.FindControl<ContentControl>("Root")!.Content = new StackPanel { Margin = new Thickness(40), Children = { field } };
        window.Show();
        WindowInput.Drain();
        return (window, field);
    }

    private static void Key(TopLevel window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        WindowInput.Drain();
    }
}
