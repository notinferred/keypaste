using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// A secret in Edit, on the secret path (docs/development.md): its value is drawn while the person edits it and reaches no accessibility layer, no
/// undo stack and no text control; it masks whenever the window is not in front or a menu opens, the edit left open; and a lock zeroes and
/// drops it, naming the item after the unlock (THREATS T-22, T-25).
/// </summary>
[Trait("Level", "UI")]
public sealed class SecretEditorTests
{
    private const string _typed = "TYPED-7c1e";

    [Fact]
    public Task The_editors_automation_peer_exposes_no_value_while_the_value_is_drawn() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-peer-");
        var (_, editor) = EditPassword(shell);
        WindowInput.Type(shell.Window, _typed);

        Assert.True(editor.ShowsValue, "the value being edited is not drawn");
        var peer = ControlAutomationPeer.CreatePeerForElement(editor);
        Assert.Null(peer.GetProvider<IValueProvider>());
        Assert.Equal(Resources.Strings.Password, peer.GetName());

        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.Current);
        AutomationSurface.AssertNothingExposes(shell.Window, _typed);
    });

    /// <summary>The value is drawn in the frame while edited, as typed, and nothing else on screen draws it.</summary>
    [Fact]
    public Task The_value_is_drawn_in_the_frame_while_edited() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-frame-");
        shell.Window.Width = 1400;
        var (_, editor) = EditPassword(shell);
        var style = new TextStyle(new Typeface(editor.FontFamily), editor.FontSize);

        WindowInput.Backspace(shell.Window, RenderedShell.Current.Length);
        WindowInput.Type(shell.Window, "plainletters");
        var frame = shell.Frame();
        Assert.True(frame.Shows("plainletters", style, frame.Of(editor, shell.Window)), "the value being edited is not drawn in its cell");

        WindowInput.Deactivate(shell.Window);
        var masked = shell.Frame();
        Assert.False(masked.Shows("plainletters", style, masked.Everywhere), "the value stayed drawn once the window lost the front");
    });

    /// <summary>No undo history keeps an earlier value: ⌘Z (Ctrl+Z) changes nothing, and no text control in the window ever holds the value.</summary>
    [Fact]
    public Task No_undo_history_is_kept_for_a_secret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-undo-");
        var (detail, _) = EditPassword(shell);
        WindowInput.Type(shell.Window, _typed);

        Command(shell, PhysicalKey.Z);
        Command(shell, PhysicalKey.Y);

        Assert.Equal(RenderedShell.Current + _typed, detail.NewPassword.Compose());
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBox>(), box => (box.Text ?? string.Empty).Contains(_typed, StringComparison.Ordinal)
            || (box.Text ?? string.Empty).Contains(RenderedShell.Current, StringComparison.Ordinal));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBox>(), box => box.IsFocused);
    });

    /// <summary>A selection may change a masked password, but neither its menu nor a shortcut may copy it.</summary>
    [Fact]
    public Task Selecting_a_masked_password_enables_neither_Cut_nor_Copy() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-copy-");
        var (detail, editor) = EditPassword(shell);
        var clipboardBefore = shell.Clipboard.Content;
        detail.EditSecrets.MaskFor(EditMasks.Timer);

        var items = ((PointerMenu)editor.ContextFlyout!).Items.OfType<MenuItem>().ToList();
        Assert.False(items.Single(item => (string?)item.Header == Resources.Strings.Cut).IsEnabled);
        Assert.False(items.Single(item => (string?)item.Header == Resources.Strings.Copy).IsEnabled);

        Command(shell, PhysicalKey.A);
        Assert.Equal(RenderedShell.Current.Length, editor.SelectionLength);
        Assert.False(editor.ShowsValue);
        Command(shell, PhysicalKey.C);
        Command(shell, PhysicalKey.X);
        shell.Window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        RenderedShell.Drain();

        Assert.Equal(clipboardBefore, shell.Clipboard.Content);
        Assert.False(editor.ShowsValue);
        Assert.Equal(RenderedShell.Current.Length - 1, editor.SelectionLength);
        Assert.Equal(RenderedShell.Current, detail.NewPassword.Compose());
        Assert.Equal(RenderedShell.Current.Length - 1, editor.Caret);
    });

    /// <summary>The window losing the front masks the value with one dot per character and leaves the edit open; back in front it shows again.</summary>
    [Fact]
    public Task Focus_loss_masks_the_value_and_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-blur-");
        var (detail, editor) = EditPassword(shell);
        WindowInput.Type(shell.Window, "!");

        WindowInput.Deactivate(shell.Window);

        Assert.False(editor.ShowsValue);
        Assert.Equal(new string('•', RenderedShell.Current.Length + 1), editor.Drawn);
        Assert.True(detail.IsEditing, "losing the front ended the edit");
        Assert.Equal(RenderedShell.Current + "!", detail.NewPassword.Compose());

        shell.Window.Activate();
        RenderedShell.Drain();
        Assert.True(editor.ShowsValue, "the value did not show again once the window was back in front");
    });

    /// <summary>A card arriving while a secret is edited takes the front, so the value masks and the edit waits for the person to come back.</summary>
    [Fact]
    public Task An_agent_card_arriving_mid_edit_masks_the_value_and_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-card-");
        var (detail, editor) = EditPassword(shell);
        WindowInput.Type(shell.Window, _typed);

        var card = new Window { Width = 360, Height = 240, Title = "card" };
        card.Show();
        card.Activate();
        WindowInput.Deactivate(shell.Window);

        Assert.False(editor.ShowsValue, "the value stayed drawn behind the card");
        Assert.True(detail.IsEditing);
        AutomationSurface.AssertNothingExposes(card, _typed);

        card.Close();
        shell.Window.Activate();
        RenderedShell.Drain();
        Assert.True(detail.IsEditing, "closing the card ended the edit");
        Assert.True(editor.IsFocused, "the editor lost the keyboard to the card");
        Assert.True(editor.ShowsValue);
        WindowInput.Enter(shell.Window);
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(RenderedShell.Current + _typed, file.Find(new EntryName(string.Empty, "github"))!.Password);
    });

    /// <summary>An editor that takes no typing, as the lock's password while an unlock runs, gives up the keyboard, so it draws no caret and only its dots, never the value.</summary>
    [Fact]
    public Task A_disabled_editor_draws_no_caret_and_only_its_dots() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-disabled-");
        var (_, editor) = EditPassword(shell);
        Assert.True(editor.ShowsValue, "the value being edited is not drawn");

        editor.IsEnabled = false;
        RenderedShell.Drain();

        Assert.False(editor.IsKeyboardFocusWithin, "a disabled editor kept the keyboard");
        Assert.False(editor.HasCaret, "a disabled editor drew its caret");
        Assert.False(editor.ShowsValue, "a disabled editor drew the value");
        // No other control took the keyboard, so its value is still the one being typed: a dot per character.
        Assert.Equal(new string('•', RenderedShell.Current.Length), editor.Drawn);
    });

    /// <summary>A menu opening over the pane masks the value; the edit stays open.</summary>
    [Fact]
    public Task A_menu_opening_masks_the_value_and_keeps_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-menu-");
        var (detail, editor) = EditPassword(shell);

        RevealedValue.HideShown();
        RenderedShell.Drain();

        Assert.False(editor.ShowsValue);
        Assert.True(detail.IsEditing);
    });

    /// <summary>A lock mid-edit zeroes the buffer and drops the edit unsaved; the notice after the unlock names the item, never a value.</summary>
    [Fact]
    public Task A_lock_mid_edit_zeroes_and_drops_the_buffer_and_names_the_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-lock-");
        var (detail, editor) = EditPassword(shell);
        var buffer = detail.NewPassword;
        var source = buffer.RevealEntered();
        Assert.NotNull(source);
        Assert.Equal(RenderedShell.Current, source.Reveal());
        WindowInput.Type(shell.Window, _typed);
        Assert.Same(source, buffer.RevealEntered());
        Assert.Equal(RenderedShell.Current + _typed, source.Reveal());
        Command(shell, PhysicalKey.A);
        Assert.Equal(buffer.Length, editor.SelectionLength);
        var path = shell.Session.VaultPath!;

        shell.PressLock();

        Assert.True(buffer.IsZeroed, "the lock left the edited characters in memory");
        Assert.False(editor.CanCopy);
        Assert.False(editor.HasCaret);
        Assert.Equal(0, editor.SelectionLength);
        editor.Copy();
        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.Null(source.Reveal());
        // The notice after the unlock names the item, never what was typed.
        Assert.Equal("github", shell.EditDroppedByLock?.Item);
        Assert.DoesNotContain(_typed, Resources.UseText.ChangesNotSavedAtLock(shell.EditDroppedByLock!.Item!), StringComparison.Ordinal);

        using var file = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(RenderedShell.Current, file.Find(new EntryName(string.Empty, "github"))!.Password);
    });

    /// <summary>A stored value shows a fixed 12 dots at rest; one being typed, once masked, one dot per character.</summary>
    [Fact]
    public Task A_stored_value_shows_12_dots_and_a_typed_one_a_dot_per_character() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-editor-dots-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        Assert.Equal(new string('•', 12), shell.Named<RevealedValue>("CurrentPassword").Rendered);

        var (_, editor) = EditPassword(shell, open: false);
        WindowInput.Backspace(shell.Window, RenderedShell.Current.Length);
        WindowInput.Type(shell.Window, "abc");
        WindowInput.Deactivate(shell.Window);

        Assert.Equal("•••", editor.Drawn);
    });

    [Fact]
    public Task The_stored_mask_stays_in_place_for_a_value_wider_than_the_editor() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (detail, editor) = EditPassword(shell);
        Assert.True(shell.Named<Control>("DraftUrl").Focus());
        detail.EditSecrets.MaskFor(EditMasks.Timer);

        var style = TextStyle.Of(editor);
        var mask = new string('•', 12);
        var first = shell.Frame();
        Assert.True(first.Shows(mask, style, first.Of(editor, shell.Window)));

        detail.NewPassword.Replace(new string('a', 360));
        var second = shell.Frame();
        Assert.Equal(mask, editor.Drawn);
        Assert.True(second.Shows(mask, style, second.Of(editor, shell.Window)));
    });

    [Fact]
    public Task Masked_notes_take_one_line_even_when_disabled() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (detail, _) = EditPassword(shell);
        var notes = NotesEditor(shell, detail);
        notes.SetCurrentValue(SecretEditor.ReadsAtRestProperty, false);
        detail.NewNotes.Replace("one");
        shell.Settle();
        var single = notes.DesiredSize;

        detail.NewNotes.Replace("one\ntwo\nthree\nfour");
        shell.Settle();
        Assert.True(notes.DesiredSize.Height > single.Height);
        detail.EditSecrets.MaskFor(EditMasks.Timer);
        shell.Settle();
        Assert.False(notes.ShowsValue);
        Assert.Equal(single, notes.DesiredSize);

        detail.EditSecrets.Touched();
        shell.Settle();
        Assert.True(notes.DesiredSize.Height > single.Height);
        notes.IsEnabled = false;
        shell.Settle();
        Assert.False(notes.ShowsValue);
        Assert.Equal(single, notes.DesiredSize);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Clicking_the_end_of_a_scrolled_value_keeps_the_caret_at_the_end(bool multiline) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (detail, password) = EditPassword(shell);
        var editor = multiline ? NotesEditor(shell, detail) : password;
        var value = multiline ? string.Join('\n', Enumerable.Repeat("line", 60)) : new string('a', 360);
        var buffer = multiline ? detail.NewNotes : detail.NewPassword;
        buffer.Replace(value);
        shell.Settle();
        WindowInput.Reveal(shell.Window, editor);
        Assert.True(editor.Focus());
        shell.Settle();

        // Lines too many to show at once are entered at their start, so the keyboard's arrival scrolls nothing.
        Assert.Equal(0, editor.Caret);
        editor.Select(value.Length, value.Length);
        shell.Settle();

        var end = editor.TranslatePoint(new Point(editor.Bounds.Width - 3, editor.Bounds.Height - 5), shell.Window)!.Value;
        shell.Window.MouseDown(end, MouseButton.Left);
        shell.Window.MouseUp(end, MouseButton.Left);
        RenderedShell.Drain();

        Assert.True(editor.IsFocused);
        Assert.Equal(value.Length, editor.Caret);
        WindowInput.Type(shell.Window, "z");
        Assert.True(buffer.Holds(value + "z"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Arrows_and_deletion_preserve_whole_characters_through_save(bool notes) => HeadlessSession.On(() =>
    {
        const string first = "A\U0001F600";
        const string accented = "e\u0301";
        const string joined = "\U0001F469\u200D\U0001F4BB";
        using var shell = new RenderedShell();
        var (detail, password) = EditPassword(shell);
        var editor = notes ? NotesEditor(shell, detail) : password;
        var buffer = notes ? detail.NewNotes : detail.NewPassword;
        buffer.Replace(first + accented + joined);
        shell.Settle();
        Assert.True(editor.Focus());

        WindowInput.Backspace(shell.Window, 1);
        Assert.True(buffer.Holds(first + accented));
        Press(shell, PhysicalKey.ArrowLeft);
        Assert.Equal(first.Length, editor.Caret);
        Press(shell, PhysicalKey.ArrowLeft);
        Assert.Equal(1, editor.Caret);
        Press(shell, PhysicalKey.ArrowRight);
        Assert.Equal(first.Length, editor.Caret);
        Press(shell, PhysicalKey.Delete);
        Assert.True(buffer.Holds(first));
        WindowInput.Backspace(shell.Window, 1);
        Assert.True(buffer.Holds("A"));

        shell.Window.KeyTextInput(joined);
        RenderedShell.Drain();
        Assert.True(buffer.Holds("A" + joined));
        detail.SaveCommand.Press();
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var saved = file.Find(new EntryName(string.Empty, "github"))!;
        Assert.Equal("A" + joined, notes ? saved.Notes : saved.Password);
    });

    [Fact]
    public Task The_notes_caret_keeps_its_column_and_moves_to_either_end_of_a_line() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var (detail, _) = EditPassword(shell);
        var notes = NotesEditor(shell, detail);
        detail.NewNotes.Replace("aaaa\nb\naaaa");
        shell.Settle();
        Assert.True(notes.Focus());
        Assert.Equal(11, notes.Caret);

        Press(shell, PhysicalKey.ArrowUp);
        Assert.Equal(6, notes.Caret);
        Press(shell, PhysicalKey.ArrowUp);
        Assert.Equal(4, notes.Caret);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal(6, notes.Caret);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal(11, notes.Caret);
        Press(shell, PhysicalKey.Home);
        Assert.Equal(7, notes.Caret);
        Press(shell, PhysicalKey.ArrowUp);
        Assert.Equal(5, notes.Caret);
        Press(shell, PhysicalKey.End);
        Assert.Equal(6, notes.Caret);
        Command(shell, PhysicalKey.Home);
        Assert.Equal(0, notes.Caret);
        Command(shell, PhysicalKey.End);
        Assert.Equal(11, notes.Caret);
    });

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    // The item's note is empty, so its row shows once Add a note asked for it; the keyboard goes back to where it was.
    private static SecretEditor NotesEditor(RenderedShell shell, EntryDetailViewModel detail)
    {
        var held = Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());
        detail.AddNoteCommand.Press();
        shell.Settle();
        held.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        return shell.Named<SecretEditor>("DraftNotes");
    }

    private static (EntryDetailViewModel Detail, SecretEditor Editor) EditPassword(RenderedShell shell, bool open = true)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        if (open)
        {
            entries.Selected = entries.Rows.Single(row => row.Title == "github");
            RenderedShell.Drain();
        }

        // Edit opened from the password's row, as ⌘E there opens it, leaves the keyboard on the password.
        var row = shell.Named<FieldRow>("PasswordRow");
        row.Focus(NavigationMethod.Tab);
        Assert.True(RowKeys.Begin(row));
        shell.Settle();
        var editor = shell.Named<SecretEditor>("ReplacementPassword");
        Assert.True(entries.Detail!.IsEditing, "⌘E on the password did not open Edit");
        Assert.True(editor.IsFocused, "the password's editor did not take the keyboard");
        return (entries.Detail, editor);
    }

    private static void Command(RenderedShell shell, PhysicalKey key)
    {
        var command = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        shell.Window.KeyPressQwerty(key, command);
        shell.Window.KeyReleaseQwerty(key, command);
        RenderedShell.Drain();
    }
}
