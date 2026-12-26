using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Every masked field, typed into through the window and read from the frames Skia drew.
/// </summary>
/// <remarks>
/// <para>
/// A field is focused by a click the platform hit-tests and typed into one keystroke at a time.
/// At each length the frame is searched for what was typed, in the typeface the field draws in,
/// within the field and, where the value is long enough not to occur by chance, across the whole
/// window. The mask found where the value is not is the positive beside each negative, and the
/// last step of each field makes it draw the characters to show the search would have seen them.
/// </para>
/// <para>
/// The automation half is the length-only differential made over the whole window rather than the field: two values of
/// one length sharing no character leave the same surface, and neither is on it. A new master password's strength, its meter and its
/// word, is what the form says of the value on purpose, so it is left out of the comparison and swept for the value like the rest.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class DrawnMaskTests
{
    // The first character is the whole one-character value, so no path or label may hold it.
    private const string _pool = "¤ZXJ#%&@WVKq";

    // Shares no character with the pool and has a letter or a symbol wherever it has one, so the two are drawn in the same colours.
    private const string _unlike = "+HMT$*!?LNRy";
    private const string _alpha = "QZXJ#%&@WVKq";
    private const string _beta = "0123456789ab";

    // A fixture directory whose name holds Q, which the vault-name tooltip showed while Q was the one-character value.
    private const string _recordedFixture = "keypaste-drawn-v7uQny";

    public static TheoryData<string> UnlockFields => ["Password", "BackupPassword", "NewPassword", "ConfirmPassword"];

    public static TheoryData<string> ShellFields =>
    [
        "CurrentPassword", "AccessNewPassword", "AccessConfirmPassword",
        "NewEntryPassword", "NewItemKeyValue",
    ];

    /// <summary>The stored secrets edited in place, whose editor draws the value while it is edited in front and its dots otherwise.</summary>
    public static TheoryData<string> SecretEditors => ["ReplacementPassword", "EditedFieldValue", "CellEditor"];

    [Theory]
    [MemberData(nameof(UnlockFields))]
    public Task An_unlock_field_never_draws_what_is_typed(string name) => HeadlessSession.On(async () =>
    {
        using var screen = new RenderedUnlock();
        NeverDrawn(screen.Window, await screen.OpenField(name));
    });

    [Theory]
    [MemberData(nameof(ShellFields))]
    public Task A_shell_field_never_draws_what_is_typed(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        NeverDrawn(shell.Window, shell.OpenField(name));
    });

    /// <summary>
    /// A value longer than its field scrolls, so its last dots and the caret after them stay in view, as a line of text keeps its caret: the
    /// caret, the one mark the height of the line, stands within the field once 60 spaced dots overflow a new item's password.
    /// </summary>
    [Fact]
    public Task A_long_typed_value_scrolls_so_its_last_dots_and_the_caret_stay_in_view() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = Editor(shell.OpenField("NewEntryPassword"));
        WindowInput.HoldCaret(editor);
        WindowInput.Click(shell.Window, editor);
        WindowInput.Type(shell.Window, Secret(60));
        Assert.True(editor.HasCaret, "the field has no caret to keep in view");

        var frame = shell.Frame();
        var origin = editor.TranslatePoint(default, shell.Window)!.Value;
        var within = PixelRect.FromRect(new Rect(origin, editor.Bounds.Size), frame.Scaling).Intersect(frame.Everywhere);
        var shape = frame.Shape(within);
        var tallest = Enumerable.Range(0, within.Width).Max(x => Enumerable.Range(0, within.Height).Count(y => shape[(y * within.Width) + x]));

        // A dot is a few pixels high; only the caret runs most of the line's height.
        Assert.True(tallest >= within.Height / 2, $"no caret stands within the field after 60 dots (tallest mark {tallest} of {within.Height} px): the value did not scroll to its end");
    });

    [Fact]
    public Task The_one_character_value_is_on_no_surface_before_typing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(_recordedFixture);
        var field = shell.OpenField("NewItemKeyValue");

        Assert.Contains(AutomationSurface.Of(shell.Window), found => found.Text.Contains(_recordedFixture, StringComparison.Ordinal));
        NeverDrawn(shell.Window, field);
    });

    [Theory]
    [MemberData(nameof(ShellFields))]
    public Task Locking_mid_entry_leaves_neither_value_nor_mask_in_the_next_frame(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var field = shell.OpenField(name);
        var value = Secret(24);

        WindowInput.Click(shell.Window, field);
        WindowInput.Type(shell.Window, value);

        var typed = shell.Frame();
        var style = Style(field);
        Assert.True(typed.Shows(Shown(field), style, typed.Of(field, shell.Window)), "the mask is not drawn before the lock");

        shell.PressLock();
        Assert.True(shell.IsLocked);

        var locked = shell.Frame();
        Assert.False(locked.Shows(value, style, locked.Everywhere), "the typed value is drawn after the lock");
        Assert.False(locked.Shows(new string('•', value.Length), style, locked.Everywhere), "the mask is drawn after the lock");
        AutomationSurface.AssertNothingExposes(shell.Window, value);
    });

    [Theory]
    [MemberData(nameof(UnlockFields))]
    public Task An_unlock_field_leaves_the_window_surface_the_same_for_any_value(string name) => HeadlessSession.On(async () =>
    {
        using var screen = new RenderedUnlock();
        Differential(screen.Window, await screen.OpenField(name));
    });

    [Theory]
    [MemberData(nameof(ShellFields))]
    public Task A_shell_field_leaves_the_window_surface_the_same_for_any_value(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        Differential(shell.Window, shell.OpenField(name));
    });

    /// <summary>
    /// A stored secret edited in place draws what is typed in its own cell while the window is in front, as the person edits it, and
    /// nowhere once the window loses the front, where its dots show one per character.
    /// </summary>
    [Theory]
    [MemberData(nameof(SecretEditors))]
    public Task A_secret_editor_draws_what_is_typed_only_in_its_cell_and_only_in_front(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = 1400;
        var editor = shell.OpenEditor(name);
        var style = TextStyle.Of(editor);

        foreach (var length in new[] { 5, 24 })
        {
            shell.Window.Activate();
            WindowInput.Drain();
            editor.Sink!.Clear();
            var value = Secret(length);
            WindowInput.Type(shell.Window, value);

            var frame = WithoutCaret(shell, editor);
            Assert.True(frame.Shows(value, style, frame.Of(editor, shell.Window)), $"{name} does not draw the {length}-character value being edited");
            AutomationSurface.AssertNothingExposes(shell.Window, value);

            WindowInput.Deactivate(shell.Window);
            var masked = shell.Frame();
            Assert.False(masked.Shows(value, style, masked.Everywhere), $"{name} draws a {length}-character value once the window lost the front");
            Assert.Equal(new string('•', length), editor.Drawn);
        }
    });

    /// <summary>
    /// The search that finds a value in its editor finds none there while the editor is empty, draws dots or draws another value of the same
    /// length and kinds of character, nor while the value itself is drawn a line away.
    /// </summary>
    /// <remarks>A picture can't tell apart two values that differ in one similar character, which can score above the threshold; which value it is, is checked by the text the editor holds.</remarks>
    [Theory]
    [MemberData(nameof(SecretEditors))]
    public Task A_secret_editor_is_not_read_as_drawing_a_value_it_does_not_draw_in_its_cell(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Window.Width = 1400;
        var editor = shell.OpenEditor(name);
        var style = TextStyle.Of(editor);
        var page = (Visual)shell.Window.Content!;

        foreach (var length in new[] { 5, 24 })
        {
            var value = Secret(length);
            var cell = shell.Frame().Of(editor, shell.Window);

            editor.Sink!.Clear();
            NotFound("nothing typed", WithoutCaret(shell, editor));

            var other = Repeated(_unlike, length);
            WindowInput.Type(shell.Window, other);
            var another = WithoutCaret(shell, editor);
            Assert.True(another.Shows(other, style, cell), $"{name} does not draw the other {length}-character value");
            NotFound("another value drawn", another);

            editor.Sink.Clear();
            WindowInput.Type(shell.Window, value);
            page.RenderTransform = new TranslateTransform(0, editor.Bounds.Height);
            var moved = WithoutCaret(shell, editor);
            Assert.True(moved.Shows(value, style, moved.Of(editor, shell.Window)), $"{name} does not draw the {length}-character value a line away");
            NotFound("the value drawn a line away", moved);
            page.RenderTransform = null;

            WindowInput.Deactivate(shell.Window);
            Assert.Equal(new string('•', length), editor.Drawn);
            NotFound("dots drawn", shell.Frame());
            shell.Window.Activate();
            WindowInput.Drain();

            void NotFound(string drawn, DrawnFrame frame)
            {
                var score = frame.Score(value, style, cell);
                Assert.True(score < DrawnFrame.Threshold, $"{name} is read as drawing a {length}-character value with {drawn}: {score:F3}");
            }
        }
    });

    [Theory]
    [MemberData(nameof(SecretEditors))]
    public Task Locking_mid_edit_leaves_neither_value_nor_mask_in_the_next_frame(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor(name);
        var style = TextStyle.Of(editor);
        var value = Secret(24);

        editor.Sink!.Clear();
        WindowInput.Type(shell.Window, value);
        var typed = WithoutCaret(shell, editor);
        Assert.True(typed.Shows(value, style, typed.Of(editor, shell.Window)), "the value is not drawn before the lock");

        // A person's lock asks about a project's unsaved value first, so what meets one half typed is the idle lock.
        if (name == "CellEditor")
        {
            shell.Session.Lock(VaultLockReason.Idle);
            shell.UntilLocked();
        }
        else
        {
            shell.PressLock();
        }

        Assert.True(shell.IsLocked);

        var locked = shell.Frame();
        Assert.False(locked.Shows(value, style, locked.Everywhere), "the typed value is drawn after the lock");
        Assert.False(locked.Shows(new string('•', value.Length), style, locked.Everywhere), "the mask is drawn after the lock");
        AutomationSurface.AssertNothingExposes(shell.Window, value);
    });

    [Theory]
    [MemberData(nameof(SecretEditors))]
    public Task A_secret_editor_leaves_the_window_surface_the_same_for_any_value(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var editor = shell.OpenEditor(name);
        Assert.Equal(_alpha.Length, _beta.Length);
        Assert.Empty(_alpha.Intersect(_beta));

        WindowInput.Leave(shell.Window);
        editor.Sink!.Clear();
        WindowInput.Type(shell.Window, _alpha);
        var first = AutomationSurface.Of(shell.Window);

        editor.Sink.Clear();
        WindowInput.Type(shell.Window, _beta);
        var second = AutomationSurface.Of(shell.Window);
        Assert.NotEmpty(second);

        var difference = FirstDifference(first, second);
        AutomationSurface.AssertNothingExposes(shell.Window, _alpha);
        AutomationSurface.AssertNothingExposes(shell.Window, _beta);
        Assert.True(difference is null, difference);
    });

    private static void NeverDrawn(Window window, Control field)
    {
        NotOnScreenBeforeTyping(window);
        WindowInput.Click(window, field);
        var value = string.Empty;

        foreach (var length in new[] { 1, 5, 24, 64 })
        {
            Clear(window, field);
            Assert.Equal(0, Length(field));

            value = Secret(length);
            WindowInput.Type(window, value);
            Assert.Equal(length, Length(field));

            var frame = DrawnFrame.Capture(window);
            var within = frame.Of(field, window);
            var style = Style(field);

            Assert.False(frame.Shows(value, style, within), $"{field.Name} draws a {length}-character value");

            if (length >= 5)
            {
                Assert.False(frame.Shows(value, style, frame.Everywhere), $"the window draws a {length}-character value typed into {field.Name}");
            }

            // The positive beside the negative: what the field does draw is found where it is.
            if (length <= 24)
            {
                Assert.True(frame.Shows(Shown(field), style, within), $"{field.Name}'s {length}-dot mask is not found");
            }

            AutomationSurface.AssertNothingExposes(window, value);
        }

        // Had the field drawn the characters, the search above would have found them: unmasked, its editor draws the value it holds.
        Clear(window, field);
        WindowInput.Type(window, value[..24]);
        Editor(field).AlwaysMasked = false;
        WindowInput.Drain();
        var leaked = DrawnFrame.Capture(window);
        Assert.True(leaked.Shows(value[..24], Style(field), leaked.Of(field, window)), $"a value drawn by {field.Name} is not found");
    }

    private static void Differential(Window window, Control field)
    {
        Assert.Equal(_alpha.Length, _beta.Length);
        Assert.Empty(_alpha.Intersect(_beta));

        // A tip the pointer rests on opens on a timer, not on the value; the wait makes any such popup fail every run.
        WindowInput.Click(window, field);
        WindowInput.Leave(window);
        WindowInput.Type(window, _alpha);
        var first = WithoutStrength(window);

        Thread.Sleep(ToolTip.GetShowDelay(field) * 2);
        Clear(window, field);
        WindowInput.Type(window, _beta);
        var second = WithoutStrength(window);

        Assert.Equal(_beta.Length, Length(field));
        Assert.NotEmpty(second);

        // A difference must not hide what the sweeps find, and a whole-surface comparison's message truncates which tuple it was.
        var difference = FirstDifference(first, second);
        AutomationSurface.AssertNothingExposes(window, _alpha);
        AutomationSurface.AssertNothingExposes(window, _beta);
        Assert.True(difference is null, difference);
    }

    /// <summary>The window's surface less what its strength meter and word say, and the size of the line the word stands in, which rate the value as the form means them to.</summary>
    private static List<(string Source, string Text)> WithoutStrength(Window window)
    {
        var rating = window.GetVisualDescendants().OfType<Control>().Where(control => control.Name is "NewStrengthMeter" or "NewStrength" && control.IsEffectivelyVisible).ToList();

        // The line the word stands in sizes to the word.
        rating.AddRange(rating.Where(control => control.Name == "NewStrength").Select(word => (Control)word.GetVisualParent()!).ToList());
        var words = rating.OfType<TextBlock>().Select(word => word.Text).ToHashSet();
        var surface = AutomationSurface.Of(window).Where(entry => !words.Contains(entry.Text)).ToList();

        foreach (var entry in rating.SelectMany(AutomationSurface.Of))
        {
            surface.Remove(entry);
        }

        return surface;
    }

    private static string? FirstDifference(List<(string Source, string Text)> first, List<(string Source, string Text)> second)
    {
        for (var index = 0; index < Math.Min(first.Count, second.Count); index++)
        {
            if (first[index] != second[index])
            {
                return $"the surface differs at position {index}: {first[index]} and then {second[index]}";
            }
        }

        return first.Count == second.Count
            ? null
            : $"the surface has {first.Count} tuples and then {second.Count}, and the first one past the end is {(first.Count > second.Count ? first[second.Count] : second[first.Count])}";
    }

    /// <summary>A sweep that finds the one-character value before it is typed would read the window's own text as an exposure.</summary>
    private static void NotOnScreenBeforeTyping(Window window)
    {
        var value = Secret(1);

        foreach (var (source, text) in AutomationSurface.Of(window))
        {
            Assert.False(text.Contains(value, StringComparison.Ordinal), $"{source} holds the one-character value before anything is typed: {text}");
        }
    }

    /// <summary>The editor that draws the field: a form's masked input holds one, and an edit in place is one.</summary>
    private static SecretEditor Editor(Control field) => field as SecretEditor ?? ((MaskedInput)field).Editor!;

    private static int Length(Control field) => field is SecretEditor editor ? editor.Sink!.Length : ((MaskedInput)field).MaskedLength;

    // Through the sink where there is one, and otherwise by Backspace: Escape would also cancel the form the field stands in.
    private static void Clear(Window window, Control field)
    {
        if (field is SecretEditor editor)
        {
            editor.Sink!.Clear();
        }
        else if (field is MaskedInput { Sink: { } sink })
        {
            sink.Clear();
        }
        else
        {
            WindowInput.Backspace(window, Length(field));
        }
    }

    /// <summary>The face and size the field's editor draws its dots in.</summary>
    private static TextStyle Style(Control field) => TextStyle.Of(Editor(field));

    // The dots a field shows of what is typed: all of them, or in a field too narrow for them the last whole ones it scrolls to, a dot short
    // of its width for the caret, since its dots are the mask's spacing apart.
    private static string Shown(Control field)
    {
        var editor = Editor(field);
        var dot = new FormattedText("•", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(editor.FontFamily), editor.FontSize, Brushes.Black);
        var fits = (int)Math.Floor((editor.Bounds.Width + editor.MaskSpacing) / (dot.WidthIncludingTrailingWhitespace + editor.MaskSpacing)) - 1;
        return new string('•', Math.Min(editor.Drawn.Length, Math.Max(fits, 1)));
    }

    /// <summary>The next frame with the editor's caret left out: it stands against the last character, and the text searched for is drawn without one.</summary>
    private static DrawnFrame WithoutCaret(RenderedShell shell, SecretEditor editor)
    {
        editor.CaretBrush = Brushes.Transparent;
        var frame = shell.Frame();
        editor.ClearValue(SecretEditor.CaretBrushProperty);
        return frame;
    }

    private static string Secret(int length) => Repeated(_pool, length);

    private static string Repeated(string characters, int length) =>
        string.Concat(Enumerable.Range(0, length).Select(i => characters[i % characters.Length]));
}
