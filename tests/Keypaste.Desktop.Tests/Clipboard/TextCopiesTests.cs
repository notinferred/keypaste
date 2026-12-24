using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Clipboard;

/// <summary>Copy and cut in a text box go through keypaste's own clipboard, and put there what Avalonia's would have.</summary>
[Trait("Level", "UI")]
public sealed class TextCopiesTests
{
    [Fact]
    public Task Copy_puts_the_selection_on_the_clipboard() => HeadlessSession.On(async () =>
    {
        using var typed = new Typed();

        typed.Press(Key.C);

        Assert.True(typed.Answered);
        Assert.Equal(ClipboardContents.Hash("list"), await ClipboardContents.HashAsync(typed.Window));
        Assert.Equal("a shopping list", typed.Box.Text);
    });

    [Fact]
    public Task Cut_also_removes_it_and_undo_brings_it_back() => HeadlessSession.On(async () =>
    {
        using var typed = new Typed();

        typed.Press(Key.X);

        Assert.True(typed.Answered);
        Assert.Equal(ClipboardContents.Hash("list"), await ClipboardContents.HashAsync(typed.Window));
        Assert.Equal("a shopping ", typed.Box.Text);
        typed.Box.Undo();
        Assert.Equal("a shopping list", typed.Box.Text);
    });

    [Fact]
    public Task Selected_text_that_cannot_be_edited_is_copied_too() => HeadlessSession.On(async () =>
    {
        using var typed = new Typed();
        var shown = new SelectableTextBlock { Text = "a sentence", SelectionStart = 2, SelectionEnd = 10 };
        typed.Window.Content = shown;
        WindowInput.Drain();

        shown.Copy();

        Assert.True(typed.Answered);
        Assert.Equal(ClipboardContents.Hash("sentence"), await ClipboardContents.HashAsync(typed.Window));
    });

    [Fact]
    public Task A_masked_box_still_copies_and_cuts_nothing() => HeadlessSession.On(async () =>
    {
        using var typed = new Typed();
        typed.Box.PasswordChar = '*';

        typed.Press(Key.C);
        typed.Press(Key.X);

        Assert.Null(await ClipboardContents.HashAsync(typed.Window));
        Assert.Equal("a shopping list", typed.Box.Text);
    });

    [Fact]
    public Task A_cut_the_clipboard_refused_keeps_the_text() => HeadlessSession.On(async () =>
    {
        using var typed = new Typed();

        await TextCopies.CutAsync(typed.Box, new FakeClipboard { SetFails = true });

        Assert.Equal("a shopping list", typed.Box.Text);
    });

    /// <summary>On Windows a cut can wait a second or more for another program to let go of the clipboard.</summary>
    [Theory]
    [InlineData("nothing", " two three")]
    [InlineData("the selection", "one two three")]
    [InlineData("the text", "one two three four")]
    public Task A_cut_that_waited_removes_only_what_it_copied(string changed, string left) => HeadlessSession.On(async () =>
    {
        var box = new TextBox { Text = "one two three", SelectionStart = 0, SelectionEnd = 3 };
        var clipboard = new HeldClipboard { HoldWrites = true };
        var cutting = TextCopies.CutAsync(box, clipboard);

        switch (changed)
        {
            case "the selection":
                box.SelectionStart = 8;
                box.SelectionEnd = 13;
                break;
            case "the text":
                box.Text = "one two three four";
                box.SelectionStart = 0;
                box.SelectionEnd = 3;
                break;
        }

        clipboard.ReleaseWrites();
        await cutting;

        Assert.Equal("one", clipboard.Content);
        Assert.Equal(left, box.Text);
    });

    /// <summary>A box with the last word of its text selected, in a window that notes whether a copy was answered before Avalonia's own.</summary>
    private sealed class Typed : IDisposable
    {
        internal Typed()
        {
            Box = new TextBox { Text = "a shopping list", SelectionStart = 11, SelectionEnd = 15 };
            Window = new Window { Content = Box };
            Window.AddHandler(TextBox.CopyingToClipboardEvent, (_, e) => Answered |= e.Handled, handledEventsToo: true);
            Window.AddHandler(TextBox.CuttingToClipboardEvent, (_, e) => Answered |= e.Handled, handledEventsToo: true);
            Window.AddHandler(SelectableTextBlock.CopyingToClipboardEvent, (_, e) => Answered |= e.Handled, handledEventsToo: true);
            Window.Show();
            WindowInput.Drain();
        }

        internal TextBox Box { get; }

        internal Window Window { get; }

        internal bool Answered { get; private set; }

        internal void Press(Key key)
        {
            Box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers });
            WindowInput.Drain();
        }

        public void Dispose() => Window.Close();
    }
}
