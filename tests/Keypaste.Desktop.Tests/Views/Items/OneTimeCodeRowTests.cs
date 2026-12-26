using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// A one-time code's row, the item's own and a field's, is an ordinary field row: the code at the values' size, a ring
/// at the row's end beside Copy, no line under it, and a click on the row copies the code; its setup key never shows or reaches the
/// accessibility layer.
/// </summary>
[Trait("Level", "UI")]
public sealed class OneTimeCodeRowTests
{
    private const string _setup = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string _fieldSetup = "JBSWY3DPEHPK3PXP";

    private static void Seed(Vault vault)
    {
        var box = new EntryName(string.Empty, "box");
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", Password = "SENTINEL-CODE-ROW-PASSWORD-5e1a" });
        Assert.True(vault.SetTotp(box, _setup));
        vault.SetFields(box, [new FieldWrite("GitHub 2FA", _fieldSetup, Type: FieldType.OneTimeCode)]);
    }

    private static void SeedTwo(Vault vault)
    {
        Seed(vault);
        vault.AddEntry(new VaultEntry { Title = "other", Username = "dev" });
        Assert.True(vault.SetTotp(new EntryName(string.Empty, "other"), _fieldSetup));
    }

    private static FieldRow Row(RenderedShell shell, string label) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.IsEffectivelyVisible && row.Label == label);

    private static EntriesViewModel OpenBox(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        return entries;
    }

    [Fact]
    public Task Both_code_rows_are_ordinary_rows_with_a_ring_at_the_end_and_no_line_under() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-row-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();

        var username = Row(shell, Strings.Username).GetVisualDescendants().OfType<SelectableTextBlock>().First(text => text.IsEffectivelyVisible);

        foreach (var label in (string[])[Strings.TOTP, "GitHub 2FA"])
        {
            var row = Row(shell, label);
            var drawn = row.GetVisualDescendants().ToList();
            var code = drawn.OfType<TextBlock>().Single(text => text.Name == "CodeText");
            var ring = drawn.OfType<CodeRing>().Single();
            var copy = drawn.OfType<CopyableValue>().Single(value => value.IsEffectivelyVisible).CopyButton!;

            Assert.Matches("^[0-9]{3} [0-9]{3}$", code.Text);
            // At the values' size, in the monospace as the drawing sets a code: a value's mono size, never the old large code.
            Assert.Equal(code.FindResource("KpFontSizeMono"), code.FontSize);
            Assert.True(code.FontSize <= username.FontSize, $"{label}'s code is larger than a value");
            Assert.Equal((14d, 14d), (ring.Bounds.Width, ring.Bounds.Height));
            Assert.True(ring.TranslatePoint(default, row)!.Value.X > copy.TranslatePoint(default, row)!.Value.X, $"{label}'s ring is not after its Copy");
            Assert.InRange(ring.Sweep, 0, 360);

            // No line under it, and nothing but the field's own parts: no bar, no seconds in words.
            Assert.DoesNotContain(drawn.OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == Strings.AgentsGetOnlyTheCurrentCode);
            Assert.Empty(drawn.OfType<ProgressBar>());

            // The code is read as its words were, the ring by its time left; the setup key nowhere.
            Assert.Equal(code.Text, ControlAutomationPeer.CreatePeerForElement(code).GetName());
            Assert.Matches("^Next code in [0-9]+ s$", ControlAutomationPeer.CreatePeerForElement(ring).GetName());
            Assert.DoesNotContain(drawn.OfType<TextBlock>(), text => text.Text?.Contains(label == Strings.TOTP ? _setup : _fieldSetup, StringComparison.Ordinal) == true);
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task A_narrow_code_keeps_every_digit_beside_its_copy_button(bool keyboard, bool roomForCopy) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-width-", Seed);
        shell.Window.Width = 1400;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        var row = Row(shell, "GitHub 2FA");
        var code = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "CodeText");
        var value = code.FindAncestorOfType<CopyableValue>()!;
        var copy = value.CopyButton;
        var digits = Math.Ceiling(code.TextLayout.Width);
        var word = copy.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == Strings.Copy);
        var withWord = copy.Bounds.Width;
        Assert.True(word.IsEffectivelyVisible);
        value.Width = digits + 26 + (4 + 26) + (roomForCopy ? withWord : 26) + 2;
        shell.Settle();
        Assert.Equal(roomForCopy, word.IsEffectivelyVisible);
        if (keyboard)
        {
            Assert.True(row.Focus(NavigationMethod.Tab));
            shell.Settle();
            Assert.True(value.KeyHints);
        }
        else
        {
            shell.Hover(code);
        }

        if (!roomForCopy)
        {
            Assert.False(word.IsEffectivelyVisible);
            Assert.Equal(26, copy.Bounds.Width);
        }

        Assert.True(code.Bounds.Width >= digits, $"the digits need {digits} px but have {code.Bounds.Width} beside {copy.Bounds.Width} of actions");
        Assert.All(code.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
        Assert.DoesNotContain(value.GetVisualDescendants().OfType<Control>(), part => part.Classes.Contains("key-hint") && part.IsEffectivelyVisible);
        Assert.Null(shell.Clipboard.Content);
        if (keyboard)
        {
            Assert.True(row.IsFocused);
            shell.Window.FocusManager!.Focus(null);
            shell.Settle();
            Assert.Equal(roomForCopy, word.IsEffectivelyVisible);
        }

        value.Width = double.NaN;
        shell.Settle();
        Assert.True(word.IsEffectivelyVisible);
        Assert.Null(shell.Clipboard.Content);
    });

    [Fact]
    public Task A_refused_custom_code_explains_why_and_never_offers_the_setup_value() => HeadlessSession.On(() =>
    {
        const string invalid = "synthetic invalid! field setup";
        using var shell = new RenderedShell("keypaste-code-refusal-", vault =>
        {
            Seed(vault);
            Assert.True(vault.SetFields(new EntryName(string.Empty, "box"), [new FieldWrite("Other code", invalid, Type: FieldType.OneTimeCode)]));
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();

        Assert.NotNull(entries.Detail!.Totp);
        var row = Row(shell, "Other code");
        var field = Assert.IsType<EntryFieldRow>(row.DataContext);
        var drawn = row.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).ToList();
        var reason = Assert.Single(drawn.OfType<TextBlock>(), text => text.Text?.Contains("base32", StringComparison.Ordinal) == true);
        Assert.Contains("this field's one-time code", reason.Text, StringComparison.Ordinal);
        Assert.Contains("Other code", reason.Text, StringComparison.Ordinal);
        Assert.Equal(reason.Text, ControlAutomationPeer.CreatePeerForElement(reason).GetName());
        Assert.DoesNotContain(invalid, reason.Text, StringComparison.Ordinal);
        AutomationSurface.AssertNothingExposes(shell.Window, invalid);
        Assert.Null(field.Code);
        Assert.False(field.CopyValueCommand.CanExecute(null));
        Assert.Empty(drawn.OfType<CodeRing>());
        Assert.Empty(drawn.OfType<CopyableValue>());

        var copies = shell.Clipboard.SetCount;
        shell.Tap(reason);
        shell.Settle();
        Assert.Equal(copies, shell.Clipboard.SetCount);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task Return_copies_only_the_displayed_code_and_a_second_Return_opens_the_item_edit(bool custom, bool hold) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-keyboard-", Seed);
        var entries = OpenBox(shell);

        var row = Row(shell, custom ? "GitHub 2FA" : Strings.TOTP);
        var field = Assert.IsAssignableFrom<ItemField>(row.DataContext);
        Assert.Equal(FieldType.OneTimeCode, field.Type);
        Assert.Null(field.RevealSource);
        Assert.Same(field.Code!.CopyCommand, RowClick.GetCommand(row));
        Assert.True(row.Focus(NavigationMethod.Tab));
        if (hold)
        {
            // Auto-repeat sends another key-down before the first release.
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Settle();
            AssertCodeCopied(shell, field, 1);
        }

        WindowInput.Enter(shell.Window);
        shell.Settle();
        AssertCodeCopied(shell, field, 1);

        if (hold)
        {
            // The second press moves focus to an editor. Its repeats must not also confirm the edit.
            shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            shell.Settle();
            Assert.True(entries.Detail!.IsEditing);
        }

        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(entries.Detail!.IsEditing);
        Assert.Equal(1, shell.Clipboard.SetCount);
        Assert.Empty(row.GetVisualDescendants().OfType<SecretEditor>());
        Assert.False(DrawsSetup(shell, _setup));
        AutomationSurface.AssertNothingExposes(shell.Window, _setup);
        AutomationSurface.AssertNothingExposes(shell.Window, _fieldSetup);
    });

    /// <summary>A click on the empty part of the row, or on the lit end past it, copies the code; a press that moves away is a drag, even one that comes back.</summary>
    [Theory]
    [InlineData(0.31, 0, false, 1)]
    [InlineData(0.31, 3, false, 1)]
    [InlineData(-0.01, 0, false, 1)]
    [InlineData(1.01, 0, false, 1)]
    [InlineData(0.31, 12, false, 0)]
    [InlineData(0.31, 12, true, 0)]
    public Task A_click_on_the_rows_empty_part_copies_and_a_drag_does_not(double share, double moved, bool back, int copies) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-drag-", Seed);
        OpenBox(shell);
        shell.Frame();
        var row = Row(shell, Strings.TOTP);
        var pressed = row.TranslatePoint(new Point(row.Bounds.Width * share, row.Bounds.Height / 2), shell.Window)!.Value;
        var away = pressed + new Point(moved, 0);

        shell.Window.MouseMove(pressed);
        shell.Window.MouseDown(pressed, MouseButton.Left);
        shell.Window.MouseMove(away);
        if (back)
        {
            shell.Window.MouseMove(pressed);
        }

        shell.Window.MouseUp(back ? pressed : away, MouseButton.Left);
        shell.Settle();

        Assert.Equal(copies, shell.Clipboard.SetCount);
    });

    private static (EntriesViewModel Entries, FieldRow Row) CopyItemCode(RenderedShell shell, bool hold)
    {
        var entries = OpenBox(shell);
        var row = Row(shell, Strings.TOTP);
        Assert.True(row.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        if (!hold)
        {
            shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        }

        shell.Settle();
        AssertCodeCopied(shell, entries.Detail!.CodeField, 1);
        return (entries, row);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_first_Return_on_a_reused_code_row_copies_the_new_items_code(bool heldAcrossItems) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-reused-", SeedTwo);
        var (entries, row) = CopyItemCode(shell, heldAcrossItems);

        entries.Selected = entries.Rows.Single(row => row.Title == "other");
        shell.Settle();
        Assert.Same(row, Row(shell, Strings.TOTP));
        Assert.True(row.IsFocused);
        Assert.Same(entries.Detail!.CodeField, row.DataContext);
        if (heldAcrossItems)
        {
            WindowInput.Enter(shell.Window);
            Assert.False(entries.Detail.IsEditing);
            Assert.Equal(1, shell.Clipboard.SetCount);
        }

        WindowInput.Enter(shell.Window);
        shell.Settle();
        AssertCodeCopied(shell, entries.Detail.CodeField, 2);

        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(entries.Detail.IsEditing);
        Assert.Equal(2, shell.Clipboard.SetCount);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_focus_change_or_another_key_breaks_the_two_Returns_on_the_code_row(bool moveFocus) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-interrupted-", Seed);
        var (entries, row) = CopyItemCode(shell, hold: false);

        if (moveFocus)
        {
            Assert.True(Row(shell, Strings.Username).Focus(NavigationMethod.Tab));
            Assert.True(row.Focus(NavigationMethod.Tab));
        }
        else
        {
            shell.Window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.None);
        }

        Assert.True(row.IsFocused);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        AssertCodeCopied(shell, entries.Detail!.CodeField, 2);
    });

    [Fact]
    public Task A_held_Return_cannot_copy_another_code_when_focus_moves() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-focus-", Seed);
        var (entries, _) = CopyItemCode(shell, hold: true);

        var next = Row(shell, "GitHub 2FA");
        Assert.True(next.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        AssertCodeCopied(shell, entries.Detail!.CodeField, 1);
        WindowInput.Enter(shell.Window);
        AssertCodeCopied(shell, Assert.IsType<EntryFieldRow>(next.DataContext), 2);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Returning_to_the_window_does_not_complete_a_previous_edit_shortcut(bool held) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-window-", Seed);
        var (entries, row) = CopyItemCode(shell, held);
        WindowInput.Deactivate(shell.Window);
        shell.Window.Activate();
        Assert.True(row.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        AssertCodeCopied(shell, entries.Detail!.CodeField, 2);
    });

    [Fact]
    public Task Releasing_Return_in_a_menu_does_not_trap_the_next_press_in_the_item() => HeadlessSession.On(() =>
    {
        using var motion = new DrivenMenuMotion(reduced: true);
        using var shell = new RenderedShell("keypaste-code-menu-", Seed);
        var (entries, row) = CopyItemCode(shell, hold: true);
        var (menu, popup) = shell.OpenMenu("EntryMenu");
        Assert.True(Menus.Rows(menu).First(item => item.IsEffectivelyVisible && item.IsEffectivelyEnabled).Focus(NavigationMethod.Tab));
        popup.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        menu.Hide();
        shell.Settle();
        Assert.False(menu.IsOpen);

        Assert.True(row.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        AssertCodeCopied(shell, entries.Detail!.CodeField, 2);
    });

    [Fact]
    public Task A_lock_detaches_the_pressed_row_and_the_unlock_screen_gets_its_own_Return() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-lock-", Seed);
        var (_, row) = CopyItemCode(shell, hold: true);
        shell.PressLock();
        Assert.False(row.IsAttachedToVisualTree());
        Assert.True(shell.Clipboard.Content is null);

        var button = shell.Named<Button>("OpenAnotherVault");
        var clicked = false;
        button.Click += (_, _) => clicked = true;
        Assert.True(button.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        Assert.True(clicked);
    });

    private static void AssertCodeCopied(RenderedShell shell, ItemField field, int copies)
    {
        Assert.False(field.Owner.IsEditing);
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount >= copies; }, TimeSpan.FromSeconds(5), "Return did not copy a code");
        Assert.Equal(copies, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.Content == field.Code!.Code.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.False(DrawsSetup(shell, _setup));
        Assert.False(DrawsSetup(shell, _fieldSetup));
        AutomationSurface.AssertNothingExposes(shell.Window, _setup);
        AutomationSurface.AssertNothingExposes(shell.Window, _fieldSetup);
    }

    // A separate editor can show a named field during whole-item Edit. Check the whole window before that second press.
    private static bool DrawsSetup(RenderedShell shell, string setup) => shell.Window.GetVisualDescendants().OfType<SecretEditor>().Any(editor =>
        editor.IsEffectivelyVisible && editor.ShowsValue && string.Equals(editor.Sink?.RevealEntered()?.Reveal(), setup, StringComparison.Ordinal));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task A_press_and_release_on_different_codes_never_copies(bool switchItem, bool onButton) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-press-", SeedTwo);
        var entries = OpenBox(shell);

        var before = Row(shell, Strings.TOTP);
        shell.Hover(before);
        shell.Press(Target(before));
        if (switchItem)
        {
            entries.Selected = entries.Rows.Single(row => row.Title == "other");
            shell.Settle();
        }

        var after = Row(shell, switchItem ? Strings.TOTP : "GitHub 2FA");
        if (switchItem)
        {
            Assert.Same(before, after);
            Assert.Same(entries.Detail!.CodeField, after.DataContext);
        }

        Assert.Equal(0, shell.Clipboard.SetCount);
        shell.Release(Target(after));
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.False(entries.Detail!.IsEditing);

        shell.Hover(after);
        shell.Tap(Target(after));
        AssertCodeCopied(shell, Assert.IsAssignableFrom<ItemField>(after.DataContext), 1);

        Control Target(FieldRow row) => onButton
            ? row.GetVisualDescendants().OfType<CopyableValue>().Single().CopyButton
            : row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label" && text.IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Search_confirms_a_code_copy_only_on_the_same_item(bool sameItem) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-code-search-", SeedTwo);
        var entries = OpenBox(shell);
        var value = Row(shell, Strings.TOTP).GetVisualDescendants().OfType<CopyableValue>().Single();
        var search = (ISearchBarHost)shell.Shell;
        var title = sameItem ? "box" : "other";
        var target = search.Find(title, SearchScope.ThisVault).Single(row => row.Title == title);
        Assert.True(await search.CopyAsync(target, SearchCopy.OneTimeCode).ConfigureAwait(true));
        shell.Settle();

        // The other item uses the named code's setup.
        var expected = sameItem ? entries.Detail!.CodeField.Code : entries.Detail!.Fields.Single(field => field.Name == "GitHub 2FA").Code;
        Assert.True(shell.Clipboard.Content == expected!.Code.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Equal(sameItem, value.ShowsCheck);
        AutomationSurface.AssertNothingExposes(shell.Window, _setup);
        AutomationSurface.AssertNothingExposes(shell.Window, _fieldSetup);
    });

    [Fact]
    public Task A_click_on_the_row_copies_the_code_and_Copy_reads_Copied() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-code-click-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();

        foreach (var label in (string[])[Strings.TOTP, "GitHub 2FA"])
        {
            var row = Row(shell, label);
            var code = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "CodeText");
            var value = row.GetVisualDescendants().OfType<CopyableValue>().Single(cell => cell.IsEffectivelyVisible);
            var before = shell.Clipboard.SetCount;

            shell.Tap(code);
            Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > before; }, TimeSpan.FromSeconds(10), $"a click on {label}'s row copied nothing");

            Assert.Equal(code.Text!.Replace(" ", string.Empty, StringComparison.Ordinal), shell.Clipboard.Content);
            Assert.True(shell.Clipboard.ContentWasSetAsASecret);
            Assert.True(shell.Shell.Clipboard.IsCounting, "the copied code is not counting down");
            Eventually.Holds(() => { RenderedShell.Drain(); return value.Classes.Contains(":copied"); }, TimeSpan.FromSeconds(5), $"{label}'s Copy never read Copied");
            Assert.Contains(value.CopyButton!.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == Strings.Copied);
        }

        // A click on another row selects, as ever, and copies nothing.
        var sets = shell.Clipboard.SetCount;
        shell.Tap(Row(shell, Strings.Username).GetVisualDescendants().OfType<SelectableTextBlock>().First(text => text.IsEffectivelyVisible));
        RenderedShell.Drain();
        Assert.Equal(sets, shell.Clipboard.SetCount);
    });
}
