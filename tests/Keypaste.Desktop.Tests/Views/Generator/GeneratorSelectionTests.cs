using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Generator;

[Trait("Level", "UI")]
public sealed class GeneratorSelectionTests
{
    [Theory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public Task Select_all_on_open_copies_the_visible_value_through_history_and_the_countdown(RawInputModifiers command) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-select-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<RevealedValue>("GeneratedValue");
        var generated = preview.Rendered;
        Assert.True(preview.IsRevealed);
        var before = Highlight();
        Press(shell, PhysicalKey.A, command);
        Assert.True(preview.IsFocused);
        Assert.Equal(generated.Length, Assert.IsType<SelectableReveal>(preview).SelectionLength);
        Assert.True(Highlight() > before);
        Assert.Equal(0, shell.Clipboard.SetCount);
        AutomationSurface.AssertNothingExposes(shell.Window, generated);
        var peer = ControlAutomationPeer.CreatePeerForElement(preview);
        Assert.Null(peer.GetProvider<IValueProvider>());
        Assert.IsType<ControlAutomationPeer>(peer);
        Assert.False(string.IsNullOrWhiteSpace(peer.GetName()));

        Press(shell, PhysicalKey.C, command);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content == generated);
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());
        shell.Clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Null(shell.Clipboard.Content);

        // The top of the first character changes fill, away from both the focus ring and the glyph.
        byte Highlight()
        {
            using var frame = shell.Window.CaptureRenderedFrame()!;
            var point = preview.TranslatePoint(new Point(4, 1), shell.Window)!.Value;
            var scale = shell.Window.RenderScaling;
            return FramePixels.Read(frame, pixels => pixels.Row((int)(point.Y * scale))[4 * (int)(point.X * scale)]);
        }
    });

    /// <summary>The preview hides after the time any revealed value does, which is not the person hiding it: the next value shows as each one does.</summary>
    [Fact]
    public Task The_shown_value_hides_after_its_time_and_the_next_one_shows() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-time-");
        shell.Window.SetValue(CopyableValue.ClockProperty, shell.Clock);
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<RevealedValue>("GeneratedValue");
        shell.Clock.Advance(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        shell.Settle();
        Assert.True(preview.IsRevealed);

        shell.Clock.Advance(TimeSpan.FromSeconds(1));
        shell.Settle();
        Assert.False(preview.IsRevealed);

        shell.Shell.GeneratorPopover!.RegenerateCommand.Press();
        shell.Settle();
        Assert.True(preview.IsRevealed);
    });

    [Theory]
    [InlineData(false, RawInputModifiers.Control)]
    [InlineData(false, RawInputModifiers.Meta)]
    [InlineData(true, RawInputModifiers.Control)]
    [InlineData(true, RawInputModifiers.Meta)]
    public Task Copy_takes_the_whole_value_with_no_selection_a_partial_selection_or_the_mask(bool words, RawInputModifiers command) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-whole-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Shell.GeneratorPopover!.Generator.UseWords = words;
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        var generated = preview.Rendered;
        Assert.True(preview.Focus(NavigationMethod.Tab));
        Assert.Equal(0, preview.SelectionLength);
        CopyWhole();

        Press(shell, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Assert.Equal(1, preview.SelectionLength);
        var beforeCut = shell.Clipboard.SetCount;
        Press(shell, PhysicalKey.X, command);
        Assert.Equal(beforeCut, shell.Clipboard.SetCount);
        Assert.True(preview.Rendered == generated);
        Assert.Equal(1, preview.SelectionLength);
        CopyWhole();

        shell.Tap(shell.Named<RevealButton>("RevealGenerated"));
        shell.Settle();
        Assert.False(preview.IsRevealed);
        Assert.Equal(0, preview.SelectionLength);
        Assert.True(shell.Named<Button>("CopyGenerated").IsEffectivelyEnabled);
        CopyWhole();
        Assert.False(preview.IsRevealed);
        Assert.Equal(0, preview.SelectionLength);
        shell.Clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Null(shell.Clipboard.Content);

        void CopyWhole()
        {
            var before = shell.Clipboard.SetCount;
            Press(shell, PhysicalKey.C, command);
            Assert.Equal(before + 1, shell.Clipboard.SetCount);
            Assert.True(shell.Clipboard.ContentWasSetAsASecret);
            Assert.True(shell.Clipboard.Content == generated);
            var vault = shell.Session.Unlocked!;
            var record = Assert.Single(vault.ReadGeneratorHistory());
            using var kept = vault.ReadGenerated(record.Id);
            Assert.True(kept!.Value.SequenceEqual(generated));
        }
    });

    [Fact]
    public Task The_keyboard_can_reach_both_ends_of_a_wrapped_value_at_double_size() => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(200);
        try
        {
            using var shell = new RenderedShell("keypaste-generator-scroll-");
            shell.Window.MinWidth = 720;
            shell.Window.Width = 720;
            shell.Shell.OpenGeneratorCommand.Execute(null);
            shell.Shell.GeneratorPopover!.Generator.Length = GeneratorViewModel.MaximumLength;
            shell.Settle();
            var preview = shell.Named<RevealedValue>("GeneratedValue");
            var scroll = shell.Named<ScrollViewer>("GeneratedValueBox");
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(preview.Focus(NavigationMethod.Tab));
            Press(shell, PhysicalKey.End, RawInputModifiers.Control);
            Assert.Equal(scroll.Extent.Height, scroll.Offset.Y + scroll.Viewport.Height, 1.0);
            Press(shell, PhysicalKey.Home, RawInputModifiers.Control);
            Assert.Equal(0, scroll.Offset.Y);
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    [Theory]
    [InlineData(FlowDirection.LeftToRight)]
    [InlineData(FlowDirection.RightToLeft)]
    public Task Dragging_backwards_and_extending_with_Shift_still_copies_and_keeps_the_whole_value_once(FlowDirection direction) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-drag-");
        shell.Window.FlowDirection = direction;
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        var generated = preview.Rendered;
        var frame = shell.Named<ScrollViewer>("GeneratedValueBox");
        var middle = preview.TranslatePoint(new Point(0, preview.Bounds.Height / 2), frame)!.Value.Y;
        Assert.Equal(frame.Bounds.Height / 2, middle, 1.0);
        using var layout = new TextLayout(generated, new Typeface(preview.FontFamily), preview.RenderedFontSize, preview.Foreground);
        Point At(int position) => preview.TranslatePoint(layout.HitTestTextPosition(position).TopLeft + new Point(1, 8), shell.Window)!.Value;

        shell.Window.MouseDown(At(11), MouseButton.Left);
        shell.Window.MouseMove(At(4), RawInputModifiers.LeftMouseButton);
        shell.Window.MouseUp(At(4), MouseButton.Left);
        shell.Settle();
        Assert.Equal(4, preview.SelectionStart);
        Assert.Equal(7, preview.SelectionLength);
        Press(shell, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(3, preview.SelectionStart);
        Assert.Equal(8, preview.SelectionLength);
        Assert.Equal(0, shell.Clipboard.SetCount);
        AutomationSurface.AssertNothingExposes(shell.Window, generated[3..11]);
        Press(shell, PhysicalKey.C, RawInputModifiers.Control);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content == generated);
        var vault = shell.Session.Unlocked!;
        var kept = Assert.Single(vault.ReadGeneratorHistory());
        using var value = vault.ReadGenerated(kept.Id);
        Assert.True(value!.Value.SequenceEqual(generated));

        shell.Tap(shell.Named<Button>("CopyGenerated"));
        shell.Settle();
        Assert.True(shell.Clipboard.Content == generated);
        Assert.Single(vault.ReadGeneratorHistory());
        Press(shell, PhysicalKey.A, RawInputModifiers.Control);
        Assert.Equal(generated.Length, preview.SelectionLength);
        shell.PressLock();
        Assert.Null(shell.Clipboard.Content);
        Assert.False(preview.IsRevealed);
        Assert.Equal(0, preview.SelectionLength);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_items_Edit_menu_leaves_the_generators_shortcuts_to_the_preview(bool alreadyEditing) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-mac-");
        var detail = shell.OpenPane();
        var commands = new AppCommands(new AppCommandHost
        {
            Session = shell.Session,
            Shell = () => shell.Shell,
            Unlock = () => null,
            Window = () => shell.Window,
        }, mac: true);
        var edit = AppMenu.Bar(commands.Menus).Items.OfType<NativeMenuItem>().Single(item => item.Header == "Edit").Menu!;
        var select = edit.Items.OfType<NativeMenuItem>().Single(item => item.Header == "Select all");
        var copy = edit.Items.OfType<NativeMenuItem>().Single(item => item.Header == "Copy");
        Assert.Equal(new KeyGesture(Key.A, KeyModifiers.Meta), select.Gesture);
        Assert.Equal(new KeyGesture(Key.C, KeyModifiers.Meta), copy.Gesture);
        Assert.True(copy.Command!.CanExecute(null));

        if (alreadyEditing)
        {
            detail.EditCommand.Execute(null);
            shell.Settle();
            shell.Tap(shell.Named<Button>("ReplacementPasswordGenerate"));
        }
        else
        {
            detail.GeneratePasswordCommand.Execute(null);
        }

        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        Assert.Same(shell.Named<Button>("RegenerateGenerated"), shell.Window.FocusManager!.GetFocusedElement());
        // An enabled Edit menu command takes its shortcut before the focused control sees it on macOS.
        Assert.False(select.Command!.CanExecute(null));
        Assert.False(copy.Command.CanExecute(null));
        Press(shell, PhysicalKey.A, RawInputModifiers.Meta);
        Assert.True(preview.IsFocused);
        Assert.Equal(preview.Rendered.Length, preview.SelectionLength);
        Assert.False(copy.Command.CanExecute(null));
        Assert.Null(commands.ForChord(Key.C, KeyModifiers.Meta));
        Press(shell, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content == preview.Rendered);
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());

        RevealedValue.HideShown();
        shell.Settle();
        Assert.False(preview.IsRevealed);
        Assert.Equal(0, preview.SelectionLength);
        Assert.False(select.Command.CanExecute(null));
        Assert.False(copy.Command.CanExecute(null));
        Assert.Null(commands.ForChord(Key.C, KeyModifiers.Meta));
        var copies = shell.Clipboard.SetCount;
        Press(shell, PhysicalKey.A, RawInputModifiers.Meta);
        Press(shell, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal(0, preview.SelectionLength);
        Assert.Equal(copies + 1, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content == detail.NewPasswordGenerator!.Value.Compose());
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());
        Assert.True(detail.NewPassword.Holds(RenderedShell.Current));
    });

    [Fact]
    public Task Use_takes_the_whole_password_while_a_range_is_selected() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-use-range-");
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        var generated = preview.Rendered;
        Assert.True(preview.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Assert.Equal(1, preview.SelectionLength);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(detail.NewPassword.Holds(generated));
        Assert.Null(detail.GeneratorPopover);
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());

        var editor = shell.Named<SecretEditor>("ReplacementPassword");
        WindowInput.Click(shell.Window, editor);
        Press(shell, PhysicalKey.End, RawInputModifiers.None);
        Press(shell, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal(1, editor.SelectionLength);
        Press(shell, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Clipboard.Content == generated);
        var record = Assert.Single(shell.Session.Unlocked.ReadGeneratorHistory());
        using var kept = shell.Session.Unlocked.ReadGenerated(record.Id);
        Assert.True(kept!.Value.SequenceEqual(generated));
    });

    [Fact]
    public Task A_new_value_a_refusal_and_Hide_clear_the_selection_and_masked_text_cannot_be_selected() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-hide-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        var panel = shell.Shell.GeneratorPopover!;
        Press(shell, PhysicalKey.A, RawInputModifiers.Meta);
        Assert.True(preview.SelectionLength > 0);
        panel.RegenerateCommand.Execute(null);
        shell.Settle();
        Assert.Equal(0, preview.SelectionLength);
        Press(shell, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == preview.Rendered);

        Press(shell, PhysicalKey.A, RawInputModifiers.Control);
        panel.Generator.MinimumDigits = panel.Generator.Length;
        shell.Settle();
        Assert.NotNull(panel.Generator.Error);
        Assert.False(panel.Value.HasValue);
        Assert.False(preview.IsRevealed);
        Assert.Empty(preview.Rendered);
        Assert.Equal(0, preview.SelectionLength);
        Assert.False(shell.Named<Button>("CopyGenerated").IsEffectivelyEnabled);
        Press(shell, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(1, shell.Clipboard.SetCount);
        panel.Generator.MinimumDigits = 0;
        shell.Settle();
        Assert.True(preview.IsRevealed);
        Assert.True(preview.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.A, RawInputModifiers.Control);
        Assert.True(preview.SelectionLength > 0);
        RevealedValue.HideShown();
        shell.Settle();
        Assert.Equal(0, preview.SelectionLength);
        Assert.Equal(new string('•', 12), preview.Rendered);
        Assert.False(preview.Focus(NavigationMethod.Tab));
        shell.Tap(preview);
        Press(shell, PhysicalKey.A, RawInputModifiers.Control);
        Press(shell, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(0, preview.SelectionLength);
        Assert.Equal(2, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == panel.Value.Compose());
        Assert.Equal(2, shell.Session.Unlocked!.ReadGeneratorHistory().Count);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Hide_and_New_value_release_a_drag_before_the_pointer_is_lifted(bool hide) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-capture-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        IPointer? pointer = null;
        preview.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
        Point At(double left) => preview.TranslatePoint(new Point(left, 8), shell.Window)!.Value;
        shell.Window.MouseDown(At(1), MouseButton.Left);
        shell.Window.MouseMove(At(78), RawInputModifiers.LeftMouseButton);
        Assert.Same(preview, pointer!.Captured);
        Assert.True(preview.SelectionLength > 0);
        if (hide)
        {
            RevealedValue.HideShown();
        }
        else
        {
            shell.Shell.GeneratorPopover!.RegenerateCommand.Execute(null);
        }

        shell.Settle();
        Assert.Null(pointer.Captured);
        shell.Window.MouseUp(At(99), MouseButton.Left);
        Assert.Equal(0, preview.SelectionLength);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task A_setting_keeps_its_own_select_all_and_a_closed_generator_keeps_no_selection() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-setting-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Shell.GeneratorPopover!.Generator.IsAdvancedOpen = true;
        shell.Settle();
        var box = shell.Named<TextBox>("SymbolSetBox");
        Assert.True(box.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.A, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Assert.True(box.IsFocused);
        Assert.Equal(box.Text, box.SelectedText);
        Press(shell, PhysicalKey.C, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Assert.True(box.IsFocused);
        Assert.Empty(shell.Session.Unlocked!.ReadGeneratorHistory());
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        Assert.True(preview.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.A, RawInputModifiers.Control);
        Assert.True(preview.SelectionLength > 0);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(preview.IsRevealed);
        Assert.Equal(0, preview.SelectionLength);
        Assert.Null(shell.Shell.GeneratorPopover);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task A_reopened_previews_selection_reuses_the_value_already_in_history() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-history-");
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        shell.Settle();
        var first = detail.NewPasswordGenerator!;
        var generated = first.Reveal()!;
        first.UseCommand.Press();
        shell.Settle();
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());
        detail.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        Assert.True(preview.Rendered == generated);
        Assert.True(preview.Focus(NavigationMethod.Tab));
        Press(shell, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        Assert.Equal(1, preview.SelectionLength);
        Press(shell, PhysicalKey.C, RawInputModifiers.Control);
        Assert.True(shell.Clipboard.Content == generated);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Single(shell.Session.Unlocked!.ReadGeneratorHistory());
    });

    [Theory]
    [InlineData(PhysicalKey.End, PhysicalKey.Home, RawInputModifiers.None)]
    [InlineData(PhysicalKey.ArrowRight, PhysicalKey.ArrowLeft, RawInputModifiers.Meta)]
    public Task End_then_shift_home_selects_the_current_wrapped_line(PhysicalKey end, PhysicalKey home, RawInputModifiers modifiers) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-end-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Shell.GeneratorPopover!.Generator.Length = 256;
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        using var layout = new TextLayout(preview.Rendered, new Typeface(preview.FontFamily), preview.RenderedFontSize, preview.Foreground,
            TextAlignment.Left, TextWrapping.Wrap, maxWidth: preview.Bounds.Width);
        Assert.True(layout.TextLines.Count > 2);
        Assert.True(preview.Focus(NavigationMethod.Tab));
        Press(shell, end, modifiers);
        Press(shell, home, modifiers | RawInputModifiers.Shift);
        Assert.Equal(layout.TextLines[0].Length, preview.SelectionLength);
        Assert.Equal(0, preview.SelectionStart);

        // End on the third visible row must not scroll to the start of the fourth.
        Press(shell, PhysicalKey.ArrowDown, RawInputModifiers.None);
        Press(shell, PhysicalKey.ArrowDown, RawInputModifiers.None);
        Press(shell, end, modifiers);
        Assert.InRange(shell.Named<ScrollViewer>("GeneratedValueBox").Offset.Y, 0, 1);
        Press(shell, home, modifiers | RawInputModifiers.Shift);
        var line = layout.TextLines[2];
        Assert.Equal(line.FirstTextSourceIndex, preview.SelectionStart);
        Assert.Equal(line.Length, preview.SelectionLength);
        Press(shell, PhysicalKey.C, modifiers == RawInputModifiers.None ? RawInputModifiers.Control : modifiers);
        Assert.True(shell.Clipboard.Content == preview.Rendered);
    });

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
    }
}
