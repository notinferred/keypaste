using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;
using TypeChip = Keypaste.Desktop.Views.Items.FieldTypeChip;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Pasting into a field being added, in Edit and in New item, with the clipboard and the keys a person uses: what lands, what it becomes,
/// and that nothing pasted reaches a plain box or the accessibility layer before it belongs there.
/// </summary>
[Trait("Level", "UI")]
public sealed class PasteIntoFieldTests
{
    private const string _token = "ghp_8sK2xQ7vTn4LmP0wRb9Z";
    private const string _hook = "whsec_Tq7v9fK2Lm4x";
    private const string _lines = $"GITHUB_TOKEN={_token}\nGITHUB_APP_ID=412907\nGITHUB_WEBHOOK_SECRET={_hook}\n";
    private const string _key = "-----BEGIN PRIVATE KEY-----\r\nMC4CAQAwBQYDK2VwBCIEIA==\r\n-----END PRIVATE KEY-----\r\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_pasted_value_stays_in_the_box_until_it_is_left_or_saved(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, "Host");
        await form.PasteAsync("true");
        Assert.True(form.Plain.IsFocused, "the paste moved the keyboard");
        WindowInput.Enter(form.Shell.Window);
        form.Shell.Settle();

        Assert.Equal(("true", FieldType.Checkbox), form.Saved("Host"));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task What_is_typed_after_a_pasted_value_is_kept(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, "Host");
        await form.PasteAsync("2026-12-01");
        WindowInput.Type(form.Shell.Window, " 14:30");

        Assert.Equal(("2026-12-01 14:30", FieldType.Text), (form.Value, form.Type));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Leaving_the_window_is_not_leaving_the_box(bool edit) => HeadlessSession.On(() =>
    {
        using var form = new AddedField(edit, "Host");
        WindowInput.Type(form.Shell.Window, "true");
        WindowInput.Deactivate(form.Shell.Window);
        form.Shell.Window.FocusManager!.Focus(null);
        RenderedShell.Drain();

        Assert.Equal((FieldType.Text, "true"), (form.Type, form.Value));
    });

    /// <summary>Notes pasted with <c>\r\n</c>, as Windows copies lines, are saved with each line kept, in Edit and in New item, where Return types the system's own line end.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Notes_pasted_with_Windows_line_ends_are_saved(bool edit) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-paste-notes-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var title = edit ? "github" : "pasted notes";
        Control notes;

        if (edit)
        {
            items.Selected = items.Rows.Single(row => row.Title == title);
            items.Detail!.EditCommand.Press();
            items.Detail.AddNoteCommand.Press();
            shell.Settle();
            notes = shell.Named<SecretEditor>("DraftNotes");
        }
        else
        {
            items.BeginAddCommand.Execute(null);
            items.NewItem!.Title = title;
            shell.Settle();
            var box = shell.Named<TextBox>("NewItemNotes");
            box.NewLine = "\r\n";
            notes = box;
        }

        WindowInput.Reveal(shell.Window, notes);
        WindowInput.Click(shell.Window, notes);
        shell.Window.KeyPressQwerty(PhysicalKey.A, Command);
        await PasteAsync(shell, "first\r\nsecond");
        WindowInput.Enter(shell.Window);
        WindowInput.Type(shell.Window, "third");
        (edit ? items.Detail!.SaveCommand : items.ConfirmAddCommand).Press();
        shell.Settle();

