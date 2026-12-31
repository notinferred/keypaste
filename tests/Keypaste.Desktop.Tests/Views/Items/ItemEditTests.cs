using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Edit, as a person drives it in the real shell, on the secret path (docs/development.md): a click selects and never edits; the header's Edit, ⌘E or
/// Return opens every field at once with every secret shown; Save writes once, Cancel and Esc write nothing; and the secrets mask on focus loss,
/// a menu, minimizing or hiding, and Hide a revealed value after, the edit left open (THREATS T-25).
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemEditTests
{
    private static readonly EntryName _github = new(string.Empty, "github");

    [Fact]
    public Task Edit_opens_every_field_and_shows_every_secret_and_Save_writes_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-all-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);
        var backups = Backups(shell);

        PressButton(shell, "EditItem");
        shell.Settle();

        var detail = entries.Detail!;
        Assert.True(detail.IsEditing);
        detail.AddNoteCommand.Press();
        shell.Settle();
        foreach (var input in new[] { "DraftTitle", "DraftUsername", "ReplacementPassword", "DraftUrl", "DraftNotes" })
        {
            Assert.True(shell.Named<Control>(input).IsEffectivelyVisible, $"{input} is not open in Edit");
        }

        // Every secret is drawn in the clear, the one without the keyboard too, and none reaches the accessibility layer.
        var password = shell.Named<SecretEditor>("ReplacementPassword");
        var token = SecretEditorOf(shell, "API_TOKEN");
        Assert.True(password.ShowsValue, "the password is not shown in Edit");
        Assert.True(token.ShowsValue, "a secret field is not shown in Edit");
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.Current);
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.FieldValue);

        // Cancel and Save take the header's place, as in New item.
        Assert.True(shell.Named<Button>("CancelEdit").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("SaveEdit").IsEffectivelyVisible);
        Assert.False(shell.Named<Button>("EditItem").IsEffectivelyVisible);
        Assert.False(shell.Named<Button>("ShareItem").IsEffectivelyVisible);

        detail.DraftUsername = "maya";
        detail.DraftUrl = "https://github.com/maya";
        detail.NewPassword.Type('!');
        detail.EditorOf("API_TOKEN").Value.Type('?');
        PressButton(shell, "SaveEdit");
        shell.Settle();

        Assert.False(detail.IsEditing, entries.Error);
        Assert.True(detail.NewPassword.IsZeroed, "Save left the password's characters in the buffer");
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var saved = file.Find(_github)!;
        Assert.Equal("maya", saved.Username);
        Assert.Equal("https://github.com/maya", saved.Url);
        Assert.Equal(RenderedShell.Current + "!", saved.Password);
        Assert.Equal(RenderedShell.FieldValue + "?", file.ReadField(_github, "API_TOKEN"));
        Assert.Equal(RenderedShell.PlainFieldValue, file.ReadField(_github, "Region"));
        Assert.Equal(revisions + 1, file.ReadHistory(_github)!.Count);
        Assert.InRange(Backups(shell) - backups, 0, 1);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Add_tag_takes_the_keyboard_whether_the_menu_closes_before_or_after_Edit_opens(bool beforeClose) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tag-menu-focus-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);
        var button = shell.Named<Button>("EntryMenu");
        var (menu, _) = shell.OpenMenu("EntryMenu");
        var item = Menus.Item(menu, "AddTagFromPane");
        Assert.True(item.Focus());
        Assert.True(item.IsFocused);
        Assert.True(menu.IsOpen);
        if (beforeClose)
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(entries.Detail!.IsEditing);
            menu.Hide();
        }
        else
        {
            var command = item.Command!;
            var parameter = item.CommandParameter;
            menu.Hide();
            Assert.True(button.Focus());
            Assert.True(button.IsFocused);
            Assert.False(entries.Detail!.IsEditing);
            command.Execute(parameter);
        }

        // The old menu button has left the header before layout can give the keyboard to the tag box.
        Assert.True(entries.Detail.IsEditing);
        Assert.False(button.IsEffectivelyVisible);
        Assert.False(button.Focus());
        Assert.True(shell.Window.IsActive);
        shell.Settle();

        Assert.False(menu.IsOpen);
        Assert.True(entries.Detail.IsEditing);
        Assert.True(shell.Named<AutoCompleteBox>("EditTag").IsKeyboardFocusWithin);
        var input = Assert.IsType<TextBox>(shell.Window.FocusManager!.GetFocusedElement());
        var peer = ControlAutomationPeer.CreatePeerForElement(input);
        Assert.Equal(Strings.AddTag, peer.GetName());

        WindowInput.Type(shell.Window, "work");
        Assert.Equal(Strings.AddTag, peer.GetName());
        WindowInput.Enter(shell.Window);
        if (beforeClose)
        {
            shell.Window.FocusManager!.Focus(null);
            Assert.Null(shell.Window.FocusManager.GetFocusedElement());
        }

        Assert.True(shell.Named<Button>("SaveEdit").Focus(NavigationMethod.Tab));
        shell.Settle();
        Assert.True(entries.Detail.IsEditing);
        Assert.Equal(revisions, Revisions(shell, _github));
        PressButton(shell, "SaveEdit");
        shell.Settle();

        Assert.False(entries.Detail.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains("work", file.Tags(_github)!);
    });

    /// <summary>A click selects, as text does everywhere, and never edits; a masked value is never selectable text, so a click on it selects nothing.</summary>
    [Fact]
    public Task A_click_selects_and_never_edits() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-click-", vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "A note" }));
        var entries = OpenGithub(shell);

        shell.Tap(shell.Named<SelectableValueText>("UsernameText"));
        shell.Tap(shell.Named<RevealedValue>("CurrentPassword"));
        shell.Tap(shell.Named<Control>("NotesRow"));
        shell.Tap(shell.Named<TextBlock>("EntryTitle"));

        Assert.False(entries.Detail!.IsEditing, "a click started an edit");
        Assert.False(shell.Named<RevealedValue>("CurrentPassword").IsRevealed, "a click on a masked value showed it");

        // A double-click selects a word of a plain value; on a masked one a double- or triple-click does nothing.
        var username = shell.Named<SelectableValueText>("UsernameText");
        WindowInput.Tap(shell.Window, username);
        WindowInput.Tap(shell.Window, username);
        Assert.False(string.IsNullOrEmpty(username.SelectedText), "a double-click selected no word of a plain value");
        var password = shell.Named<RevealedValue>("CurrentPassword");
        WindowInput.Tap(shell.Window, password);
        WindowInput.Tap(shell.Window, password);
        WindowInput.Tap(shell.Window, password);
        RenderedShell.Drain();
        Assert.False(password.IsRevealed, "a triple-click on a masked value showed it");
        Assert.False(entries.Detail!.IsEditing, "a triple-click on a masked value started an edit");
        Assert.Null(shell.Clipboard.Content);
        Assert.IsNotType<SelectableTextBlock>(shell.Named<RevealedValue>("CurrentPassword"), exactMatch: false);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<SelectableTextBlock>(), text => (text.Text ?? string.Empty).Contains(RenderedShell.Current, StringComparison.Ordinal));
    });

    [Fact]
    public Task Cancel_and_Esc_restore_every_field_and_write_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-esc-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);
        var detail = entries.Detail!;

        foreach (var close in new Action[] { () => PressButton(shell, "CancelEdit"), () => WindowInput.Escape(shell.Window) })
        {
            detail.EditCommand.Press();
            shell.Settle();
            var token = detail.EditorOf("API_TOKEN").Value;
            WindowInput.Type(shell.Window, "-typed");
            detail.DraftUrl = "https://elsewhere.example";
            token.Type('x');
            close();
            shell.Settle();

            Assert.False(detail.IsEditing, "the edit stayed open");
            Assert.True(detail.NewPassword.IsZeroed, "the cancelled edit left the password's characters in the buffer");
            Assert.True(token.IsZeroed, "the cancelled edit left a field's characters in its buffer");
            Assert.True(shell.Named<RevealedValue>("CurrentPassword").IsEffectivelyVisible);
        }

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(RenderedShell.Current, file.Find(_github)!.Password);
        Assert.Equal("https://github.com/login", file.Find(_github)!.Url);
        Assert.Equal(revisions, file.ReadHistory(_github)!.Count);
    });

    /// <summary>
    /// Each way the window stops being in front, and any menu opening in it, masks every secret of the open edit: the value being typed one dot
    /// per character, the others 12; the edit stays open and unsaved, and coming back shows them again. The menus are opened as a person opens
    /// them: a field's type chip's flyout, a secret's own context menu, a text box's menu and a dropdown's list.
    /// </summary>
    [Theory]
    [InlineData("focus")]
    [InlineData("minimize")]
    [InlineData("hide")]
    [InlineData("chip flyout")]
    [InlineData("secret's menu")]
    [InlineData("text box menu")]
    [InlineData("dropdown")]
    public Task Every_secret_masks_and_the_edit_stays_open(string trigger) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-mask-", vault =>
        {
            Assert.True(vault.UpdateEntry(vault.Find(_github)! with { Notes = "SENTINEL-NOTES-7a10" }));
            Assert.True(vault.SetNoteHidden(_github, "Notes", hidden: true));
        });
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        var password = shell.Named<SecretEditor>("ReplacementPassword");
        var token = SecretEditorOf(shell, "API_TOKEN");
        password.Focus(NavigationMethod.Tab);
        WindowInput.Type(shell.Window, "!");

        Action close = () => { };

        switch (trigger)
        {
            case "focus":
                WindowInput.Deactivate(shell.Window);
                break;
            case "minimize":
                shell.Window.WindowState = WindowState.Minimized;
                break;
            case "hide":
                shell.Window.Hide();
                break;
            case "chip flyout":
                shell.Named<Button>("AddEditedField").Command!.Execute(null);
                shell.Settle();
                // Adding a field draws the rows of the others again.
                token = SecretEditorOf(shell, "API_TOKEN");
                password.Focus(NavigationMethod.Tab);
                RenderedShell.Drain();
                var chip = shell.Window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible);
                chip.Flyout!.ShowAt(chip);
                close = () => chip.Flyout!.Hide();
                break;
            case "secret's menu":
                password.ContextFlyout!.ShowAt(password);
                close = () => password.ContextFlyout!.Hide();
                break;
            case "text box menu":
                var url = shell.Named<TextBox>("DraftUrl");
                Assert.NotNull(url.ContextFlyout);
                url.ContextFlyout!.ShowAt(url);
                close = () => url.ContextFlyout!.Hide();
                break;
            default:
                var dropdown = shell.Window.GetVisualDescendants().OfType<ComboBox>().First(box => box.IsEffectivelyVisible);
                dropdown.IsDropDownOpen = true;
                close = () => dropdown.IsDropDownOpen = false;
                break;
        }

        RenderedShell.Drain();

        Assert.True(detail.IsEditing, $"{trigger} closed the edit");
        Assert.True(detail.IsEditMasked, $"{trigger} did not mask the edit");
        Assert.False(password.ShowsValue);
        Assert.False(token.ShowsValue);
        // A dropdown takes the keyboard itself, so the password is no longer the value being typed; a menu leaves it so.
        Assert.Equal(trigger == "dropdown" ? new string('•', 12) : new string('•', RenderedShell.Current.Length + 1), password.Drawn);
        Assert.Equal(new string('•', 12), token.Drawn);
        Assert.False(shell.Named<SecretEditor>("DraftNotes").ShowsValue, "the hidden notes stayed shown while masked");
        Assert.Equal(RenderedShell.Current + "!", detail.NewPassword.Compose());
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.Current);
        AutomationSurface.AssertNothingExposes(shell.Window, RenderedShell.FieldValue);

        close();
        shell.Window.WindowState = WindowState.Normal;
        shell.Window.Show();
        shell.Window.Activate();
        WindowInput.Click(shell.Window, password);
        RenderedShell.Drain();

        Assert.False(detail.IsEditMasked, $"coming back after {trigger} did not show the secrets again");
        Assert.True(password.ShowsValue);
        Assert.True(token.ShowsValue);
    });

    /// <summary>
    /// The window coming back shows only what its leaving masked: secrets Hide a revealed value after masked stay masked until the person's
    /// next key or click in the edit.
    /// </summary>
    [Fact]
    public Task Coming_back_keeps_the_minutes_mask_until_a_key_or_click() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-minute-back-");
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        var password = shell.Named<SecretEditor>("ReplacementPassword");

        shell.Clock.Advance(Mask.HideRevealedAfter);
        RenderedShell.Drain();
        Assert.True(detail.IsEditMasked, "the minute did not mask the edit");

        WindowInput.Deactivate(shell.Window);
        shell.Window.Activate();
        RenderedShell.Drain();
        Assert.True(detail.IsEditMasked, "the window coming back showed what the minute masked");
        Assert.False(password.ShowsValue);

        WindowInput.Click(shell.Window, password);
        RenderedShell.Drain();
        Assert.False(detail.IsEditMasked, "a click did not show the secrets again");
        Assert.True(password.ShowsValue);
    });

    /// <summary>
    /// A secret left untouched in Edit is never written back: when another program changes the password and removes a hidden field while the
    /// edit is open, saving another field keeps both of its changes.
    /// </summary>
    [Fact]
    public Task Save_writes_back_no_untouched_secret_another_program_changed() => HeadlessSession.On(() =>
    {
        const string theirs = "SENTINEL-THEIR-PASSWORD-9b3e";
        using var shell = new RenderedShell("keypaste-edit-theirs-");
        var entries = OpenGithub(shell);
        entries.Detail!.EditCommand.Press();
        shell.Settle();

        var write = shell.Session.WriteAsync(
            vault => vault.UpdateEntry(vault.Find(_github)! with { Password = theirs }) && vault.RemoveField(_github, "API_TOKEN"),
            changed => changed);
        Eventually.Holds(() => { RenderedShell.Drain(); return write.IsCompleted; }, TimeSpan.FromSeconds(10), "the other program's change was not written");
        entries.ShowChangeFromElsewhere();
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsEditing, "a change from elsewhere closed the edit");

        entries.Detail.DraftUrl += "?mine";
        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("https://github.com/login?mine", file.Find(_github)!.Url);
        Assert.Equal(theirs, file.Find(_github)!.Password);
        Assert.Null(file.ReadField(_github, "API_TOKEN"));
    });

    /// <summary>
    /// The item's notes and a field of the Note type in Edit are drawn by the secret editor, lines and all, and no text control or accessibility
    /// peer holds them, shown or masked, which matters for those someone hid (THREATS T-22, T-25).
    /// </summary>
    [Fact]
    public Task Hidden_notes_in_Edit_reach_no_accessibility_layer_shown_or_masked() => HeadlessSession.On(() =>
    {
        const string first = "SENTINEL-NOTES-8d2c";
        const string runbook = "SENTINEL-RUNBOOK-5e71";
        using var shell = new RenderedShell("keypaste-edit-notes-peer-", vault =>
        {
            Assert.True(vault.UpdateEntry(vault.Find(_github)! with { Notes = first + "\nSENTINEL-NOTES-LINE-2" }));
            Assert.True(vault.AddField(_github, new FieldWrite("Runbook", runbook + "\nSENTINEL-RUNBOOK-LINE-2", Type: FieldType.Note)));
            Assert.True(vault.SetNoteHidden(_github, "Notes", hidden: true));
            Assert.True(vault.SetNoteHidden(_github, "Runbook", hidden: true));
        });
        shell.Window.Width = 1400;
        var entries = OpenGithub(shell);
        entries.Detail!.EditCommand.Press();
        shell.Settle();

        var editor = shell.Named<SecretEditor>("DraftNotes");
        Assert.True(editor.ShowsValue, "the notes are not shown in Edit");
        var field = SecretEditorOf(shell, "Runbook");
        Assert.True(field.ShowsValue, "a Note field is not shown in Edit");
        Assert.True(field.AcceptsReturn, "a Note field's editor takes no lines");
        Assert.True(entries.Detail.EditorOf("Runbook").Value.Holds(runbook + "\nSENTINEL-RUNBOOK-LINE-2"), "a Note field did not start from its lines");
        var frame = shell.Frame();
        Assert.True(frame.Shows(first, new TextStyle(new Typeface(editor.FontFamily), editor.FontSize), frame.Of(editor, shell.Window)), "the notes are not drawn in their editor");
        Assert.True(frame.Shows(runbook, new TextStyle(new Typeface(field.FontFamily), field.FontSize), frame.Of(field, shell.Window)), "a Note field is not drawn in its editor");

        foreach (var shown in new[] { true, false })
        {
            if (!shown)
            {
                WindowInput.Deactivate(shell.Window);
                Assert.False(editor.ShowsValue, "the notes stayed shown once the window lost the front");
                Assert.False(field.ShowsValue, "a Note field stayed shown once the window lost the front");
            }

            foreach (var line in new[] { first, "SENTINEL-NOTES-LINE-2", runbook, "SENTINEL-RUNBOOK-LINE-2" })
            {
                AutomationSurface.AssertNothingExposes(shell.Window, line);
                Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBox>(), box => (box.Text ?? string.Empty).Contains(line, StringComparison.Ordinal));
            }
        }
    });

    /// <summary>A note reads in Edit by the rule its page reads it by: one nobody hid stays readable behind another window, under a menu and once the edit sat untouched, and a hidden one, a guessed one and every secret hide.</summary>
    [Theory]
    [InlineData("window")]
    [InlineData("minute")]
    [InlineData("menu")]
    public Task Edit_keeps_readable_only_the_notes_the_page_reads(string reason) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-notes-rule-", vault =>
        {
            Assert.True(vault.UpdateEntry(vault.Find(_github)! with { Notes = "Ask Sam first." }));
            Assert.True(vault.AddField(_github, new FieldWrite("Runbook", "Call the desk.", Type: FieldType.Note)));
            Assert.True(vault.AddField(_github, new FieldWrite("Kept", "SENTINEL-KEPT-4c1d", Type: FieldType.Note)));
            Assert.True(vault.AddField(_github, new FieldWrite("Guessed", "SENTINEL-GUESSED-8f02", Type: FieldType.Note, TypeGuessed: true)));
            Assert.True(vault.SetNoteHidden(_github, "Kept", hidden: true));
            Assert.True(vault.AddField(_github, new FieldWrite("Confirmed", "Ring twice.", Type: FieldType.Note, TypeGuessed: true)));
        });
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        detail.EditorOf("Confirmed").TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        detail.AddEditedFieldCommand.Press();
        shell.Settle();
        var added = detail.EditedFields[^1];
        added.Name = "Later";
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        detail.EditorOf("API_TOKEN").TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        shell.Settle();

        switch (reason)
        {
            case "window":
                WindowInput.Deactivate(shell.Window);
                break;
            case "minute":
                shell.Clock.Advance(Mask.HideRevealedAfter);
                break;
            default:
                detail.EditSecrets.MaskFor(EditMasks.Menu);
                break;
        }

        RenderedShell.Drain();
        Assert.False(shell.Named<SecretEditor>("ReplacementPassword").ShowsValue);
        Assert.True(shell.Named<SecretEditor>("DraftNotes").ShowsValue, "the item's own notes hid");
        Assert.True(SecretEditorOf(shell, "Runbook").ShowsValue, "a note nobody hid hid");
        Assert.False(SecretEditorOf(shell, "Kept").ShowsValue, "a hidden note stayed shown");
        Assert.False(SecretEditorOf(shell, "Guessed").ShowsValue, "a guessed note stayed shown");
        Assert.False(SecretEditorOf(shell, "API_TOKEN").ShowsValue, "a secret made a Note in this edit stayed shown before it was saved");
        Assert.True(SecretEditorOf(shell, "Confirmed").ShowsValue, "a guessed note hid once the person chose Note");
        Assert.True(shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor => ReferenceEquals(editor.DataContext, added)).ShowsValue, "a new field made a Note hid");
    });

    /// <summary>A secret made a Note hides while its edit does until it is saved as one, also while Save asks about a type that gives agents more; then the page shows it, unless the person hid it.</summary>
    [Theory]
    [InlineData(FieldType.Secret, false)]
    [InlineData(FieldType.Secret, true)]
    [InlineData(FieldType.PrivateKey, false)]
    [InlineData(FieldType.PrivateKey, true)]
    public Task A_secret_made_a_note_reads_only_once_saved(FieldType from, bool hiddenBefore) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-to-note-", vault =>
        {
            Assert.True(vault.AddField(_github, new FieldWrite("Kept", "SENTINEL-KEPT-4c1d", Type: from)));
            if (hiddenBefore)
            {
                Assert.True(vault.SetNoteHidden(_github, "Kept", hidden: true));
            }

            TempVault.Sees(vault);
        });
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        detail.EditorOf("Kept").TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        shell.Settle();
        StaysHidden("before Save");
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.Equal(from == FieldType.PrivateKey, detail.Loosening is not null);
        if (detail.Loosening is { } question)
        {
            StaysHidden("while the question is open");
            question.Confirm.Press();
            shell.Settle();
        }

        if (detail.IsConfirmingSave)
        {
            StaysHidden("before the second Save");
            detail.SaveCommand.Press();
            shell.Settle();
        }

        Assert.False(detail.IsEditing);
        var saved = detail.Fields.Single(field => field.Name == "Kept");
        Assert.Equal((FieldType.Note, hiddenBefore), (saved.Type, saved.IsMasked));

        void StaysHidden(string when)
        {
            detail.EditSecrets.MaskFor(EditMasks.Menu);
            RenderedShell.Drain();
            Assert.False(SecretEditorOf(shell, "Kept").ShowsValue, $"{when} the secret showed");
        }
    });

    [Fact]
    public Task Refusing_the_question_and_cancelling_leaves_a_hidden_secret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-secret-note-cancel-", vault =>
        {
            Assert.True(vault.AddField(_github, new FieldWrite("Kept", "SENTINEL-KEPT-4c1d", Type: FieldType.PrivateKey)));
            TempVault.Sees(vault);
        });
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        detail.EditorOf("Kept").TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        shell.Settle();
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.NotNull(detail.Loosening);
        detail.Loosening.Cancel.Press();
        shell.Settle();
        Assert.True(detail.IsEditing);
        detail.EditSecrets.MaskFor(EditMasks.Menu);
        RenderedShell.Drain();
        Assert.False(SecretEditorOf(shell, "Kept").ShowsValue, "a refused change showed the secret");
        detail.CancelCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing);
        var kept = detail.Fields.Single(field => field.Name == "Kept");
        Assert.Equal((FieldType.PrivateKey, true), (kept.Type, kept.StartsHidden));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<RevealedValue>(), cell => cell.IsRevealed);
    });

    /// <summary>A new type alone neither hides a value the edit shows nor shows one it hides, except that a readable note made a Secret hides with the others.</summary>
    [Fact]
    public Task Changing_a_type_keeps_what_shows_and_a_note_made_a_secret_hides_at_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-type-shows-", vault => Assert.True(vault.AddField(_github, new FieldWrite("Runbook", "Call the desk.", Type: FieldType.Note))));
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        Assert.True(SecretEditorOf(shell, "API_TOKEN").ShowsValue);
        detail.EditorOf("API_TOKEN").TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        shell.Settle();
        Assert.True(SecretEditorOf(shell, "API_TOKEN").ShowsValue, "a value being shown hid as its type changed");

        detail.EditSecrets.MaskFor(EditMasks.Menu);
        RenderedShell.Drain();
        Assert.True(SecretEditorOf(shell, "Runbook").ShowsValue);
        detail.EditorOf("Runbook").TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        RenderedShell.Drain();
        Assert.False(SecretEditorOf(shell, "Runbook").ShowsValue, "a note made a Secret stayed readable");
        detail.EditorOf("Runbook").TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        RenderedShell.Drain();
        Assert.True(SecretEditorOf(shell, "Runbook").ShowsValue, "a note put back to a Note stayed hidden");
    });

    /// <summary>A field never saved has no page to follow, so it reads or hides by the type picked for it at once.</summary>
    [Fact]
    public Task A_new_field_follows_the_type_picked_at_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-type-shows-");
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        detail.AddEditedFieldCommand.Press();
        shell.Settle();
        var added = detail.EditedFields[^1];
        added.Name = "Later";
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        added.Value.Replace("one two");
        detail.EditSecrets.MaskFor(EditMasks.Menu);
        shell.Settle();
        Assert.False(Editor().ShowsValue);
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        RenderedShell.Drain();
        Assert.True(Editor().ShowsValue, "a new field made a Note stayed hidden");
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        RenderedShell.Drain();
        Assert.False(Editor().ShowsValue, "a new field made a Secret stayed readable");

        SecretEditor Editor() => shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor => ReferenceEquals(editor.DataContext, added) && editor.IsEffectivelyVisible);
    });

    /// <summary>A pasted NAME=value line with lines in it makes a new field a Note by a guess alone, so it hides with the secrets, also where the person had chosen Note for the value the paste replaced.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_new_note_only_guessed_from_a_paste_hides(bool choseNoteBefore) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-guessed-note-");
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        detail.AddEditedFieldCommand.Press();
        shell.Settle();
        var added = detail.EditedFields[^1];

        if (choseNoteBefore)
        {
            added.TypeChoice = FieldTypeChoice.Of(FieldType.Note);
            shell.Settle();
            detail.EditSecrets.MaskFor(EditMasks.Menu);
            RenderedShell.Drain();
            Assert.True(Box<SecretEditor>().ShowsValue, "a new field made a Note hid");
        }

        const string pasted = "RUNBOOK=\"line one\nline two\"";
        await shell.Window.Clipboard!.SetTextAsync(pasted);
        shell.Clipboard.Plant(pasted);
        Box<Control>().Focus();
        shell.Window.KeyPressQwerty(PhysicalKey.V, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        shell.Settle();
        Assert.Equal(("RUNBOOK", FieldType.Note, true), (added.Name, added.Type, added.IsTypeGuessed));

        detail.EditSecrets.MaskFor(EditMasks.Menu);
        RenderedShell.Drain();
        Assert.False(Box<SecretEditor>().ShowsValue, "a note only guessed stayed readable");
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Note);
        RenderedShell.Drain();
        Assert.True(Box<SecretEditor>().ShowsValue, "a note the person confirmed stayed hidden");

        T Box<T>()
            where T : Control => shell.Window.GetVisualDescendants().OfType<T>().Single(box => box is TextBox or SecretEditor && ReferenceEquals(box.DataContext, added) && box.IsEffectivelyVisible && !box.Classes.Contains("field-name"));
    });

    /// <summary>A lock drops the whole edit and zeroes every secret typed, the password's and each field's, and writes nothing.</summary>
    [Fact]
    public Task A_lock_drops_the_edit_and_zeroes_every_buffer() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-lock-");
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        var revisions = Revisions(shell, _github);
        detail.EditCommand.Press();
        shell.Settle();
        var token = detail.EditorOf("API_TOKEN").Value;
        token.Type('x');
        detail.NewPassword.Type('y');
        detail.NewNotes.Type('z');
        var password = detail.NewPassword;
        var path = shell.Session.VaultPath!;

        shell.PressLock();

        Assert.True(password.IsZeroed, "the lock left the password's characters in memory");
        Assert.True(token.IsZeroed, "the lock left a field's characters in memory");
        Assert.True(detail.NewNotes.IsZeroed, "the lock left notes in memory");
        Assert.Equal("github", shell.EditDroppedByLock?.Item);
        using var file = ClaimedVault.Open(path, RenderedShell.Master);
        Assert.Equal(RenderedShell.Current, file.Find(_github)!.Password);
        Assert.Equal(RenderedShell.FieldValue, file.ReadField(_github, "API_TOKEN"));
        Assert.Equal(revisions, file.ReadHistory(_github)!.Count);
    });

    /// <summary>An item's only edit with nothing changed closes on Save without a write.</summary>
    [Fact]
    public Task Save_with_nothing_changed_writes_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-unchanged-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);
        var backups = Backups(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail.IsEditing, entries.Error);
        Assert.Equal(revisions, Revisions(shell, _github));
        Assert.Equal(backups, Backups(shell));
    });

    /// <summary>Add tag clicked in the item's menu opens Edit with the keyboard in the tag box once the menu has faded and closed.</summary>
    [Fact]
    public Task Add_tag_clicked_in_the_item_menu_opens_Edit_at_the_tags() => HeadlessSession.On(() =>
    {
        using var motion = new DrivenMenuMotion(reduced: false);
        using var shell = new RenderedShell("keypaste-edit-menu-tag-");
        var entries = OpenGithub(shell);

        var (menu, drawn) = shell.OpenMenu("EntryMenu");
        motion.Advance(MenuMotion.Entering);
        WindowInput.Tap(drawn, Menus.Rows(menu).Single(row => row.Name == "AddTagFromPane"));
        RenderedShell.Drain();
        motion.Advance(MenuMotion.Leaving);
        shell.Settle();

        Assert.False(menu.IsOpen);
        Assert.True(entries.Detail!.IsEditing, "Add tag did not open Edit");
        Assert.True(shell.Named<Control>("TagsRow").IsEffectivelyVisible, "Add tag did not show the Tags row");
        Assert.True(shell.Named<AutoCompleteBox>("EditTag").IsKeyboardFocusWithin);
    });

    [Fact]
    public Task An_item_with_no_tags_shows_no_Tags_row_until_Add_tag_asks_for_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-first-tag-");
        var entries = OpenGithub(shell);

        Assert.False(shell.Named<Control>("TagsRow").IsEffectivelyVisible, "an item with no tags showed a Tags row");
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        Assert.False(shell.Named<Control>("TagsRow").IsEffectivelyVisible, "Edit showed an empty Tags row nobody asked for");
        entries.Detail.CancelCommand.Press();
        shell.Settle();
        entries.Detail!.EditCommand.Press(NewItemField.Tags);
        shell.Settle();
        Assert.True(shell.Named<Control>("TagsRow").IsEffectivelyVisible, "Add tag did not show the Tags row");
        Assert.True(shell.Named<AutoCompleteBox>("EditTag").IsKeyboardFocusWithin);

        shell.Named<AutoCompleteBox>("EditTag").GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "work");
        WindowInput.Enter(shell.Window);
        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail!.IsEditing, entries.Error);
        var tag = Assert.Single(shell.Named<FieldRow>("TagsRow").GetVisualDescendants().OfType<TagChip>(), chip => chip.IsEffectivelyVisible);
        Assert.Equal(24, tag.Bounds.Height);
        Assert.Equal(13, tag.FontSize);
        Assert.Equal("work", tag.Content);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains("work", file.Tags(_github)!);
    });

    /// <summary>A secret in Edit starts from the value it holds, so a key changes it where the caret stands rather than replacing it whole.</summary>
    [Fact]
    public Task A_secret_is_edited_from_its_value_with_a_caret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-caret-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        var editor = shell.Named<SecretEditor>("ReplacementPassword");
        WindowInput.Click(shell.Window, editor);
        Press(shell, PhysicalKey.End);
        Assert.Equal(RenderedShell.Current.Length, editor.Caret);

        Press(shell, PhysicalKey.Home);
        WindowInput.Type(shell.Window, "X");
        Press(shell, PhysicalKey.End);
        WindowInput.Backspace(shell.Window, 1);
        Command(shell, PhysicalKey.S);
        shell.Settle();

        Assert.False(entries.Detail!.IsEditing, $"⌘S did not save: {entries.Error}");
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("X" + RenderedShell.Current[..^1], file.Find(_github)!.Password);
    });

    /// <summary>
    /// Another program's save landing while the item is in Edit leaves it open, and Save writes only what changed over the merged item.
    /// </summary>
    [Fact]
    public Task A_change_from_elsewhere_during_an_edit_keeps_both() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-elsewhere-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        entries.Detail.DraftUrl += "?mine";

        // A terminal's edit, which the app writes for it, lands while the item is in Edit.
        var write = shell.Session.WriteAsync(vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "theirs" }), changed => changed);
        Eventually.Holds(() => { RenderedShell.Drain(); return write.IsCompleted; }, TimeSpan.FromSeconds(10), "the terminal's edit was not written");
        entries.ShowChangeFromElsewhere();
        RenderedShell.Drain();
        Assert.True(entries.Detail!.IsEditing, "a change from elsewhere closed the edit");

        entries.Detail.SaveCommand.Press();
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("https://github.com/login?mine", file.Find(_github)!.Url);
        Assert.Equal("theirs", file.Find(_github)!.Notes);
    });

    [Fact]
    public Task A_save_after_another_program_saved_writes_nothing_over_it_and_keeps_the_edit_open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-conflict-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        entries.Detail.DraftUrl += "?mine";

        using (var other = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.True(other.UpdateEntry(other.Find(_github)! with { Username = "theirs" }));
            other.Save();
        }

        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.Contains("changed this vault", entries.Detail!.UrlField.SaveProblem, StringComparison.Ordinal);
        Assert.Null(entries.Error);
        Assert.True(entries.Detail.IsEditing, "the edit closed on a save that was refused");

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("theirs", file.Find(_github)!.Username);
        Assert.Equal("https://github.com/login", file.Find(_github)!.Url);
    });

    /// <summary>
    /// Notes in Edit take a line's height, as every row does, and grow with their lines up to a fixed height that then scrolls, so Return adds a
    /// line and the rows under them stop moving once the box is full.
    /// </summary>
    [Fact]
    public Task Return_in_the_notes_adds_a_line_and_the_box_stops_growing_at_its_height() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-notes-", vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "one" }));
        var entries = OpenGithub(shell);
        var under = shell.Named<StackPanel>("CustomFieldList");
        var notes = shell.Named<Control>("NotesRow");
        var atRest = notes.Bounds.Height;

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        Assert.Equal(atRest, notes.Bounds.Height, 0.5);
        WindowInput.Click(shell.Window, shell.Named<SecretEditor>("DraftNotes"));

        Press(shell, PhysicalKey.End);
        WindowInput.Enter(shell.Window);
        foreach (var line in new[] { "two", "three", "four", "five", "six" })
        {
            WindowInput.Type(shell.Window, line);
            WindowInput.Enter(shell.Window);
        }

        shell.Settle();
        var full = under.TranslatePoint(default, shell.Window)!.Value.Y;
        WindowInput.Type(shell.Window, "seven");
        WindowInput.Enter(shell.Window);
        WindowInput.Type(shell.Window, "eight");
        shell.Settle();

        Assert.True(entries.Detail!.IsEditing, "Return in the notes saved instead of adding a line");
        Assert.Equal("one\ntwo\nthree\nfour\nfive\nsix\nseven\neight", entries.Detail.NewNotes.Compose());
        Assert.Equal(full, under.TranslatePoint(default, shell.Window)!.Value.Y);
    });

    /// <summary>The Delete key on a field asks, deletes it with Undo, and the field stays in the item's history.</summary>
    [Fact]
    public Task Delete_asks_then_offers_Undo_and_the_field_stays_in_history() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-delete-");
        var entries = OpenGithub(shell);
        var row = FieldRowOf(shell, "Region");

        row.Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Delete);

        Assert.True(entries.Detail!.IsRemovingField, "Delete did not ask first");
        Assert.Equal("Delete Region?", entries.Detail.RemoveFieldPrompt);
        shell.Settle();
        var ask = shell.Named<Border>("DeleteField");
        Assert.Contains(ask.GetVisualDescendants().OfType<TextBlock>(), line => line.Text == "It stays in the item's history.");
        Assert.Null(FormKeys.GetConfirm(ask));
        Assert.True(shell.Named<Button>("ConfirmDeleteField").IsEffectivelyVisible);
        // Under its row, never over what it asks about.
        Assert.True(ask.TranslatePoint(default, shell.Window)!.Value.Y >= row.TranslatePoint(new Point(0, row.Bounds.Height), shell.Window)!.Value.Y);

        // Return and Escape both keep the field, and give the keyboard back to its row.
        Assert.True(shell.Named<Button>("KeepField").IsFocused, "Cancel does not hold the keyboard over a removal");
        foreach (var keep in new[] { PhysicalKey.Enter, PhysicalKey.Escape })
        {
            Press(shell, keep);
            Assert.False(entries.Detail.IsRemovingField);
            shell.Settle();
            Assert.True(row.IsFocused, $"{keep} left the keyboard on {shell.Window.FocusManager?.GetFocusedElement()}");
            Press(shell, PhysicalKey.Delete);
            shell.Settle();
        }

        entries.Detail.ConfirmRemoveFieldCommand.Press();
        shell.Settle();

        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.Null(file.ReadField(_github, "Region"));
            Assert.Contains(file.ReadHistory(_github)!, revision => revision.CustomFields.Any(field => field.Name == "Region"));
        }

        Assert.True(entries.CanUndo, "the deletion offered no Undo");
        Assert.True(entries.OffersUndoLink, "the notice offers no Undo beside what it says");
        var notice = shell.Named<ToastBox>("EntryNotice");
        var undo = notice.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Undo");
        Assert.True(undo.IsEffectivelyVisible, "the notice's Undo is not drawn");
        // Its word drawn, not an empty box: a notice's catch-all template once drew a button's words as nothing.
        Assert.True(undo.Bounds.Width > 0, "the notice's Undo is drawn with no width");
        Assert.True(notice.GetVisualDescendants().OfType<KeyHint>().Single().IsEffectivelyVisible, "the notice shows no Undo key");
        Assert.Contains("Region", entries.Notice, StringComparison.Ordinal);
        entries.UndoCommand.Press();
        shell.Settle();
        Assert.Null(entries.Error);

        using (var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master))
        {
            Assert.Equal(RenderedShell.PlainFieldValue, file.ReadField(_github, "Region"));
        }
    });

    /// <summary>KeePass keeps its standard fields on every item, so deleting one empties it: it asks as an added field does, keeps the old value in history and Undo brings it back. The password isn't deleted.</summary>
    [Theory]
    [InlineData("UsernameRow", "Username")]
    [InlineData("UrlRow", "Website")]
    [InlineData("NotesRow", "Notes")]
    public Task Deleting_a_standard_field_empties_it_and_Undo_brings_it_back(string rowName, string label) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-delete-standard-", vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "A note", Url = "https://github.com" }));
        var entries = OpenGithub(shell);
        var (before, versions) = (Standard(shell), Versions(shell));

        shell.Named<FieldRow>(rowName).Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Delete);
        Assert.Equal($"Delete {label}?", entries.Detail!.RemoveFieldPrompt);
        Assert.Equal(before, Standard(shell));

        entries.Detail.ConfirmRemoveFieldCommand.Press();
        shell.Settle();
        Assert.Equal(before with { Item1 = rowName == "UsernameRow" ? "" : before.Item1, Item2 = rowName == "UrlRow" ? "" : before.Item2, Item3 = rowName == "NotesRow" ? "" : before.Item3 }, Standard(shell));
        Assert.Equal(versions + 1, Versions(shell));

        entries.UndoCommand.Press();
        shell.Settle();
        Assert.Equal(before, Standard(shell));
        Assert.False(entries.Detail!.DeleteFieldCommand.CanExecute(entries.Detail.PasswordField));
    });

    /// <summary>In a zoomed window whose pane scrolls, the question opens against its row, which stays where it was as the question takes the keyboard.</summary>
    [Fact]
    public Task The_question_before_a_delete_leaves_its_row_where_it_was() => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(200);

        try
        {
            using var shell = new RenderedShell("keypaste-edit-delete-scrolled-", vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "A note", Url = "https://github.com" }));
            shell.Window.Width = 1440;
            shell.Window.Height = 1040;
            OpenGithub(shell);
            var row = shell.Named<FieldRow>("UrlRow");
            row.Focus(NavigationMethod.Tab);
            shell.Settle();
            var stood = Top(row, 0);

            Press(shell, PhysicalKey.Delete);
            shell.Settle();

            var ask = shell.Named<Border>("DeleteField");
            Assert.True(shell.Named<Button>("KeepField").IsFocused);
            Assert.Equal(stood, Top(row, 0));
            Assert.Equal(60, Top(ask, 0) - Top(row, row.Bounds.Height), 1.5);

            double Top(Visual shown, double under) => shown.TranslatePoint(new Point(0, under), shell.Window)!.Value.Y;
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    private static (string, string, string) Standard(RenderedShell shell)
    {
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var item = file.Find(_github)!;
        return (item.Username, item.Url, item.Notes);
    }

    private static int Versions(RenderedShell shell)
    {
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        return file.ReadHistory(_github)!.Count;
    }

    /// <summary>A field in Edit takes no Delete: the key edits its value.</summary>
    [Fact]
    public Task Delete_inside_an_edit_deletes_a_character_not_the_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-delete-in-edit-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        Assert.True(shell.Named<UsernameBox>("DraftUsername").IsKeyboardFocusWithin, "Edit did not give the first row the keyboard");
        Press(shell, PhysicalKey.Backspace);

        Assert.False(entries.Detail!.IsRemovingField);
        Assert.Equal("m", entries.Detail.DraftUsername);
    });

    /// <summary>⌘E (Ctrl+E elsewhere) on a field that holds the keyboard opens Edit there, and so does Return twice: the first Return copies.</summary>
    [Fact]
    public Task Command_E_and_Return_twice_edit_a_field_from_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-keys-");
        var entries = OpenGithub(shell);
        var command = Avalonia.Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

        var row = FieldRowOf(shell, "API_TOKEN");
        Assert.True(row.Focus(NavigationMethod.Tab), "a field's row does not take the keyboard");
        shell.Window.KeyPressQwerty(PhysicalKey.E, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.E, command);
        shell.Settle();
        Assert.True(entries.Detail!.IsEditing, "⌘E did not open Edit");
        Assert.True(SecretEditorOf(shell, "API_TOKEN").IsFocused, "Edit did not keep the keyboard on the row it was opened from");
        WindowInput.Escape(shell.Window);

        row = FieldRowOf(shell, "Region");
        row.Focus(NavigationMethod.Tab);
        Press(shell, PhysicalKey.Enter);
        Assert.False(entries.Detail!.IsEditing, "one Return edited the field");
        Press(shell, PhysicalKey.Enter);
        Assert.True(entries.Detail!.IsEditing, "Return twice did not open Edit");
    });

    /// <summary>
    /// A row the keyboard reaches shows its buttons with their keys: Reveal ⌘R, Copy Return and Edit ⌘E (Ctrl elsewhere); the first Return copies the
    /// value through the clipboard that clears itself, and ⌘R reveals it, neither starting an edit.
    /// </summary>
    [Fact]
    public Task A_row_reached_by_the_keyboard_shows_its_keys_and_Return_copies_and_Command_R_reveals() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-key-hints-");
        shell.Window.Width = 1400;
        var entries = OpenGithub(shell);
        var row = shell.Named<FieldRow>("PasswordRow");
        var value = shell.Named<CopyableValue>("CopyPasswordValue");
        var command = Avalonia.Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        Assert.False(value.KeyHints, "a row nobody reached shows its keys");

        Assert.True(row.Focus(NavigationMethod.Tab), "the password's row does not take the keyboard");
        shell.Settle();

        Assert.True(value.KeyHints, "the row the keyboard reached does not show its keys");
        Assert.Contains(value.CopyButton.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "return" && icon.IsEffectivelyVisible);
        Assert.Equal(ShortcutText.Chord("R"), value.RevealToggle.KeyHint);
        Assert.Contains(value.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == ShortcutText.EditHint && text.IsEffectivelyVisible);

        Press(shell, PhysicalKey.Enter);
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.SetCount > 0; }, TimeSpan.FromSeconds(10), "the first Return copied nothing");
        Assert.Equal(RenderedShell.Current, shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.False(entries.Detail!.IsEditing, "the first Return started an edit");

        shell.Window.KeyPressQwerty(PhysicalKey.R, command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.R, command);
        shell.Settle();
        Assert.True(shell.Named<RevealedValue>("CurrentPassword").IsRevealed, "⌘R did not reveal the row's value");
        Assert.False(entries.Detail!.IsEditing, "⌘R started an edit");

        shell.Window.FocusManager?.Focus(null);
        shell.Settle();
        Assert.False(value.KeyHints, "the keys stayed once the row lost the keyboard");
    });

    /// <summary>Add field opens Edit with an empty row, its name taking the keyboard; it starts hidden until it has a name (THREATS.md T-25).</summary>
    [Fact]
    public Task Add_field_starts_an_empty_hidden_row_and_Return_saves_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-add-");
        var entries = OpenGithub(shell);

        PressButton(shell, "AddEditedField");
        Assert.True(entries.Detail!.IsEditing);
        var name = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldName" && ReferenceEquals(box.DataContext, entries.Detail.AddedFields[^1]));
        Assert.True(name.IsFocused, "the new row's name did not take the keyboard");
        Assert.Equal(FieldType.Secret, entries.Detail.AddedFields[^1].Type);

        WindowInput.Type(shell.Window, "DEPLOY_KEY");
        WindowInput.Click(shell.Window, shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor => editor.Name == "EditedFieldValue" && ReferenceEquals(editor.DataContext, entries.Detail.AddedFields[^1])));
        WindowInput.Type(shell.Window, "deploy-secret");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(entries.Detail!.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("deploy-secret", file.ReadField(_github, "DEPLOY_KEY"));
        Assert.Contains(file.Fields(_github)!, field => field is { Name: "DEPLOY_KEY", IsProtected: true });
    });

    /// <summary>A secret typed or pasted into a new field's plain box leaves none of itself there once it moves behind the mask: not in the box, its undo, what a screen reader hears or what Save writes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_secret_that_moves_behind_the_mask_leaves_nothing_in_the_plain_box(bool pasted) => HeadlessSession.On(async () =>
    {
        const string token = "ghp_0123456789abcdefghijABCDEFGHIJ012345";
        using var shell = new RenderedShell("keypaste-edit-leftover-");
        var entries = OpenGithub(shell);
        PressButton(shell, "AddEditedField");
        var added = entries.Detail!.AddedFields[^1];
        WindowInput.Type(shell.Window, "Host");
        var plain = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && ReferenceEquals(box.DataContext, added));
        WindowInput.Click(shell.Window, plain);
        await SwappedSecret.EnterAsync(shell, plain, token, pasted);

        Assert.True(added.TakesSecret);
        Assert.True(added.Value.Holds(token), "the masked editor does not hold the token as it was entered");
        SwappedSecret.AssertGone(shell.Window, plain, token);
        Assert.Equal(string.Empty, added.Text);
        Assert.Equal((token, true), (added.ToEdit()!.Value, added.ToEdit()!.Protect));

        WindowInput.Backspace(shell.Window, token.Length);
        Assert.Equal((string.Empty, true), (added.ToEdit()!.Value, added.ToEdit()!.Protect));

        added.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        RenderedShell.Drain();
        SwappedSecret.AssertGone(shell.Window, plain, token);
        Assert.Equal((string.Empty, false), (added.ToEdit()!.Value, added.ToEdit()!.Protect));
    });

    /// <summary>
    /// Every key typed into a new field's value stays in it, whatever the value looks like on the way, and its type is guessed from the whole
    /// value once the keyboard leaves the box. Only a secret's shape changes the box under the keys, to hide them.
    /// </summary>
    [Theory]
    [InlineData("truenas.local", FieldType.Text)]
    [InlineData("true ", FieldType.Checkbox)]
    [InlineData("true", FieldType.Checkbox)]
    [InlineData("falsehood", FieldType.Text)]
    [InlineData("2026-12-01 14:30", FieldType.Text)]
    [InlineData("2026-12-01 ", FieldType.Text)]
    [InlineData("2026-12-01", FieldType.Date)]
    [InlineData("sam@northwind.dev", FieldType.Email)]
    [InlineData("sam@northwind.dev or it@northwind.dev", FieldType.Text)]
    [InlineData("https://eu.example.com", FieldType.Url)]
    [InlineData("https://eu.example.com and https://us.example.com", FieldType.Text)]
    [InlineData("8080", FieldType.Text)]
    [InlineData("123456", FieldType.Text)]
    [InlineData("a=b", FieldType.Text)]
    [InlineData("otpauth://totp/Acme:sam?secret=JBSWY3DPEHPK3PXP", FieldType.OneTimeCode)]
    public Task A_typed_value_is_kept_whole_and_typed_when_left(string typed, FieldType type) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-typed-");
        var (added, plain) = PlainField(shell, OpenGithub(shell));

        foreach (var c in typed)
        {
            WindowInput.Type(shell.Window, c.ToString());
            Assert.True(added.Type == FieldType.Text || added.TakesSecret, $"the type became {added.Type} under the keys");
        }

        Assert.Equal(typed, added.ToEdit()!.Value);
        shell.Window.GetVisualDescendants().OfType<TextBox>().First(box => ReferenceEquals(box.DataContext, added) && !ReferenceEquals(box, plain)).Focus();
        RenderedShell.Drain();

        Assert.Equal((type, true, typed), (added.Type, added.IsTypeGuessed, added.ToEdit()!.Value));
    });

    [Fact]
    public Task An_empty_new_field_says_it_starts_hidden_and_only_a_value_makes_its_type_a_guess() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-empty-");
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        detail.AddEditedFieldCommand.Press();
        shell.Settle();
        var added = detail.EditedFields[^1];
        added.Name = "Live key";
        shell.Settle();

        Assert.Equal((FieldType.Secret, false, true), (added.Type, added.IsTypeGuessed, added.SaysStartsHidden));
        Assert.Contains(Strings.StartsHiddenOnceYouSave, shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live")).Text, StringComparison.Ordinal);
        Assert.True(added.ToEdit()!.TypeGuessed);

        added.Value.Type('r');
        shell.Settle();

        Assert.Equal((true, false), (added.IsTypeGuessed, added.SaysStartsHidden));
    });

    /// <summary>A pasted value stays in its box, where typing can go on, and its type is guessed once the keyboard leaves it.</summary>
    [Theory]
    [InlineData("2026-12-01", FieldType.Date)]
    [InlineData("true", FieldType.Checkbox)]
    [InlineData("https://eu.example.com", FieldType.Url)]
    public Task A_pasted_value_is_typed_once_left(string pasted, FieldType type) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-edit-pasted-");
        var (added, plain) = PlainField(shell, OpenGithub(shell));
        await SwappedSecret.EnterAsync(shell, plain, pasted, pasted: true);

        Assert.Equal(FieldType.Text, added.Type);
        shell.Window.GetVisualDescendants().OfType<TextBox>().First(box => ReferenceEquals(box.DataContext, added) && box.Classes.Contains("field-name")).Focus();
        RenderedShell.Drain();

        Assert.Equal((type, pasted), (added.Type, added.ToEdit()!.Value));
    });

    /// <summary>Save types a value whose box still has the keyboard.</summary>
    [Fact]
    public Task Save_types_the_value_still_being_typed() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-edit-saved-");
        var entries = OpenGithub(shell);
        var (added, _) = PlainField(shell, entries);
        WindowInput.Type(shell.Window, "2026-12-01");
        await entries.Detail!.SaveCommand.PressAsync();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Contains(file.Fields(_github)!, field => field is { Name: "Host", Type: FieldType.Date, IsTypeGuessed: true });
        Assert.Equal("2026-12-01", file.ReadField(_github, "Host"));
    });

    [Fact]
    public Task Typing_over_a_selection_keeps_the_caret_across_the_swap() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-selection-");
        var (added, _) = PlainField(shell, OpenGithub(shell));
        SwappedSecret.TypeOverASelection(shell.Window);

        Assert.True(added.TakesSecret);
        Assert.True(added.Value.Holds(SwappedSecret.TypedInTheMiddle), "the keys after the swap landed elsewhere in the token");
    });

    [Fact]
    public Task Deleting_into_a_secret_keeps_the_caret_across_the_swap() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-delete-");
        var (added, _) = PlainField(shell, OpenGithub(shell));
        SwappedSecret.DeleteThenType(shell.Window);

        Assert.True(added.TakesSecret);
        Assert.True(added.Value.Holds("Qghp_abcdefghijklmnopqrstuvwxyz"), "the key after the swap landed elsewhere in the token");
    });

    /// <summary>The box's own menu takes the keyboard only for a moment, so the value is still being typed.</summary>
    [Fact]
    public Task The_boxs_menu_is_not_leaving_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-menu-");
        var (added, plain) = PlainField(shell, OpenGithub(shell));
        WindowInput.Type(shell.Window, "true");
        plain.ContextFlyout!.ShowAt(plain);
        RenderedShell.Drain();
        Assert.Equal(FieldType.Text, added.Type);
        plain.ContextFlyout.Hide();
        RenderedShell.Drain();
        Assert.True(plain.IsFocused);
        WindowInput.Type(shell.Window, "nas.local");

        Assert.Equal((FieldType.Text, "truenas.local"), (added.Type, added.Text));
    });

    /// <summary>Keys that arrive before the window's queue runs follow the value behind the mask, so a token sent in one burst is kept whole.</summary>
    [Theory]
    [InlineData("ghp_0123456789abcdefghijABCDEFGHIJ012345")]
    [InlineData("2026-12-01 14:30")]
    public Task A_burst_of_keys_is_kept_whole(string typed) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-burst-");
        var (added, plain) = PlainField(shell, OpenGithub(shell));
        SwappedSecret.Burst(shell.Window, typed);

        Assert.Equal(typed, added.ToEdit()!.Value);

        if (added.TakesSecret)
        {
            SwappedSecret.AssertGone(shell.Window, plain, typed);
        }
    });

    // A new field named Host in Edit, with the keyboard in its plain box.
    private static (EditedFieldRow Field, TextBox Plain) PlainField(RenderedShell shell, EntriesViewModel entries)
    {
        PressButton(shell, "AddEditedField");
        var added = entries.Detail!.AddedFields[^1];
        WindowInput.Type(shell.Window, "Host");
        var plain = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && ReferenceEquals(box.DataContext, added));
        WindowInput.Click(shell.Window, plain);
        return (added, plain);
    }

    /// <summary>A type chosen from the menu hides a value the box no longer has the keyboard for, and the box forgets it all the same.</summary>
    [Fact]
    public Task Choosing_Secret_leaves_nothing_in_the_plain_box() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-chosen-");
        var entries = OpenGithub(shell);
        PressButton(shell, "AddEditedField");
        var added = entries.Detail!.AddedFields[^1];
        WindowInput.Type(shell.Window, "Host");
        var plain = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && ReferenceEquals(box.DataContext, added));
        WindowInput.Click(shell.Window, plain);
        WindowInput.Type(shell.Window, "correct-horse");
        Assert.True(plain.CanUndo);
        shell.Window.GetVisualDescendants().OfType<TextBox>().First(box => ReferenceEquals(box.DataContext, added) && !ReferenceEquals(box, plain)).Focus();
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        RenderedShell.Drain();

        Assert.True(added.Value.Holds("correct-horse"));
        SwappedSecret.AssertGone(shell.Window, plain, "correct-horse");
    });

    /// <summary>A value that moves behind the mask while it is typed into takes its caret along, so the keys that follow land where the person was typing.</summary>
    [Fact]
    public Task A_guess_that_swaps_the_editor_keeps_the_caret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-caret-");
        var entries = OpenGithub(shell);
        PressButton(shell, "AddEditedField");
        var added = entries.Detail!.AddedFields[^1];
        WindowInput.Type(shell.Window, "Host");
        var plain = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && ReferenceEquals(box.DataContext, added));
        WindowInput.Click(shell.Window, plain);
        SwappedSecret.TypeInTheMiddle(shell.Window, plain);

        Assert.True(added.TakesSecret);
        Assert.True(added.Value.Holds(SwappedSecret.TypedInTheMiddle), "the keys after the swap landed elsewhere in the token");
        SwappedSecret.AssertGone(shell.Window, plain, SwappedSecret.TypedInTheMiddle);
    });

    /// <summary>A value whose guessed type swaps its editor keeps the keyboard in its row: a token goes on in the masked editor.</summary>
    [Theory]
    [InlineData("ghp_0123456789abcdefghijABCDEFGHIJ012345", true)]
    [InlineData("ghp_0123456789abcdefghijABCDEFGHIJ012345", false)]
    public Task A_guess_that_swaps_the_editor_keeps_the_keyboard_in_the_row(string value, bool whole) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-edit-swap-");
        var entries = OpenGithub(shell);
        PressButton(shell, "AddEditedField");
        var added = entries.Detail!.AddedFields[^1];
        WindowInput.Type(shell.Window, "Host");
        WindowInput.Click(shell.Window, shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && ReferenceEquals(box.DataContext, added)));

        if (whole)
        {
            await SwappedSecret.EnterAsync(shell, shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "EditedFieldText" && ReferenceEquals(box.DataContext, added)), value, pasted: true);
            RenderedShell.Drain();
        }
        else
        {
            WindowInput.Type(shell.Window, value);
        }

        var editor = shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(input => input.Name == "EditedFieldValue" && ReferenceEquals(input.DataContext, added));
        Assert.True(editor.IsKeyboardFocusWithin, $"the keyboard went to {shell.Window.FocusManager!.GetFocusedElement()}");

        WindowInput.Type(shell.Window, "-z");
        Assert.True(added.Value.Holds(value + "-z"), "typing on did not go on after the token");
    });

    /// <summary>An added field left empty ends without a save.</summary>
    [Fact]
    public Task An_added_field_left_empty_saves_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-add-empty-");
        var entries = OpenGithub(shell);
        var revisions = Revisions(shell, _github);

        PressButton(shell, "AddEditedField");
        WindowInput.Escape(shell.Window);
        Assert.False(entries.Detail!.IsEditing);

        PressButton(shell, "AddEditedField");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.False(entries.Detail!.IsEditing);

        Assert.Equal(revisions, Revisions(shell, _github));
    });

    /// <summary>A custom field edited in place shows its type chip; making a protected one plain says so in its row before it is kept.</summary>
    [Fact]
    public Task A_protected_field_made_plain_says_so_in_its_row() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-unprotect-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        var row = entries.Detail.EditorOf("API_TOKEN");
        var note = RowControl<TextBlock>(shell, "LosesProtection");
        Assert.False(note.IsEffectivelyVisible);

        var option = row.TypeChooser.Options.Single(choice => choice.Type == FieldType.Text);
        option.Command.Execute(option);
        RenderedShell.Drain();
        Assert.True(note.IsEffectivelyVisible, "a protected field made plain says nothing before it is kept");
    });

    /// <summary>An empty note takes no row in Edit until Add a note asks for it, which gives it the keyboard with the edit still open.</summary>
    [Fact]
    public Task Add_a_note_shows_the_notes_row_in_Edit_with_the_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-first-note-", vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = string.Empty }));
        var entries = OpenGithub(shell);
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Control>(), control => control.Name == "NotesRow" && control.IsEffectivelyVisible);

        PressButton(shell, "AddItemNote");
        shell.Settle();
        Assert.True(shell.Named<SecretEditor>("DraftNotes").IsFocused);
        Assert.False(shell.Named<Control>("AddItemNote").IsEffectivelyVisible);
        WindowInput.Type(shell.Window, "note");
        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail!.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("note", file.Find(_github)!.Notes);
    });

    /// <summary>A field the item has shows no type in Edit; its menu's Change type… shows it and opens the types on it.</summary>
    [Fact]
    public Task Change_type_opens_the_type_menu_on_a_field_the_item_has() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-change-type-");
        var entries = OpenGithub(shell);
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        IEnumerable<Button> Chips() => shell.Window.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "EditedFieldType" && button.IsEffectivelyVisible);
        Assert.Empty(Chips());

        entries.Detail.EditorOf("API_TOKEN").ChangeTypeCommand.Press();
        shell.Settle();

        var chip = Assert.Single(Chips());
        Assert.Equal("API_TOKEN", Assert.IsType<EditedFieldRow>(chip.DataContext).OpenedName);
        Assert.True(chip.Flyout!.IsOpen, "Change type… did not open the types");
        chip.Flyout.Hide();
    });

    /// <summary>A new field with a value and no name yet is refused only once the person leaves its row, not while the value is typed.</summary>
    [Fact]
    public Task A_new_field_with_no_name_is_refused_once_its_row_is_left() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-name-due-");
        var entries = OpenGithub(shell);
        entries.Detail!.EditCommand.Press();
        shell.Settle();
        PressButton(shell, "AddEditedField");
        shell.Settle();
        var row = entries.Detail.EditedFields[^1];
        Control In(string name) => shell.Window.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name && ReferenceEquals(control.DataContext, row));

        In("EditedFieldValue").Focus(NavigationMethod.Tab);
        WindowInput.Type(shell.Window, "value");
        RenderedShell.Drain();
        Assert.False(row.HasNameProblem, "the name was refused while the value was typed");
        In("EditedFieldName").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Assert.False(row.HasNameProblem, "the name was refused as the keyboard reached it");

        shell.Named<TextBox>("DraftUrl").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Assert.True(row.HasNameProblem, "a missing name was not said once the row was left");

        entries.Detail.SaveCommand.Press();
        shell.Settle();
        Assert.True(In("EditedFieldName").IsKeyboardFocusWithin, "Save did not give the missing name the keyboard");
    });

    /// <summary>Move down, from the field's menu while it is edited, writes the item's field order when kept.</summary>
    [Fact]
    public Task Move_down_reorders_the_fields_and_the_keep_writes_the_order() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-order-");
        var entries = OpenGithub(shell);
        Assert.Equal(["API_TOKEN", "Region"], entries.Detail!.ListedFields.Select(row => row.Name));

        entries.Detail.EditCommand.Press();
        shell.Settle();
        entries.Detail.EditorOf("API_TOKEN").MoveDownCommand.Execute(null);
        entries.Detail!.SaveCommand.Press();
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(["Region", "API_TOKEN"], file.Fields(_github)!.Select(field => field.Name));
    });

    /// <summary>The item's own reference names its fields, so renaming one first says what it breaks, and Return again keeps it.</summary>
    [Fact]
    public Task A_rename_that_breaks_a_reference_says_so_then_Return_keeps_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-rename-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        entries.Detail.EditorOf("API_TOKEN").Name = "GITHUB_TOKEN";
        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.True(entries.Detail.IsEditing, "a rename that breaks a reference was kept without saying so");
        Assert.Contains(entries.Detail.SaveLines, line => line.Contains("kp:///github#API_TOKEN", StringComparison.Ordinal));
        Assert.True(shell.Named<Note>("SaveLines").IsEffectivelyVisible);

        entries.Detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(entries.Detail.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(RenderedShell.FieldValue, file.ReadField(_github, "GITHUB_TOKEN"));
    });

    /// <summary>The title is edited in the header in Edit, and History restores the revision before it.</summary>
    [Fact]
    public Task The_title_is_edited_in_the_header_and_history_restores_the_revision_before() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-title-");
        var entries = OpenGithub(shell);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        WindowInput.Click(shell.Window, shell.Named<TextBox>("DraftTitle"));
        Press(shell, PhysicalKey.End);
        WindowInput.Type(shell.Window, "-work");
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal("github-work", entries.Selected?.Title);

        entries.Detail!.EditCommand.Press();
        shell.Settle();
        entries.Detail.NewNotes.Replace("edited");
        WindowInput.Escape(shell.Window);

        var history = entries.Detail!.History;
        history.ToggleCommand.Press();
        RenderedShell.Drain();
        history.Selected = history.Rows[0];
        history.RestoreCommand.Press();
        RenderedShell.Drain();

        Assert.Null(entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal(string.Empty, file.Find(new EntryName(string.Empty, "github-work"))!.Notes);
    });

    /// <summary>No menu offers Rename…, Replace value… or Rename field…, since Edit opens each.</summary>
    [Fact]
    public Task No_menu_offers_a_rename_or_a_replace() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-edit-menus-");
        OpenGithub(shell);
        string[] gone = ["Rename…", "Replace value…", "Rename field…"];

        var (pane, _) = shell.OpenMenu("EntryMenu");
        Assert.DoesNotContain(pane.Items.OfType<MenuItem>().Select(item => item.Header as string), gone.Contains);
        pane.Hide();
        RenderedShell.Drain();

        var item = shell.Commands.Menus.Single(menu => menu.Header == "Item");
        Assert.DoesNotContain(item.Entries.OfType<AppCommand>().Select(command => command.Header), gone.Contains);
    });

    [Fact]
    public Task Reverted_secrets_keep_concurrent_changes_to_the_password_notes_and_fields() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault => vault.UpdateEntry(vault.Find(_github)! with { Notes = "old notes" }));
        var entries = OpenGithub(shell);
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        var token = detail.EditorOf("API_TOKEN").Value;

        foreach (var value in new[] { detail.NewPassword, detail.NewNotes, token })
        {
            value.Type('z');
            value.Backspace();
        }

        Assert.Null(detail.UnsavedDraft);

        var write = shell.Session.WriteAsync(
            vault => vault.UpdateEntry(vault.Find(_github)! with { Password = "new password", Notes = "new notes" })
                && vault.SetFields(_github, [new FieldWrite("API_TOKEN", "new token")]),
            changed => changed);
        write.Finish();
        entries.ShowChangeFromElsewhere();
        shell.Settle();
        detail.DraftUsername = "changed";
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var item = file.Find(_github)!;
        Assert.Equal("changed", item.Username);
        Assert.Equal("new password", item.Password);
        Assert.Equal("new notes", item.Notes);
        Assert.Equal("new token", file.ReadField(_github, "API_TOKEN"));
        Assert.True(detail.NewPassword.IsZeroed);
        Assert.True(detail.NewNotes.IsZeroed);
        Assert.True(token.IsZeroed);
    });

    [Fact]
    public Task Changing_the_type_alone_keeps_a_concurrent_value() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        var token = detail.EditorOf("API_TOKEN");
        shell.Session.WriteAsync(vault => vault.SetFields(_github, [new FieldWrite("API_TOKEN", "new value", Type: FieldType.Secret)]), changed => changed).Finish();
        shell.Settle();

        MakePlain(token);
        detail.SaveCommand.Press();
        Assert.Null(detail.Loosening);
        shell.Settle();
        Assert.True(detail.IsConfirmingSave);
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("new value", file.ReadField(_github, "API_TOKEN"));
        Assert.Equal(FieldType.Text, detail.Fields.Single(field => field.Name == "API_TOKEN").Type);
    });

    [Fact]
    public Task Clearing_an_opened_secret_writes_the_empty_value_and_cancel_forgets_the_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        detail.NewPassword.Clear();
        Assert.True(detail.PasswordChanged);
        detail.CancelCommand.Press();
        Assert.True(detail.NewPassword.IsZeroed);

        detail.EditCommand.Press();
        shell.Settle();
        Assert.False(detail.PasswordChanged);
        Assert.True(detail.NewPassword.Holds(RenderedShell.Current));
        detail.NewPassword.Clear();
        detail.EditorOf("API_TOKEN").Value.Clear();
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Empty(file.Find(_github)!.Password);
        Assert.Empty(file.ReadField(_github, "API_TOKEN")!);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_new_type_change_needs_its_own_confirmation_in_the_same_edit(bool reuseName) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell(seed: vault =>
        {
            vault.SetFields(_github, [new FieldWrite("First", "example", Type: FieldType.PrivateKey), new FieldWrite("Second", "example", Type: FieldType.PrivateKey)]);
            TempVault.Sees(vault);
        });
        var detail = OpenGithub(shell).Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        MakePlain(detail.EditorOf("First"));
        detail.SaveCommand.Press();
        detail.Loosening!.Confirm.Press();
        shell.Settle();
        Assert.True(detail.IsConfirmingSave);

        var second = detail.EditorOf("Second");
        if (reuseName)
        {
            detail.EditorOf("First").RemoveCommand.Press();
            second.Name = "First";
        }

        MakePlain(second);
        Assert.False(detail.IsConfirmingSave);
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.NotNull(detail.Loosening);
        Assert.Contains(second.Name, detail.Loosening.Statement, StringComparison.Ordinal);
        detail.Loosening.Cancel.Press();
        Assert.True(detail.IsEditing);
        Assert.Null(detail.Loosening);
    });

    [Theory]
    [InlineData("cancel")]
    [InlineData("save")]
    [InlineData("idle")]
    [InlineData("saving")]
    public Task A_delayed_paste_cannot_outlive_the_open_edit_or_its_idle_limit(string action) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var clipboard = new HeldClipboard { HoldReads = true };
        clipboard.ReplaceExternally("delayed");
        using var countdown = new ClipboardCountdown(clipboard, shell.Clock);
        using var entries = new EntriesViewModel(shell.Session, countdown) { Clock = shell.Clock };
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        var password = detail.NewPassword.PasteAt(0);
        var notes = detail.NewNotes.PasteAt(0);
        Assert.Equal(2, clipboard.ReadsInFlight);

        if (action == "saving")
        {
            detail.DraftUsername = "changed";
            using var held = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var timeout = TimeSpan.FromSeconds(5);
            var holding = shell.Session.WritingAsync(() =>
            {
                held.Set();
                release.Wait(timeout, TestContext.Current.CancellationToken);
                return false;
            });
            Assert.True(held.Wait(timeout, TestContext.Current.CancellationToken));
            var saving = detail.SaveCommand.ExecuteAsync(null);
            try
            {
                Assert.True(detail.IsSaving);
                clipboard.ReleaseReads();
                Assert.Equal(0, password.Finish());
                Assert.Equal(0, notes.Finish());
                Assert.False(holding.IsCompleted);
            }
            finally
            {
                release.Set();
                holding.Finish();
                saving.Finish();
            }

            Assert.False(detail.IsEditing);
            return;
        }

        if (action == "idle")
        {
            shell.Clock.Advance(TimeSpan.FromMinutes(1));
            shell.Settle();
            Assert.True(detail.IsEditMasked);
        }
        else
        {
            if (action == "save")
            {
                detail.DraftUsername = "changed";
                detail.SaveCommand.Press();
            }
            else
            {
                detail.CancelCommand.Press();
            }

            Assert.False(detail.IsEditing);
            detail.EditCommand.Press();
        }

        clipboard.ReleaseReads();
        Assert.Equal(0, password.Finish());
        Assert.Equal(0, notes.Finish());
        Assert.True(detail.NewPassword.Holds(RenderedShell.Current));
        Assert.False(detail.NewNotes.HasValue);
        Assert.Null(detail.UnsavedDraft);
    });

    private static void MakePlain(EditedFieldRow row)
    {
        var option = row.TypeChooser.Options.Single(choice => choice.Type == FieldType.Text);
        option.Command.Press(option);
    }

    private static EntriesViewModel OpenGithub(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        return entries;
    }

    private static void PressButton(RenderedShell shell, string name)
    {
        var button = shell.Named<Button>(name);
        WindowInput.Reveal(shell.Window, button);
        shell.Tap(button);
    }

    /// <summary>The shown row of one of the item's own fields.</summary>
    internal static FieldRow FieldRowOf(RenderedShell shell, string field) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.IsEffectivelyVisible && row.DataContext is EntryFieldRow { IsShown: true } shown && shown.Name == field);

    /// <summary>The secret editor of one of the item's own fields in Edit.</summary>
    private static SecretEditor SecretEditorOf(RenderedShell shell, string field) =>
        shell.Window.GetVisualDescendants().OfType<SecretEditor>().Single(editor => editor.IsEffectivelyVisible && editor.DataContext is EditedFieldRow { OpenedName: var name } && name == field);

    private static void Command(RenderedShell shell, PhysicalKey key)
    {
        var command = Avalonia.Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        shell.Window.KeyPressQwerty(key, command);
        shell.Window.KeyReleaseQwerty(key, command);
        shell.Settle();
    }

    private static T RowControl<T>(RenderedShell shell, string control)
        where T : Control =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Name == "EditedField" && row.IsEffectivelyVisible && row.DataContext is EditedFieldRow { OpenedName: "API_TOKEN" })
            .GetVisualDescendants().OfType<T>().Single(found => found.Name == control);

    private static int Revisions(RenderedShell shell, EntryName name)
    {
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        return file.ReadHistory(name)!.Count;
    }

    private static int Backups(RenderedShell shell) =>
        Directory.Exists(VaultBackups.DirectoryFor(shell.Session.VaultPath!)) ? Directory.GetFiles(VaultBackups.DirectoryFor(shell.Session.VaultPath!)).Length : 0;

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
