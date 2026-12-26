using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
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
    // Wrapped as a sentence is, this value's first line would end at a symbol, after two characters.
    private const string _symbolsEarly = """,|(?h<HGoCVMwLrrm}RnT)>hcWSc^U}AYT/gXIK*ga.vcKIwYe^vF!D-HtoLv,OUGV?dcLTe<oH_RTERNxDpbd{zPBZ+w)K!MppHW,TNLq.tsKq>oW((%#^*aQNb<p/=di.&+~{id[d<vcHFmmSZAM7mx:.Gt^by""";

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

    /// <summary>These values are mostly symbols, drawn in their own colour over several lines, and hold one digit to find.</summary>
    [Theory]
    [InlineData(100, """&/=TqU[K|wxLZM|c;~$z/:~c%R{$TgpKx~!_cEB<P&jw[?ALmsG&YNq(.*;$Zr)[g,o!.r~N@&/h*&j[pMSA#M,/?_}xR#Ax.spfZ%Z{s{f[$hmiX<Nm$UsYaC:ew^<~ERwQRewP:Yi-F{k%Y.$UopXu~Uev,U!Q>fQm/!VT#~yeLNrfsmKKbE/q]cQ>~b@w>W=zH|)>uk[o(S+QC~c%jqPVvyt+kYU@Bbh(^)@uvMq)N!zDt~Ya|>n=hp7i*h,!""")]
    [InlineData(200, """&/=TqU[K|wxLZM|c;~$z/:~c%R{$TgpKx~!_cEB<P&jw[?ALmsG&YNq(.*;$Zr)[g,o!.r~N@&/h*&j[pMSA#M,/?_}xR#Ax.spfZ%Z{s{f[$hmiX<Nm$UsYaC:ew^<~ERwQRewP:Yi-F{k%Y.$UopXu~Uev,U!Q>fQm/!VT#~yeLNrfsmKKbE/q]cQ>~b@w>W=zH|)>uk[o(S+QC~c%jqPVvyt+kYU@Bbh(^)@uvMq)N!zDt~Ya|>n=hp7i*h,!""")]
    [InlineData(100, """x%;qUou}BEP/%cg[j:_MrVPg~LQTDPxtPe%)QH:@/T,YNJCPJY_f?h?^q+qi#^V:guyZBpE%~h##-)WThai_*sKGv|%*s-~i||Rsk&nusef^Jj<zp!a@W/i;/[CCP@MtiU%_CCHD::R$m->kbESV-AQn(#GsC?_VV.X;Jq<.rZ/-xJ^f{sBij[P=eR)%}qadh<hAki%.H^CiR_(J<BykL!K$A./]yv)bZ=!ABE{.RQ$GTFtx!L*X[;VLPG7zx+Rn""")]
    [InlineData(200, """x%;qUou}BEP/%cg[j:_MrVPg~LQTDPxtPe%)QH:@/T,YNJCPJY_f?h?^q+qi#^V:guyZBpE%~h##-)WThai_*sKGv|%*s-~i||Rsk&nusef^Jj<zp!a@W/i;/[CCP@MtiU%_CCHD::R$m->kbESV-AQn(#GsC?_VV.X;Jq<.rZ/-xJ^f{sBij[P=eR)%}qadh<hAki%.H^CiR_(J<BykL!K$A./]yv)bZ=!ABE{.RQ$GTFtx!L*X[;VLPG7zx+Rn""")]
    [InlineData(100, _symbolsEarly)]
    [InlineData(200, _symbolsEarly)]
    public Task The_keyboard_and_the_pointer_select_the_character_drawn_where_the_highlight_is(int zoom, string value) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            using var shell = new RenderedShell("keypaste-generator-lines-");
            shell.Window.MinWidth = 720;
            shell.Window.Width = 720;
            shell.Shell.OpenGeneratorCommand.Execute(null);
            shell.Settle();
            var preview = shell.Named<SelectableReveal>("GeneratedValue");
            var scroll = shell.Named<ScrollViewer>("GeneratedValueBox");
            preview.Source = new FixedValue(value);
            preview.BeginReveal();
            shell.Settle();
            Assert.True(preview.Focus(NavigationMethod.Tab));
            Press(shell, PhysicalKey.End, RawInputModifiers.Control);
            Assert.Equal(scroll.Extent.Height, scroll.Offset.Y + scroll.Viewport.Height, 1.0);

            // The one digit is the only character drawn in the digits' brush, so its place is read from the picture, never from a layout.
            var digit = value.IndexOf('7', StringComparison.Ordinal);
            for (var at = value.Length; at > digit + 1; at--)
            {
                Press(shell, PhysicalKey.ArrowLeft, RawInputModifiers.None);
            }

            Press(shell, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Assert.Equal((digit, 1), (preview.SelectionStart, preview.SelectionLength));
            var drawn = Painted(shell, preview, RevealedValue.DigitBrushProperty);
            AssertHighlighted();

            var row = drawn.Center.Y;
            shell.Window.MouseDown(new Point(drawn.Left, row), MouseButton.Left);
            shell.Window.MouseMove(new Point(drawn.Right, row), RawInputModifiers.LeftMouseButton);
            shell.Window.MouseUp(new Point(drawn.Right, row), MouseButton.Left);
            shell.Settle();
            Assert.Equal((digit, 1), (preview.SelectionStart, preview.SelectionLength));
            AssertHighlighted();

            void AssertHighlighted()
            {
                var highlight = Painted(shell, preview, SelectableReveal.SelectionBrushProperty);
                Assert.True(highlight.Contains(drawn), $"The digit is drawn at {drawn} and the highlight at {highlight}.");
                Assert.True(highlight.Width < 2 * drawn.Width && highlight.Height < 2 * drawn.Height, $"The highlight at {highlight} covers more than the digit at {drawn}.");
            }
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    /// <summary>A line that ends inside a word makes the word hard to read back, so a passphrase's lines end after what stands between its words.</summary>
    [Theory]
    [InlineData(100, ".")]
    [InlineData(100, "_")]
    [InlineData(200, ",")]
    public Task A_passphrases_lines_end_between_its_words_and_it_is_still_one_value(int zoom, string separator) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            using var shell = new RenderedShell("keypaste-generator-words-");
            shell.Window.MinWidth = 720;
            shell.Window.Width = 720;
            shell.Shell.OpenGeneratorCommand.Execute(null);
            var generator = shell.Shell.GeneratorPopover!.Generator;
            shell.Settle();
            var preview = shell.Named<SelectableReveal>("GeneratedValue");
            Assert.True(preview.Focus(NavigationMethod.Tab));
            Assert.Null(preview.BreaksAfter);
            var full = FullLine(preview);

            generator.WordCount = 12;
            generator.AddNumber = true;
            generator.Separator = separator;
            generator.UseWords = true;
            shell.Settle();
            var value = preview.Rendered;
            var lines = Lines(shell, preview);
            Assert.Equal(value, string.Concat(lines));
            Assert.True(lines.Count > 1);
            AssertFilledWithWholeWords(lines, separator, full);

            // The one digit keeps its colour, and it is selected where it is drawn.
            var digit = value.AsSpan().IndexOfAnyInRange('0', '9');
            Press(shell, PhysicalKey.Home, RawInputModifiers.Control);

            for (var at = 0; at < digit; at++)
            {
                Press(shell, PhysicalKey.ArrowRight, RawInputModifiers.None);
            }

            Press(shell, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Assert.Equal((digit, 1), (preview.SelectionStart, preview.SelectionLength));
            var drawn = Painted(shell, preview, RevealedValue.DigitBrushProperty);
            var highlight = Painted(shell, preview, SelectableReveal.SelectionBrushProperty);
            Assert.True(highlight.Contains(drawn), $"The digit is drawn at {drawn} and the highlight at {highlight}.");
            Painted(shell, preview, RevealedValue.SymbolBrushProperty);

            Press(shell, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal(value.Length, preview.SelectionLength);
            Press(shell, PhysicalKey.C, RawInputModifiers.Control);
            Assert.True(shell.Clipboard.Content == value);
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    /// <summary>A line that stops short at a symbol looks like the password's end, so each runs to the row's end and only the last may be shorter.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task A_passwords_every_line_but_the_last_is_full_whatever_symbols_it_holds(int zoom) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            using var shell = new RenderedShell("keypaste-generator-full-");
            shell.Window.MinWidth = 720;
            shell.Window.Width = 720;
            shell.Shell.OpenGeneratorCommand.Execute(null);
            shell.Settle();
            var preview = shell.Named<SelectableReveal>("GeneratedValue");
            preview.Source = new FixedValue(_symbolsEarly);
            preview.BeginReveal();
            shell.Settle();
            Assert.True(preview.Focus(NavigationMethod.Tab));
            var full = FullLine(preview);

            var lines = Lines(shell, preview);

            Assert.True(lines.Count > 2);
            Assert.All(lines.SkipLast(1), line => Assert.Equal(full, line.Length));
            Assert.Equal(_symbolsEarly, string.Concat(lines));
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });

    /// <summary>A separator left to start the next line would read as part of the word after it, so a word stays on a line only where its separator fits too.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_word_stays_on_a_line_only_with_the_separator_after_it(bool fits) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-fit-");
        shell.Window.MinWidth = 720;
        shell.Window.Width = 720;
        shell.Shell.OpenGeneratorCommand.Execute(null);
        shell.Settle();
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        Assert.True(preview.Focus(NavigationMethod.Tab));
        var full = FullLine(preview);

        var first = new string('a', full - "word.".Length - 1) + ".";
        preview.BreaksAfter = '.';
        preview.Source = new FixedValue(first + (fits ? "word.last" : "words.last"));
        preview.BeginReveal();
        shell.Settle();
        var lines = Lines(shell, preview);
        Assert.Equal(fits ? [first + "word.", "last"] : [first, "words.last"], lines);
        AssertFilledWithWholeWords(lines, ".", full);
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
        Assert.Same(shell.Named<Button>("UseGenerated"), shell.Window.FocusManager!.GetFocusedElement());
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
    public Task Apply_takes_the_whole_password_while_a_range_is_selected() => HeadlessSession.On(() =>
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
        panel.Generator.Uppercase = panel.Generator.Lowercase = panel.Generator.Digits = panel.Generator.Symbols = false;
        shell.Settle();
        Assert.NotNull(panel.Generator.Error);
        Assert.False(panel.Value.HasValue);
        Assert.False(preview.IsRevealed);
        Assert.Empty(preview.Rendered);
        Assert.Equal(0, preview.SelectionLength);
        Assert.False(shell.Named<Button>("CopyGenerated").IsEffectivelyEnabled);
        Press(shell, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(1, shell.Clipboard.SetCount);
        panel.Generator.Uppercase = panel.Generator.Lowercase = panel.Generator.Digits = panel.Generator.Symbols = true;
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
        shell.Shell.GeneratorPopover!.OpenSettingsCommand.Execute(null);
        shell.Settle();
        var box = shell.Named<NumericUpDown>("LengthNumber").GetVisualDescendants().OfType<TextBox>().Single();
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
        using var layout = new LineStyle(preview.FontFamily, preview.RenderedFontSize, preview.LineHeight, preview.Foreground, preview.DigitBrush, preview.SymbolBrush, Fills: true)
            .Layout(preview.Rendered, preview.Bounds.Width, 0);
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

    private static void AssertFilledWithWholeWords(List<string> lines, string separator, int full)
    {
        for (var i = 0; i < lines.Count - 1; i++)
        {
            Assert.EndsWith(separator, lines[i], StringComparison.Ordinal);
            var ends = lines[i + 1].IndexOf(separator, StringComparison.Ordinal);
            var next = ends < 0 ? lines[i + 1].Length : ends + separator.Length;
            Assert.True(lines[i].Length + next > full, $"Line {i} had room for the next word.");
        }
    }

    // How many characters a line holds, from text with nowhere to break before it is full.
    private static int FullLine(SelectableReveal preview)
    {
        using var layout = new LineStyle(preview.FontFamily, preview.RenderedFontSize, preview.LineHeight, preview.Foreground, null, null)
            .Layout(new string('a', GeneratorViewModel.MaximumLength), preview.Bounds.Width, 0);
        return layout.TextLines[0].Length;
    }

    // Each line as the keyboard selects it, from its start to its end.
    private static List<string> Lines(RenderedShell shell, SelectableReveal preview)
    {
        List<string> found = [];
        Press(shell, PhysicalKey.Home, RawInputModifiers.Control);

        do
        {
            Press(shell, PhysicalKey.Home, RawInputModifiers.None);
            Press(shell, PhysicalKey.End, RawInputModifiers.Shift);
            found.Add(preview.Rendered.Substring(preview.SelectionStart, preview.SelectionLength));
            Press(shell, PhysicalKey.ArrowDown, RawInputModifiers.None);
        }
        while (found.Sum(line => line.Length) < preview.Rendered.Length && found.Count < preview.Rendered.Length);

        return found;
    }

    /// <summary>Where <paramref name="brush"/> paints in the window: the pixels that change once it paints nothing.</summary>
    private static Rect Painted(RenderedShell shell, SelectableReveal preview, StyledProperty<IBrush?> brush)
    {
        var painting = preview.GetValue(brush);
        var with = Pixels();
        preview.SetValue(brush, Brushes.Transparent);
        var without = Pixels();
        preview.SetValue(brush, painting);
        shell.Settle();

        Rect? painted = null;
        for (var y = 0; y < with.Length; y++)
        {
            for (var x = 0; x < with[y].Length / 4; x++)
            {
                if (!with[y].AsSpan(4 * x, 4).SequenceEqual(without[y].AsSpan(4 * x, 4)))
                {
                    var pixel = new Rect(x, y, 1, 1);
                    painted = painted?.Union(pixel) ?? pixel;
                }
            }
        }

        Assert.NotNull(painted);
        var scale = shell.Window.RenderScaling;
        return new Rect(painted.Value.TopLeft / scale, painted.Value.Size / scale);

        byte[][] Pixels()
        {
            shell.Settle();
            using var frame = shell.Window.CaptureRenderedFrame()!;
            return FramePixels.Read(frame, pixels =>
            {
                var rows = new byte[frame.PixelSize.Height][];
                for (var y = 0; y < rows.Length; y++)
                {
                    rows[y] = pixels.Row(y).ToArray();
                }

                return rows;
            });
        }
    }

    private sealed class FixedValue(string value) : IRevealSource
    {
        public int MaskedLength => value.Length;

        public string? Reveal() => value;

        public void Conceal()
        {
        }
    }

    private static void Press(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        shell.Settle();
    }
}