        Assert.Null(items.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("first\nsecond\nthird", file.Find(new EntryName(string.Empty, title))!.Notes);
    });

    /// <summary>Spaces alone, typed in the notes or a Text field, are saved as typed rather than stopping the save.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Spaces_alone_are_saved(bool edit) => HeadlessSession.On(() =>
    {
        using var form = new AddedField(edit, "Host");
        WindowInput.Type(form.Shell.Window, "  ");

        if (edit)
        {
            form.Items.Detail!.AddNoteCommand.Press();
            form.Shell.Settle();
        }

        Control notes = edit ? form.Shell.Named<SecretEditor>("DraftNotes") : form.Shell.Named<TextBox>("NewItemNotes");
        WindowInput.Reveal(form.Shell.Window, notes);
        WindowInput.Click(form.Shell.Window, notes);
        form.Shell.Window.KeyPressQwerty(PhysicalKey.A, Command);
        WindowInput.Type(form.Shell.Window, "   ");
        form.Save();

        Assert.Null(form.Items.Error);
        using var file = ClaimedVault.Open(form.Shell.Session.VaultPath!, RenderedShell.Master);
        EntryName saved = new(string.Empty, edit ? "github" : "pasted into");
        Assert.Equal(("  ", "   "), (file.ReadField(saved, "Host"), file.Find(saved)!.Notes));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_empty_paste_leaves_the_next_key_a_typed_one(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, "Host");
        WindowInput.Type(form.Shell.Window, "truex");
        await form.PasteAsync(string.Empty);
        WindowInput.Backspace(form.Shell.Window, 1);

        Assert.Equal((FieldType.Text, "true"), (form.Type, form.Value));
    });

    /// <summary>
    /// Several lines pasted into a field with no name wait, one row each with its value drawn: none is in a plain box or read by assistive
    /// technology. Add makes each a field, in order, of the type its row says.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Pasted_lines_are_reviewed_and_each_becomes_a_field(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync(_lines);

        Assert.Equal(["GITHUB_TOKEN", "GITHUB_APP_ID", "GITHUB_WEBHOOK_SECRET"], form.Paste.Lines.Select(line => line.Name));
        Assert.Equal(3, form.Reviewed.Count);
        Assert.All(form.Reviewed, editor => Assert.True(editor.ShowsValue, "a line's value is not shown"));
        Assert.True(form.Button("AddPastedLines").IsFocused, "the keyboard is not on Add 3 fields");
        form.AssertNothingReads(_token, _hook, "412907");
        Assert.DoesNotContain(form.Shell.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text?.Contains("needs a name", StringComparison.Ordinal) == true);

        var second = form.Paste.Lines[1].TypeChooser.Options.Single(option => option.Type == FieldType.Secret);
        second.Command.Execute(second);
        form.Shell.Tap(form.Button("AddPastedLines"));
        form.Shell.Settle();

        Assert.False(form.Paste.IsOffered);
        Assert.True(form.NameBox.IsFocused, "the keyboard is not on the first field's name");
        form.AssertNothingReads(_token, _hook, "412907");
        form.Save();

        Assert.Equal((_token, FieldType.Secret), form.Saved("GITHUB_TOKEN"));
        Assert.Equal(("412907", FieldType.Secret), form.Saved("GITHUB_APP_ID"));
        Assert.Equal((_hook, FieldType.Secret), form.Saved("GITHUB_WEBHOOK_SECRET"));
    });

    [Theory]
    [InlineData(true, "DEBUG=true\nHOMEPAGE=https://eu.example.com\n", FieldType.Note)]
    [InlineData(false, "DEBUG=true\nHOMEPAGE=https://eu.example.com\n", FieldType.Note)]
    [InlineData(true, _lines, FieldType.Secret)]
    [InlineData(false, _lines, FieldType.Secret)]
    public Task A_paste_kept_as_one_value_is_a_note_or_as_hidden_as_its_lines(bool edit, string lines, FieldType type) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync(lines);
        form.Shell.Tap(form.Button("KeepPasteWhole"));
        form.Shell.Settle();

        Assert.Equal((type, lines), (form.Type, form.Value));
        // A new item's note is typed as text, as it will read.
        form.AssertNothingReads(type == FieldType.Note && !edit ? [_token] : ["eu.example.com", _token]);
        Assert.True(form.NameBox.IsFocused, "the keyboard is not on the field's name");
        WindowInput.Type(form.Shell.Window, "env file");
        form.Save();

        Assert.Equal((lines, type), form.Saved("env file"));
    });

    /// <summary>One line names the field and fills it, in the masked box it starts with and in the plain one a type chosen first gives it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task One_pasted_line_names_the_field_and_fills_it(bool edit, bool plain) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, plain: plain);
        await form.PasteAsync($"GITHUB_TOKEN={_token}\n");

        Assert.Equal(("GITHUB_TOKEN", _token, FieldType.Secret), (form.Name, form.Secret.Compose(), form.Type));
        Assert.False(form.Paste.IsOffered);
        Assert.True(form.Masked.IsKeyboardFocusWithin, "the keyboard left the value");
        form.AssertNothingReads(_token);
        WindowInput.Enter(form.Shell.Window);
        form.Shell.Settle();

        Assert.Equal((_token, FieldType.Secret), form.Saved("GITHUB_TOKEN"));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task One_pasted_plain_line_can_be_typed_on(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync("DEBUG=true");
        Assert.Equal(("DEBUG", "true", FieldType.Text), (form.Name, form.Value, form.Type));
        Assert.True(form.Plain.IsFocused, "the keyboard left the value");
        WindowInput.Type(form.Shell.Window, "ish");

        Assert.Equal("trueish", form.Value);
    });

    /// <summary>What reading a line leaves out is said, since the value it is missing from is hidden.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_part_read_as_a_comment_is_said(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync("DB_PASSWORD=correct #horse");

        Assert.Equal(("DB_PASSWORD", "correct"), (form.Name, form.Value));
        Assert.Contains(form.Shell.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text == Strings.ReadingLeftOutComment);
    });

    /// <summary>A secret that only looks like a line of a .env stays the field's value.</summary>
    [Theory]
    [InlineData(true, "dGhpcyBpcyBhIHRva2Vu==")]
    [InlineData(false, "dGhpcyBpcyBhIHRva2Vu==")]
    [InlineData(true, "Server=db;Password=hunter2;Database=app")]
    [InlineData(false, "Server=db;Password=hunter2;Database=app")]
    public Task A_secret_with_an_equals_sign_stays_whole(bool edit, string secret) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync(secret);

        Assert.Equal((string.Empty, secret, FieldType.Secret), (form.Name, form.Secret.Compose(), form.Type));
    });

    /// <summary>A private key goes into every field whole and hidden, whichever box takes it.</summary>
    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "")]
    [InlineData(true, "Host")]
    [InlineData(false, "Host")]
    [InlineData(true, "Signing token")]
    [InlineData(false, "Signing token")]
    public Task A_private_key_keeps_its_lines_and_stays_hidden(bool edit, string name) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, name);
        await form.PasteAsync(_key);

        Assert.True(form.TakesSecret, $"a private key was typed {form.Type}");
        Assert.Equal(_key, form.Secret.Compose());
        form.AssertNothingReads("MC4CAQAwBQYDK2VwBCIEIA");

        if (name.Length == 0)
        {
            form.NameBox.Focus();
            WindowInput.Type(form.Shell.Window, "deploy key");
        }

        form.Save();
        Assert.Equal((_key, FieldType.PrivateKey), form.Saved(name.Length == 0 ? "deploy key" : name));
    });

    /// <summary>Lines pasted over a plain one-line value are all kept: as the note they read as, hidden when they hold a secret.</summary>
    [Theory]
    [InlineData(true, "first line\nsecond line", FieldType.Note)]
    [InlineData(false, "first line\nsecond line", FieldType.Note)]
    public Task Lines_in_a_named_field_are_all_kept(bool edit, string lines, FieldType type) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, "Host");
        WindowInput.Type(form.Shell.Window, "before ");
        await form.PasteAsync(lines);

        Assert.Equal((type, "before " + lines), (form.Type, form.Value));
        Assert.False(form.Paste.IsOffered);
    });

    /// <summary>A field whose one-line type the person chose keeps it, and says that nothing was pasted rather than keeping a part.</summary>
    [Theory]
    [InlineData(true, "first line\nsecond line")]
    [InlineData(false, "first line\nsecond line")]
    [InlineData(true, _key)]
    [InlineData(false, _key)]
    public Task Lines_in_a_field_of_a_chosen_type_are_refused_whole(bool edit, string lines) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, "Host", plain: true);
        WindowInput.Type(form.Shell.Window, "before");
        await form.PasteAsync(lines);

        Assert.Equal((FieldType.Text, "before"), (form.Type, form.Value));
        Assert.Contains(form.Shell.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text == Strings.ThisFieldKeepsOneLine);
        WindowInput.Type(form.Shell.Window, "!");
        Assert.Equal("before!", form.Value);
        Assert.DoesNotContain(form.Shell.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text == Strings.ThisFieldKeepsOneLine);
    });

    [Fact]
    public Task Lines_pasted_into_a_stored_plain_field_are_refused_whole() => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit: true);
        var stored = form.Items.Detail!.AllEditedFields.Single(row => row.OpenedName == "Region");
        stored.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        RenderedShell.Drain();
        var box = form.Shell.Window.GetVisualDescendants().OfType<TextBox>().Single(found => ReferenceEquals(found.DataContext, stored) && found.Name == "EditedFieldText");
        WindowInput.Reveal(form.Shell.Window, box);
        WindowInput.Click(form.Shell.Window, box);
        var before = stored.Text;
        await form.PasteAsync("first line\nsecond line");

        Assert.Equal((before, Strings.ThisFieldKeepsOneLine), (stored.Text, stored.Value.Note));
    });

    /// <summary>A pasted value is inserted as the box's own paste would: at the caret, over the selection, undone in one step, without the line end it was copied with.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_paste_into_plain_text_lands_at_the_caret_and_is_undone(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit, "Host");
        WindowInput.Type(form.Shell.Window, "ab");
        form.Shell.Window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        await form.PasteAsync("X\tY\n");
        WindowInput.Type(form.Shell.Window, "Z");

        Assert.Equal("aX\tYZ", form.Value);
        form.Plain.Undo();
        form.Plain.Undo();
        Assert.Equal("ab", form.Plain.Text);
    });

    /// <summary>The review's values hide exactly when an edit's own secrets do, in New item too, and show again as they do.</summary>
    [Theory]
    [InlineData(true, "window")]
    [InlineData(false, "window")]
    [InlineData(true, "menu")]
    [InlineData(false, "menu")]
    [InlineData(true, "minimize")]
    [InlineData(false, "minimize")]
    [InlineData(true, "minute")]
    [InlineData(false, "minute")]
    public Task The_review_hides_when_an_edits_secrets_do(bool edit, string why) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync(_lines);
        var window = form.Shell.Window;

        switch (why)
        {
            case "window":
                WindowInput.Deactivate(window);
                break;
            case "minimize":
                window.WindowState = WindowState.Minimized;
                break;
            case "minute":
                form.Shell.Clock.Advance(Mask.HideRevealedAfter + TimeSpan.FromSeconds(1));
                break;
            default:
                form.Of<TypeChip>(form.Paste.Lines[0]).Single().GetVisualDescendants().OfType<Button>().Single().Flyout!.ShowAt(form.Of<TypeChip>(form.Paste.Lines[0]).Single());
                break;
        }

        RenderedShell.Drain();
        Assert.All(form.Reviewed, editor => Assert.Equal(new string('•', Mask.StoredDots), editor.Drawn));

        if (why is "minute")
        {
            WindowInput.Tap(window, form.Reviewed[0]);
            Assert.All(form.Reviewed, editor => Assert.True(editor.ShowsValue, "a click did not show the values again"));
        }
    });

    /// <summary>Cancel, another item and a lock each take the whole paste out of memory: the lines waiting and the value they came as.</summary>
    [Theory]
    [InlineData(true, "cancel")]
    [InlineData(false, "cancel")]
    [InlineData(true, "lock")]
    [InlineData(false, "lock")]
    [InlineData(true, "remove")]
    [InlineData(false, "remove")]
    public Task Nothing_of_a_paste_outlives_the_form(bool edit, string end) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync(_lines);
        var (paste, whole) = (form.Paste, form.Secret);
        IReadOnlyList<PastedLine> lines = [.. paste.Lines];

        switch (end)
        {
            case "cancel" when edit:
                form.Items.Detail!.CancelCommand.Press();
                break;
            case "cancel":
                form.Items.CancelAddCommand.Press();
                break;
            case "remove" when edit:
                form.Edited.RemoveCommand.Press();
                break;
            case "remove":
                form.New.RemoveCommand.Press();
                break;
            default:
                form.Shell.Session.Lock(VaultLockReason.Manual);
                break;
        }

        RenderedShell.Drain();
        Assert.Empty(paste.Lines);
        Assert.Equal(0, whole.Length);
        Assert.All(lines, line => Assert.Equal((0, string.Empty), (line.Value.Length, line.Name)));
    });

    /// <summary>Save with lines still waiting saves nothing and says in the review what to choose first; the words go with the review.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Saving_with_lines_waiting_says_what_to_choose(bool edit) => HeadlessSession.On(async () =>
    {
        const string choose = "Add the 3 fields or keep them as one value first.";
        using var form = new AddedField(edit);
        await form.PasteAsync(_lines);
        Assert.False(form.Says(choose));
        form.Save();

        Assert.True(form.Paste.IsOffered);
        Assert.True(form.Says(choose), "Save did not say what to choose");
        Assert.False(form.Says("A field needs a name.") || form.Says("Name this field."), "Save asked for a name");
        Assert.Null(form.Items.Error);
        form.Shell.Tap(form.Button("AddPastedLines"));
        form.Shell.Settle();
        Assert.Null(form.Paste.Problem);
    });

    /// <summary>A name Save refuses is said in its own row, with no notice as well, until it is typed.</summary>
    [Fact]
    public Task A_missing_name_is_said_in_its_row() => HeadlessSession.On(() =>
    {
        using var form = new AddedField(edit: true);
        WindowInput.Type(form.Shell.Window, "value");
        form.Save();
        form.Shell.Settle();

        Assert.True(form.Says("A field needs a name."));
        Assert.Null(form.Items.Error);
        form.Edited.Name = "Host";
        Assert.False(form.Edited.HasNameProblem);
    });

    /// <summary>The notice of a refused save goes once the draft no longer has that problem, and stays while it has.</summary>
    [Theory]
    [InlineData("type")]
    [InlineData("remove")]
    public Task A_refusals_notice_goes_with_its_reason(string how) => HeadlessSession.On(() =>
    {
        using var form = new AddedField(edit: true);
        RefuseACode(form);
        form.Edited.Name = "Other";
        Assert.Equal(TotpSetup.CodeRefusal, form.Items.Error);

        if (how == "remove")
        {
            form.Edited.RemoveCommand.Press();
        }
        else
        {
            form.Edited.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        }

        Assert.Null(form.Items.Error);
    });

    /// <summary>A notice that came after the refusal stays when the refusal's own reason goes.</summary>
    [Fact]
    public Task A_later_notice_outlives_the_refusal() => HeadlessSession.On(() =>
    {
        using var form = new AddedField(edit: true);
        RefuseACode(form);
        form.Items.Detail!.Report("Another notice.");
        form.Edited.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);

        Assert.Equal("Another notice.", form.Items.Error);
    });

    // A code typed where its setup key belongs is refused in a notice.
    private static void RefuseACode(AddedField form)
    {
        form.Edited.Name = "Setup";
        form.Edited.TypeChoice = FieldTypeChoice.Of(FieldType.OneTimeCode);
        form.Edited.Value.Replace("123456");
        form.Save();
        Assert.Equal(TotpSetup.CodeRefusal, form.Items.Error);
    }

    /// <summary>Each refused Save brings the review's line back into view, also after the page was scrolled away from it.</summary>
    [Fact]
    public Task Saving_again_shows_what_to_choose_again() => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit: true);
        (form.Shell.Window.Width, form.Shell.Window.Height) = (720, 520);
        await form.PasteAsync(_lines);
        form.Save();
        form.Shell.Settle();
        var line = form.Shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PasteProblem");
        var page = line.FindAncestorOfType<ScrollViewer>()!;
        page.Offset = default;
        form.Shell.Settle();
        Assert.True(Bottom() > 520, "the line did not leave the view");
        form.Save();
        form.Shell.Settle();

        Assert.InRange(Bottom(), 0, 520);

        double Bottom() => line.TranslatePoint(new Point(0, line.Bounds.Height), form.Shell.Window)!.Value.Y;
    });

    /// <summary>The type on a field's chip is always read whole; "guessed" gives way first where the row has no room for both.</summary>
    [Theory]
    [InlineData(true, 1280, _lines, "guessed Secret")]
    [InlineData(false, 1280, _lines, "guessed Secret")]
    [InlineData(true, 720, _lines, "guessed Secret")]
    [InlineData(false, 720, _lines, "guessed Secret")]
    [InlineData(true, 1280, _key, "guessed Private key")]
    [InlineData(false, 1280, _key, "guessed Private key")]
    [InlineData(true, 720, _key, "guessed Private key")]
    [InlineData(false, 720, _key, "Private key")]
    public Task A_chip_says_its_type_whole(bool edit, int width, string text, string says) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        (form.Shell.Window.Width, form.Shell.Window.Height) = (width, 800);
        RenderedShell.Drain();
        await form.PasteAsync(text);

        if (form.Paste.IsOffered)
        {
            Assert.All(form.Paste.Lines, line => Assert.Equal(says, AddedField.Reads(form.Of<TypeChip>(line).Single())));
            form.Shell.Tap(form.Button("AddPastedLines"));
        }

        form.Shell.Settle();
        Assert.Equal(says, AddedField.Reads(form.Of<TypeChip>().Single()));
        Assert.All(form.Shell.Window.GetVisualDescendants().OfType<TypeChip>().Where(chip => chip.IsEffectivelyVisible && chip.DataContext is ITypedField { TypeName: "Secret" }),
            chip => Assert.Equal("guessed Secret", AddedField.Reads(chip)));
    });

    /// <summary>A name too long for its column wraps between its words, as in the review of a .env.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_long_name_is_read_whole(bool edit) => HeadlessSession.On(async () =>
    {
        const string name = "NEXT_PUBLIC_ANALYTICS_COLLECTOR_ENDPOINT_FOR_THE_STAGING_ENVIRONMENT";
        using var form = new AddedField(edit);
        (form.Shell.Window.Width, form.Shell.Window.Height) = (720, 520);
        await form.PasteAsync($"{name}=https://collector.example.com\nDEBUG=true\n");
        form.Shell.Settle();

        var row = form.Of<FieldRow>(form.Paste.Lines[0]).Single();
        var label = row.LabelElement!;
        Assert.Equal(name, label.Text!.Replace("\u200B", string.Empty, StringComparison.Ordinal));
        Assert.True(label.TextLayout.TextLines.Count > 1 && !label.TextLayout.TextLines.Any(line => line.HasCollapsed), "the name is cut");
        Assert.All(label.TextLayout.TextLines.SkipLast(1), line => Assert.Equal('_', name[Letters(label.Text!, line.FirstTextSourceIndex + line.Length) - 1]));
        Assert.Equal(name, Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(row).GetName());

        static int Letters(string text, int to) => text[..to].Count(c => c != '\u200B');
    });

    /// <summary>Text cut from values as comments is said before Add fields loses it, naming the lines, by the choice and in view with 20 lines.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_review_names_the_lines_cut_at_a_comment(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        (form.Shell.Window.Width, form.Shell.Window.Height) = (720, 520);
        var more = string.Concat(Enumerable.Range(1, 17).Select(at => $"PLAIN_{at}=value{at}\n"));
        await form.PasteAsync($"API_TOKEN=abc123\nDB_PASSWORD=correct #horse\n{more}MAIL_KEY=battery #staple\n");
        form.Shell.Settle();

        var said = form.Shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PasteReading");
        Assert.True(said.IsEffectivelyVisible);
        Assert.Equal($"DB_PASSWORD, MAIL_KEY: {Strings.ReadingLeftOutComment}", said.Text!.Replace("\u200B", string.Empty, StringComparison.Ordinal));
        var top = said.TranslatePoint(default, form.Shell.Window)!.Value.Y;
        Assert.InRange(top, 180, 520 - said.Bounds.Height);
        form.AssertNothingReads("#horse", "#staple");
    });

    [Fact]
    public Task A_review_with_no_comment_says_nothing_of_one() => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit: true);
        await form.PasteAsync(_lines);

        Assert.False(form.Shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PasteReading").IsVisible);
    });

    /// <summary>Keep as one value hides the lines when the person marked one as hidden, and still when one looks secret, whatever it was changed to.</summary>
    [Theory]
    [InlineData(true, "NOTES=true\nDEBUG=true\n", FieldType.Secret, FieldType.Secret)]
    [InlineData(false, "NOTES=true\nDEBUG=true\n", FieldType.Secret, FieldType.Secret)]
    [InlineData(true, "NOTES=true\nDEBUG=true\n", FieldType.Text, FieldType.Note)]
    [InlineData(true, _lines, FieldType.Text, FieldType.Secret)]
    public Task Keeping_lines_together_heeds_a_chosen_type(bool edit, string text, FieldType chosen, FieldType kept) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        await form.PasteAsync(text);

        foreach (var line in form.Paste.Lines)
        {
            var option = line.TypeChooser.Options.Single(option => option.Type == chosen);
            option.Command.Execute(option);
        }

        form.Shell.Tap(form.Button("KeepPasteWhole"));
        form.Shell.Settle();

        Assert.Equal(kept, form.Type);
    });

    /// <summary>A value too long for its box shows its start until the keyboard is in it, and a click lands where the value was drawn.</summary>
    [Fact]
    public Task A_value_left_shows_its_start() => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit: true, "Token");
        await form.PasteAsync($"{_token}{_token}{_token}{_token}");
        form.Shell.Settle();
        var editor = (SecretEditor)form.Masked;
        Assert.Equal(_token.Length * 4, editor.Caret);
        form.NameBox.Focus();
        RenderedShell.Drain();
        var at = editor.TranslatePoint(new Point(1, 9), form.Shell.Window)!.Value;
        form.Shell.Window.MouseDown(at, MouseButton.Left);
        form.Shell.Window.MouseUp(at, MouseButton.Left);

        Assert.Equal(0, editor.Caret);
    });

    [Fact]
    public Task A_pasted_private_key_stays_in_view() => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit: true, "Key");
        (form.Shell.Window.Width, form.Shell.Window.Height) = (720, 520);
        form.Shell.Settle();
        await form.PasteAsync(_key);
        form.Shell.Settle();
        var bottom = form.Masked.TranslatePoint(new Point(0, form.Masked.Bounds.Height), form.Shell.Window)!.Value.Y;

        Assert.True(form.Masked.Bounds.Height > 50, "the key is not drawn in its lines");
        Assert.InRange(bottom, 0, 520);
    });

    [Fact]
    public Task The_eye_shows_a_value_as_it_is_typed() => HeadlessSession.On(() =>
    {
        using var form = new AddedField(edit: false, "Signing token");
        var input = (MaskedInput)form.Masked;

        Assert.Equal(input.Editor!.FontFamily, input.RevealCell!.FontFamily);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Twenty_lines_keep_their_buttons_in_reach(bool edit) => HeadlessSession.On(async () =>
    {
        using var form = new AddedField(edit);
        (form.Shell.Window.Width, form.Shell.Window.Height) = (720, 520);
        await form.PasteAsync(string.Concat(Enumerable.Range(1, 20).Select(i => $"SERVICE_{i}_TOKEN=ghp_{i:00}K2xQ7vTn4LmP0wRb9Z\n")));
        form.Shell.Settle();
        var add = form.Button("AddPastedLines");
        var at = add.TranslatePoint(default, form.Shell.Window)!.Value;

        Assert.True(add.IsFocused);
        Assert.InRange(at.Y + add.Bounds.Height, 0, 520);
        WindowInput.Enter(form.Shell.Window);
        form.Shell.Settle();
        Assert.Equal(20, edit ? form.Items.Detail!.AddedFields.Count(row => row.Name.StartsWith("SERVICE_", StringComparison.Ordinal)) : form.Items.NewItem!.AddedCustomFields.Count);
    });

    private static RawInputModifiers Command =>
        Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static async Task PasteAsync(RenderedShell shell, string text)
    {
        await shell.Window.Clipboard!.SetTextAsync(text);
        shell.Clipboard.Plant(text);
        shell.Window.KeyPressQwerty(PhysicalKey.V, Command);
        RenderedShell.Drain();
    }

    /// <summary>A field being added, with the keyboard in its value: the masked box while it has no name, the plain one of a plainly named field.</summary>
    private sealed class AddedField : IDisposable
    {
        private const string _title = "pasted into";
        private readonly bool _edit;

        internal AddedField(bool edit, string name = "", bool plain = false)
        {
            _edit = edit;
            Shell = new RenderedShell("keypaste-paste-field-");
            var items = Shell.Show<EntriesViewModel>(DestinationKind.Entries);

            if (edit)
            {
                items.Selected = items.Rows.Single(row => row.Title == "github");
                items.Detail!.BeginAddFieldCommand.Press();
            }
            else
            {
                items.BeginAddCommand.Execute(null);
                items.NewItem!.Title = _title;
                items.NewItem.AddFieldCommand.Execute(null);
            }

            RenderedShell.Drain();
            Items = items;
            Edited = edit ? items.Detail!.AddedFields[^1] : null!;
            New = edit ? null! : items.NewItem!.AddedCustomFields[^1];

            if (name.Length > 0)
            {
                NameBox.Focus();
                WindowInput.Type(Shell.Window, name);
            }

            if (plain && edit)
            {
                Edited.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
            }
            else if (plain)
            {
                New.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
            }

            RenderedShell.Drain();
            WindowInput.Reveal(Shell.Window, TakesSecret ? Masked : Plain);
            WindowInput.Click(Shell.Window, TakesSecret ? Masked : Plain);
        }

        internal RenderedShell Shell { get; }

        internal EntriesViewModel Items { get; }

        internal EditedFieldRow Edited { get; }

        internal NewItemCustomField New { get; }

        internal object Row => _edit ? Edited : New;

        internal SecretField Secret => _edit ? Edited.Value : New.Secret;

        internal FieldType Type => _edit ? Edited.Type : New.Type;

        internal bool TakesSecret => _edit ? Edited.TakesSecret : New.TakesSecret;

        internal string Name => _edit ? Edited.Name : New.Name;

        internal FieldPaste Paste => _edit ? Edited.Paste : New.Paste;

        /// <summary>The editors that draw the reviewed lines' values.</summary>
        internal IReadOnlyList<SecretEditor> Reviewed => [.. Shell.Window.GetVisualDescendants().OfType<SecretEditor>().Where(editor => editor.DataContext is PastedLine && editor.IsEffectivelyVisible)];

        internal Button Button(string name) => Shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name && ReferenceEquals(button.DataContext, Paste));

        internal void Save()
        {
            if (_edit)
            {
                Items.Detail!.SaveCommand.Press();
            }
            else
            {
                Items.ConfirmAddCommand.Press();
            }

            Shell.Settle();
        }

        /// <summary>No text box and nothing assistive technology reads holds any of <paramref name="secrets"/>.</summary>
        internal void AssertNothingReads(params string[] secrets)
        {
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(Shell.Window.GetVisualDescendants().OfType<TextBox>().Where(box => box.IsEffectivelyVisible && box.DataContext is not NewItemCustomField { TakesSecret: false } and not EditedFieldRow { TakesSecret: false }), box => box.Text?.Contains(secret, StringComparison.Ordinal) == true);

                if (secret.Length > 6)
                {
                    AutomationSurface.AssertNothingExposes(Shell.Window, secret);
                }
            }
        }

        internal bool Says(string words) => Shell.Window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && block.Text == words);

        /// <summary>The words a chip draws whole.</summary>
        internal static string Reads(TypeChip chip) => string.Join(' ', chip.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible && block.Bounds.Width > 0 && block.TextLayout.TextLines.All(line => !line.HasCollapsed)
                && block.GetVisualAncestors().TakeWhile(above => above != chip).All(above => above.Bounds.Width >= block.Bounds.Width))
            .Select(block => block.Text));

        internal string? Value => Secret.HasValue ? Secret.Compose() : _edit ? Edited.Text : New.Value;

        internal TextBox NameBox => Of<TextBox>().Single(box => box.Classes.Contains("field-name"));

        internal TextBox Plain => Of<TextBox>().Single(box => !box.Classes.Contains("field-name") && box.TemplatedParent is null);

        internal Control Masked => _edit ? Of<SecretEditor>().Single() : Of<MaskedInput>().Single();

        internal IEnumerable<T> Of<T>() where T : Control => Shell.Window.GetVisualDescendants().OfType<T>().Where(control => ReferenceEquals(control.DataContext, Row));

        internal IEnumerable<T> Of<T>(object context) where T : Control => Shell.Window.GetVisualDescendants().OfType<T>().Where(control => ReferenceEquals(control.DataContext, context));

        /// <summary>Copies as another app does, then presses the platform's paste chord where the keyboard is.</summary>
        internal Task PasteAsync(string text) => PasteIntoFieldTests.PasteAsync(Shell, text);

        /// <summary>What Save wrote: the value and the type.</summary>
        internal (string? Value, FieldType? Type) Saved(string field)
        {
            var item = new EntryName(string.Empty, _edit ? "github" : _title);
            using var file = ClaimedVault.Open(Shell.Session.VaultPath!, RenderedShell.Master);
            return (file.ReadField(item, field), file.Fields(item)!.SingleOrDefault(kept => kept.Name == field)?.Type);
        }

        public void Dispose() => Shell.Dispose();
    }
}
