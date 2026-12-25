using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Sheets;
using Xunit;
using FieldTypeChip = Keypaste.Desktop.Views.Items.FieldTypeChip;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// Every field shows up to six lines and folds a longer one, wherever it is read; Edit and New item show the same six and scroll. A long value
/// is whole on the screen, a hidden one waits until it is shown, and nothing pasted or kept is lost without a word.
/// </summary>
[Trait("Level", "UI")]
public sealed class LongValueTests
{
    private const double _line = 18;
    private const double _row = 38;
    private static readonly EntryName _item = new(string.Empty, "github");
    private static readonly string _long = string.Concat(Enumerable.Range(0, 250).Select(at => $"part{at:0000}")) + "-end";
    private static readonly string _address = "https://example.com/?next=" + _long;
    private static readonly string _key = "-----BEGIN PRIVATE KEY-----\r\n" + string.Concat(Enumerable.Range(10, 40).Select(at => $"{at}SENTINELKEYLINE\r\n")) + "-----END PRIVATE KEY-----";

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task One_press_opens_every_long_field_and_leaves_a_hidden_one_hidden(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = Long();
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.OpenPane();
        var (username, website, text, key, password) = (Fold(shell, "UsernameRow"), Fold(shell, "UrlRow"), Fold(shell, "Job"), Fold(shell, "Signing key"), Fold(shell, "PasswordRow"));
        Assert.All([username, website, text], folded =>
        {
            Assert.Equal(6 * _line, Shown(folded), 1);
            Assert.True(Link(folded).IsEffectivelyVisible);
        });
        Assert.All([key, password], hidden => Assert.False(Link(hidden).IsEffectivelyVisible));

        WindowInput.Reveal(shell.Window, Link(website));
        shell.Tap(Link(website));
        Assert.All([username, website, text], opened => Assert.True(Shown(opened) > 12 * _line, "one press left a long field folded"));
        Assert.All([key, password], hidden => Assert.Equal((false, _line), (Drawn(hidden).IsRevealed, Math.Round(Shown(hidden)))));

        Reveal(shell, key);
        Assert.Equal(42 * _line, Shown(key), 1);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");

        WindowInput.Reveal(shell.Window, Link(username));
        shell.Tap(Link(username));
        Assert.All([username, website, text, key], closed => Assert.Equal(6 * _line, Shown(closed), 1));
    });

    [Fact]
    public Task A_revealed_key_shows_its_lines_and_says_there_are_more() => HeadlessSession.On(() =>
    {
        using var shell = Long();
        shell.OpenPane();
        var cell = ItemEditTests.FieldRowOf(shell, "Signing key").GetVisualDescendants().OfType<CopyableValue>().First();
        WindowInput.Reveal(shell.Window, cell);
        shell.Toggle(cell.RevealToggle);
        shell.Settle();
        Assert.Contains(cell.GetVisualDescendants().OfType<ShowAllButton>(), link => link.IsEffectivelyVisible);
        var drawn = cell.GetVisualDescendants().OfType<RevealedValue>().Single();
        var frame = shell.Frame();
        Assert.True(frame.Shows("14SENTINELKEYLINE", TextStyle.Of(drawn) with { Size = drawn.RenderedFontSize, Typeface = new Typeface(Token.Of<FontFamily>("KpMono")) }, frame.Everywhere), "the key's sixth line is not drawn");
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");

        WindowInput.Deactivate(shell.Window);
        shell.Settle();
        Assert.False(drawn.IsRevealed);
        Assert.Equal(_line, Shown(Fold(shell, "Signing key")), 1);
    });

    [Fact]
    public Task Short_fields_keep_their_rows_and_edit_where_they_read() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-short-values-");
        var detail = shell.OpenPane();
        var rows = new[] { "UsernameRow", "PasswordRow", "UrlRow" }.Select(shell.Named<FieldRow>).ToList();
        Assert.All(rows, row => Assert.Equal(_row, row.Bounds.Height, 1));
        Assert.All(rows, row => Assert.DoesNotContain(row.GetVisualDescendants().OfType<ShowAllButton>(), link => link.IsEffectivelyVisible));
        var tops = rows.Select(row => Middle(row, Fold(row).GetVisualDescendants().OfType<FoldedLinesArea>().Single())).ToList();

        detail.EditCommand.Press();
        shell.Settle();
        Assert.All(rows, row => Assert.Equal(_row, row.Bounds.Height, 1));
        Assert.Equal(tops, rows.Select(row => Middle(row, row.GetVisualDescendants().OfType<Control>().First(part => part is SecretEditor or TextBox && part.IsEffectivelyVisible))));

        static double Middle(FieldRow row, Control part) => Math.Round(part.TranslatePoint(new Point(0, part.Bounds.Height / 2), row)!.Value.Y);
    });

    [Fact]
    public Task Edit_shows_six_lines_of_every_long_field_and_scrolls_the_rest() => HeadlessSession.On(() =>
    {
        using var shell = Long(vault => Assert.True(vault.AddField(_item, new FieldWrite("Kept key", _key, Type: FieldType.Note)) && vault.SetNoteHidden(_item, "Kept key", true)));
        shell.OpenPane().EditCommand.Press();
        shell.Settle();

        foreach (var box in new[] { Boxes(shell.Named<FieldRow>("UsernameRow")), Boxes(shell.Named<FieldRow>("UrlRow")), Boxes(EditedRow(shell, "Job")) })
        {
            WindowInput.Reveal(shell.Window, box);
            var scroller = box.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.Equal(6 * _line, scroller.Viewport.Height, 1);
            var from = scroller.Offset.Y;
            shell.Window.MouseWheel(box.TranslatePoint(new Point(20, 20), shell.Window)!.Value, new Vector(0, from > 0 ? 1 : -1));
            shell.Settle();
            Assert.Equal(3 * _line, Math.Abs(scroller.Offset.Y - from), 1);
        }

        var key = EditedRow(shell, "Signing key").GetVisualDescendants().OfType<SecretEditor>().Single(part => part.IsEffectivelyVisible);
        Assert.Equal(6 * _line, key.Bounds.Height, 1);
        Assert.True(key.GetVisualChildren().OfType<ScrollBar>().Single().IsVisible);
        Assert.Equal(6 * _line, shell.Named<SecretEditor>("ReplacementPassword").Bounds.Height, 1);
        Assert.Equal(6 * _line, EditedRow(shell, "Kept key").GetVisualDescendants().OfType<SecretEditor>().Single(part => part.IsEffectivelyVisible).Bounds.Height, 1);
        var (keyRow, region) = (EditedRow(shell, "Signing key"), EditedRow(shell, "Region"));
        foreach (var row in new[] { keyRow, region })
        {
            Assert.IsType<EditedFieldRow>(row.DataContext).ChangeTypeCommand.Press();
            shell.Settle();
            row.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "EditedFieldType").Flyout!.Hide();
            shell.Settle();
        }

        Assert.Equal(Level<FieldTypeChip>(region), Level<FieldTypeChip>(keyRow));
        Assert.Equal(Level<HoverActions>(region), Level<HoverActions>(keyRow));
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");

        static double Level<T>(FieldRow row) where T : Control
        {
            var part = row.GetVisualDescendants().OfType<T>().First(part => part.IsEffectivelyVisible).GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible);
            return Math.Round(part.TranslatePoint(new Point(0, part.Bounds.Height / 2), row)!.Value.Y, 1);
        }

        static TextBox Boxes(FieldRow row) => row.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible && !box.Classes.Contains("field-name"));
    });

    /// <summary>Edit that opens while the window is behind another draws a long value as one line of dots, and gives it its lines as the window comes to the front.</summary>
    [Fact]
    public Task A_long_secret_laid_out_behind_another_window_takes_its_lines_as_it_shows() => HeadlessSession.On(() =>
    {
        using var shell = Long();
        var detail = shell.OpenPane();
        WindowInput.Deactivate(shell.Window);
        shell.Settle();
        detail.EditCommand.Press();
        shell.Settle();
        var key = EditedRow(shell, "Signing key").GetVisualDescendants().OfType<SecretEditor>().Single(part => part.IsEffectivelyVisible);

        // Edit's own dots go as the window comes to the front, which alone would lay the value out again.
        key.SetCurrentValue(SecretEditor.MaskedProperty, false);
        shell.Settle();
        Assert.False(key.ShowsValue);
        Assert.Equal(_line, key.Bounds.Height, 1);

        WindowInput.ActivateFromAnotherApp(shell.Window);
        shell.Settle();
        Assert.True(key.ShowsValue);
        Assert.Equal(6 * _line, key.Bounds.Height, 1);
    });

    [Fact]
    public Task An_edit_leaves_the_long_fields_it_does_not_touch_as_they_were_kept() => HeadlessSession.On(() =>
    {
        const string stored = "first\nsecond\nthird";
        using var shell = Long(vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Username = stored }).Outcome));
        var detail = shell.OpenPane();
        shell.Tap(Link(Fold(shell, "UrlRow")));
        detail.EditCommand.Press();
        shell.Settle();
        shell.Named<TextBox>("DraftUrl").Text = "https://example.com/";
        detail.SaveCommand.Press();
        shell.Settle();

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        var kept = file.Find(_item)!;
        Assert.Equal((stored, _long, "https://example.com/"), (kept.Username, kept.Password, kept.Url));
        Assert.Equal((_key, _long), (file.ReadField(_item, "Signing key"), file.ReadField(_item, "Job")));
    });

    [Theory]
    [InlineData("prod/db [eu] a|b\\c")]
    [InlineData(null)]
    public Task An_item_named_elsewhere_saves_its_other_fields(string? title) => HeadlessSession.On(() =>
    {
        title ??= new string('t', 200);
        using var shell = new RenderedShell("keypaste-named-elsewhere-", vault => vault.AddEntry(new VaultEntry { Title = title, Username = "me", Password = "kept" }));
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Name.Title == title);
        items.Detail!.EditCommand.Press();
        shell.Settle();
        items.Detail.DraftUsername = "someone";
        Assert.Null(items.Detail.TitleProblem);
        items.Detail.SaveCommand.Press();
        shell.Settle();
        Assert.False(items.Detail!.IsEditing, "the item was not saved");

        items.Detail.EditCommand.Press();
        items.Detail.DraftTitle = title + "/";
        Assert.NotNull(items.Detail.TitleProblem);

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("someone", file.Find(new EntryName(string.Empty, title))!.Username);
    });

    [Fact]
    public Task Only_an_item_that_never_had_a_title_saves_without_one() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-cleared-title-", vault => vault.AddEntry(new VaultEntry { Title = string.Empty, Username = "untitled", Password = "kept" }));
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        Assert.True(Saves(string.Empty, string.Empty), "an item without a title was not saved");
        Assert.False(Saves("github", " "), "an item was saved with its title cleared");
        Assert.NotNull(items.Detail!.TitleProblem);
        items.Detail.DraftTitle = string.Empty;
        Assert.NotNull(items.Detail.TitleProblem);

        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.NotEqual("someone", file.Find(_item)!.Username);
        Assert.Equal("someone", file.Find(new EntryName(string.Empty, string.Empty))!.Username);

        bool Saves(string title, string draft)
        {
            items.Selected = items.Rows.Single(row => row.Name.Title == title);
            items.Detail!.EditCommand.Press();
            shell.Settle();
            (items.Detail.DraftTitle, items.Detail.DraftUsername) = (draft, "someone");
            items.Detail.SaveCommand.Press();
            shell.Settle();
            return !items.Detail!.IsEditing;
        }
    });

    [Theory]
    [InlineData(true, "DraftTitle")]
    [InlineData(true, "DraftUsername")]
    [InlineData(true, "DraftUrl")]
    [InlineData(true, "field-name")]
    [InlineData(false, "NewItemTitle")]
    [InlineData(false, "NewEntryUsername")]
    [InlineData(false, "NewEntryUrl")]
    [InlineData(false, "field-name")]
    public Task Several_lines_pasted_where_one_is_kept_are_refused(bool edit, string name) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-one-line-");

        if (edit)
        {
            var detail = shell.OpenPane();
            detail.EditCommand.Press();
            detail.BeginAddFieldCommand.Press();
        }
        else
        {
            var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
            items.BeginAddCommand.Execute(null);
            items.NewItem!.AddFieldCommand.Press();
        }

        shell.Settle();
        var box = shell.Window.GetVisualDescendants().OfType<TextBox>().Last(part => part.IsEffectivelyVisible
            && (part.Name == name || part.Classes.Contains(name) || (part.TemplatedParent as Control)?.Name == name));
        WindowInput.Click(shell.Window, box);
        box.SelectAll();
        var before = box.Text;

        // Every character the box ends a line at. The last three are control characters, which no field takes.
        foreach (var (end, note) in new[]
        {
            ("\n", Strings.ThisFieldKeepsOneLine), ("\u2028", Strings.ThisFieldKeepsOneLine), ("\u2029", Strings.ThisFieldKeepsOneLine),
            ("\u0085", SecretField.NoteFor(PasteOutcome.Refused)), ("\v", SecretField.NoteFor(PasteOutcome.Refused)), ("\f", SecretField.NoteFor(PasteOutcome.Refused)),
        })
        {
            await Paste(shell, $"first line{end}second line");
            Assert.Equal((before, true), (box.Text, Says(shell, note)));
        }

        await Paste(shell, "one line\u2028");
        Assert.Equal("one line", box.Text);
        box.SelectAll();
        await Paste(shell, "one line\r\n");
        Assert.Equal("one line", box.Text);
        Assert.False(Says(shell, Strings.ThisFieldKeepsOneLine), "the note stayed after the box took a line");
    });

    [Fact]
    public Task A_lock_leaves_no_line_places_in_a_closed_editor() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-closed-editor-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        items.NewItem!.Password.Replace(_key);
        shell.Settle();
        var password = shell.Named<MaskedInput>("NewEntryPassword");
        shell.Tap(password.Eye!);
        shell.Settle();
        Assert.True(password.Editor!.HasPlacedLines);

        shell.Session.Lock(VaultLockReason.Manual);
        shell.Settle();
        Assert.False(password.Editor.IsAttachedToVisualTree());
        Assert.False(password.Editor.HasPlacedLines, "how many lines the secret had outlived the lock");
    });

    [Fact]
    public Task A_new_items_fields_take_six_lines_and_a_shown_key_keeps_its_lines() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-new-long-");
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.BeginAddCommand.Execute(null);
        var form = items.NewItem!;
        shell.Settle();
        var heights = new Control[] { shell.Named<UsernameBox>("NewEntryUsername"), shell.Named<TextBox>("NewEntryUrl"), shell.Named<MaskedInput>("NewEntryPassword") }
            .Select(part => part.FindAncestorOfType<FieldRow>()!).ToList();
        Assert.All(heights, row => Assert.Equal(_row, row.Bounds.Height, 1));

        (form.Username, form.Url) = (_long, _address);
        form.AddFieldCommand.Press();
        var added = form.CustomFields[^1];
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        added.Secret.Replace(_key);
        shell.Settle();

        foreach (var box in new[] { shell.Named<UsernameBox>("NewEntryUsername").GetVisualDescendants().OfType<TextBox>().First(), shell.Named<TextBox>("NewEntryUrl") })
        {
            Assert.Equal(6 * _line, box.GetVisualDescendants().OfType<ScrollViewer>().First().Viewport.Height, 1);
        }

        var secret = shell.Window.GetVisualDescendants().OfType<MaskedInput>().Single(part => part.IsEffectivelyVisible && ReferenceEquals(part.DataContext, added));
        WindowInput.Reveal(shell.Window, secret);
        Assert.Equal(_line, secret.Editor!.Bounds.Height, 1);
        AssertEyeBesideTheFirstLine();
        shell.Tap(secret.Eye!);
        shell.Settle();
        AssertEyeBesideTheFirstLine();
        Assert.True(secret.Editor.ShowsValue, "the shown key is not drawn in its lines");
        Assert.Equal(6 * _line, secret.Editor.Bounds.Height, 1);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");

        WindowInput.Deactivate(shell.Window);
        shell.Settle();
        Assert.False(secret.Editor.ShowsValue);
        Assert.Equal(_line, secret.Editor.Bounds.Height, 1);

        void AssertEyeBesideTheFirstLine()
        {
            Assert.Equal(new Size(24, 24), secret.Eye!.Bounds.Size);
            Assert.Equal(_line / 2, secret.Eye.TranslatePoint(new Point(0, 12), secret.Editor!)!.Value.Y, 1);
        }
    });

    [Fact]
    public Task Item_history_and_Trash_show_and_select_a_long_value_whole() => HeadlessSession.On(() =>
    {
        using var shell = Long();
        var detail = shell.OpenPane();
        Check("the item", _long, _address, _long);

        using (var read = shell.Session.Read())
        {
            Assert.Equal(ItemEditOutcome.Edited, read.Vault!.EditItem(_item, new ItemEdit { Username = "short", Url = "short", Password = "short" }).Outcome);
        }

        detail.ReadAgain();
        detail.History.ToggleCommand.Press();
        detail.History.Selected = detail.History.Rows[0];
        shell.Settle();
        Check("history", _long, _address);
        var old = shell.Named<RevealedValue>("RevisionPassword").FindAncestorOfType<FoldedLines>()!;
        Assert.Equal(Start(shell.Named<SelectableValueText>("RevisionUsername")), Start(shell.Named<RevealedValue>("RevisionPassword")));
        Reveal(shell, old);
        Assert.Equal(6 * _line, Shown(old), 1);
        shell.Tap(Link(old));
        Assert.All(["RevisionUsername", "RevisionUrl"], name => Assert.True(Shown(shell.Named<SelectableValueText>(name).FindAncestorOfType<FoldedLines>()!) > 12 * _line));

        Assert.IsType<EntriesViewModel>(shell.Shell.Content).DeleteCommand.Press();
        shell.Settle();
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = trash.Rows[0];
        shell.Settle();
        Check("Trash", _long);

        double Start(Control value) => value.TranslatePoint(default, shell.Window)!.Value.X;

        void Check(string where, params string[] values)
        {
            foreach (var value in values)
            {
                var text = shell.Window.GetVisualDescendants().OfType<SelectableValueText>().FirstOrDefault(part => part.IsEffectivelyVisible && part.Text == value);
                Assert.True(text is not null, $"{where} cuts a long value");
                text.SelectAll();
                Assert.Equal(value, text.SelectedText);
                text.ClearSelection();
            }
        }
    });

    [Fact]
    public Task A_received_share_shows_a_long_value_whole_and_folds_it() => HeadlessSession.On(() =>
    {
        using var server = new FakeShareServer();
        var sent = ShareCrypto.Seal(new SharePayload("deploy", [new ShareField("username", _long, FieldType.Text), new ShareField("url", "https://example.com/", FieldType.Url), new ShareField("Signing key", _key, FieldType.Secret)], server.Now), ReadOnlySpan<char>.Empty);
        var id = System.Buffers.Text.Base64Url.EncodeToString(new byte[16]);
        server.Shares[id] = new FakeShareServer.Share(sent.Envelope, 1, server.Now.AddDays(1), new string('0', 64), null);
        Assert.True(ShareAddress.TryRead(ShareLink.Format(ShareEndpoint.Default, id, sent.Key), out var address));
        using var shell = new RenderedShell("keypaste-received-long-", shareTransport: server);
        shell.Shell.OpenReceived(address);
        Finish(shell.Shell.ReceivedOpening!);
        Finish(shell.Shell.Received!.OpenCommand.PressAsync());
        shell.Settle();
        var view = shell.Window.GetVisualDescendants().OfType<ReceiveShareView>().Single();
        var text = view.GetVisualDescendants().OfType<SelectableValueText>().Single(part => part.IsEffectivelyVisible && part.Text == _long);
        var (folded, key) = (text.FindAncestorOfType<FoldedLines>()!, view.GetVisualDescendants().OfType<RevealedValue>().Single(part => part.IsEffectivelyVisible).FindAncestorOfType<FoldedLines>()!);
        Assert.Equal(6 * _line, Shown(folded), 1);
        var (card, inset) = (view.GetVisualDescendants().OfType<BoxedTable>().Single(table => table.IsEffectivelyVisible), Token.Of<Thickness>("KpSheetsPlainRowPad"));
        Assert.All(card.GetVisualDescendants().OfType<FieldRow>(), row => Assert.Equal(inset.Left, row.GetVisualDescendants().OfType<TextBlock>().Single(part => part.Name == "Label").TranslatePoint(default, card)!.Value.X));
        shell.Tap(Link(folded));
        Assert.True(Shown(folded) > 12 * _line);
        Assert.Equal(_line, Shown(key), 1);
        Reveal(shell, key);
        Assert.Equal(Token.Of<FontFamily>("KpMono"), Drawn(key).RenderedFontFamily);
        Assert.Equal(42 * _line, Shown(key), 1);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");
    });

    /// <summary>Only the first line stops before the buttons; what is selected, clicked and drawn agrees on both widths.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task Lines_run_to_the_rows_end_under_the_buttons_beside_the_first(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = Long(vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Notes = _long }).Outcome));
        (shell.Window.Width, shell.Window.Height) = (width, height);
        shell.OpenPane();

        foreach (var name in new[] { "UsernameRow", "UrlRow", "Job", "NotesRow" })
        {
            var folded = Fold(shell, name);
            WindowInput.Reveal(shell.Window, folded);
            var text = folded.GetVisualDescendants().OfType<SelectableValueText>().Single(part => part.IsVisible);
            var buttons = folded.FindAncestorOfType<CopyableValue>()!.CopyButton.FindAncestorOfType<HoverActions>()!;
            var row = folded.FindAncestorOfType<FieldRow>()!;
            var stop = buttons.TranslatePoint(default, text)!.Value.X;
            var lines = text.TextLayout.TextLines;
            Assert.Equal(row.Bounds.Width, folded.TranslatePoint(new Point(folded.Bounds.Width, 0), row)!.Value.X, 1.0);
            Assert.True(lines[0].Width <= stop - 16, "the first line runs into the buttons");
            Assert.Equal(stop - 16, folded.Bounds.Width - FieldCell.GetBesideFirstLine(text), 1.0);
            Assert.True(lines[1].Width > stop, "the second line stops before the row's end");

            var (first, second) = (lines[0].Length, lines[1].Length);
            Drag(shell, text, new Point(1, _line / 2), new Point(stop + 8, 1.5 * _line));
            Assert.Equal(text.Text![..text.SelectionEnd], text.SelectedText);
            Assert.InRange(text.SelectionEnd, first + 1, first + second);
            Assert.Equal(stop + 8, text.TextLayout.HitTestTextPosition(text.SelectionEnd).X, 10.0);
            var plain = Pixels(shell, text, new Point(stop - 3, 1), new Point(stop + 4, _line + 1), new Point(stop + 40, _line + 1));
            text.ClearSelection();
            shell.Settle();
            var bare = Pixels(shell, text, new Point(stop - 3, 1), new Point(stop + 4, _line + 1), new Point(stop + 40, _line + 1));
            Assert.Equal((true, false, true), (plain[0] == bare[0], plain[1] == bare[1], plain[2] == bare[2]));

            folded.IsOpen = true;
            shell.Settle();
            lines = text.TextLayout.TextLines;
            Assert.True(lines[^1].FirstTextSourceIndex + lines[^1].Length >= text.Text!.Length, "the end of the value is missing");
            Assert.Equal(lines.Count * _line, Shown(folded), 1);
            folded.IsOpen = false;
            shell.Settle();
        }
    });

    /// <summary>A value that reaches the buttons but not the row's end takes a second line, and one that ends before them stays on its own.</summary>
    [Theory]
    [InlineData("short", 1)]
    [InlineData("deploy-robot-for-the-billing-service-europe@accounts.example.com", 2)]
    [InlineData("deploy-robot-for-the-billing-service+production-europe-west@accounts.northwind.example.com", 2)]
    [InlineData("https://accounts.example.com/oauth/v2/clients/europe/authorize?client_id=8841&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcallback&scope=projects", 4)]
    [InlineData("a first line that reaches the buttons and ends oauth-authorize?client_id=8841&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcallback", 4)]
    public Task Every_character_of_a_value_is_drawn(string value, int lines) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-every-character-", vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Username = value }).Outcome));
        shell.OpenPane();
        var folded = Fold(shell, "UsernameRow");
        var text = folded.GetVisualDescendants().OfType<SelectableValueText>().Single();
        Assert.Equal((lines, lines * _line), (text.TextLayout.TextLines.Count, Math.Round(Shown(folded))));
        Assert.True(shell.Frame() is var frame && text.TextLayout.TextLines.All(line => frame.Shows(value.Substring(line.FirstTextSourceIndex, Math.Min(line.Length, value.Length - line.FirstTextSourceIndex)), TextStyle.Of(text), frame.Everywhere)), "a line is not drawn");

        // Each line's start changes fill once it is selected, near its top, in its middle left of the first character, and near its foot.
        var starts = Enumerable.Range(0, lines).SelectMany(line => new[] { 2, 9, 16 }.Select(down => new Point(0.5, (line * _line) + down))).ToArray();
        var bare = Pixels(shell, text, starts);
        text.SelectAll();
        shell.Settle();
        Assert.All(Pixels(shell, text, starts).Zip(bare), line => Assert.NotEqual(line.First, line.Second));
    });

    /// <summary>A break after a slash or a hyphen reads as the end of a key's own line, so a secret breaks only where the row ends or its own lines do.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task A_secret_fills_each_line_whatever_it_holds(int width, int height) => HeadlessSession.On(() =>
    {
        var first = string.Concat(Enumerable.Range(10, 5).Select(at => $"{Run(at)}/+{Run(at + 1)}-/{Run(at + 2)}+="));
        var second = string.Concat(Enumerable.Range(20, 2).Select(at => $"{at}={Run(at)}-/ {Run(at + 1)}"));
        using var shell = new RenderedShell("keypaste-secret-fills-", vault => Assert.True(vault.AddField(_item, new FieldWrite("Signing key", first + "\n" + second, Type: FieldType.Secret))));
        (shell.Window.Width, shell.Window.Height) = (width, height);
        var detail = shell.OpenPane();
        var key = Fold(shell, "Signing key");
        WindowInput.Reveal(shell.Window, key);
        Reveal(shell, key);

        if (Link(key).IsEffectivelyVisible)
        {
            shell.Tap(Link(key));
        }

        var read = Drawn(key);
        Fills(TextStyle.Of(read) with { Typeface = new Typeface(read.RenderedFontFamily), Size = read.RenderedFontSize }, read.Bounds.Width, FieldCell.GetBesideFirstLine(read), Shown(key));

        detail.EditCommand.Press();
        shell.Settle();
        var editor = EditedRow(shell, "Signing key").GetVisualDescendants().OfType<SecretEditor>().Single(part => part.IsEffectivelyVisible);
        WindowInput.Reveal(shell.Window, editor);
        shell.Tap(editor);
        Assert.True(editor.ShowsValue);
        var line = Fills(TextStyle.Of(editor), editor.Bounds.Width - editor.BarRoom, 0, null);

        // Clicks and selection read the same lines as the drawing.
        Drag(shell, editor, new Point(0, _line / 2), new Point(0, _line * 1.5));
        Assert.Equal((0, line), (editor.SelectionStart, editor.SelectionLength));

        // Marks that touch, far apart, as in a key: a line that broke between two would stand half empty.
        static string Run(int from) => string.Concat(Enumerable.Range(0, 26).Select(at => (char)('a' + (((at * 7) + from) % 26))));

        int Fills(TextStyle style, double room, double beside, double? shown)
        {
            using var one = new Avalonia.Media.TextFormatting.TextLayout(new string('0', 100), style.Typeface, style.Size, null);
            var step = one.WidthIncludingTrailingWhitespace / 100;
            var (whole, start) = ((int)((room + 0.01) / step), (int)((room - beside + 0.01) / step));
            List<string> lines = [first[..start], .. first[start..].Chunk(whole).Select(part => new string(part)), .. second.Chunk(whole).Select(part => new string(part))];
            Assert.True(lines.Count > 4);
            Assert.True(shown is null || Math.Abs(shown.Value - (lines.Count * _line)) < 1, $"{shown / _line} lines, not {lines.Count}");
            var frame = shell.Frame();
            Assert.All(lines.Take(4), text => Assert.True(frame.Shows(text, style, frame.Everywhere), $"{text} is not one line"));
            return start;
        }
    });

    /// <summary>The lines hold every character once, in order and within the row, and never split one drawn from several.</summary>
    [Theory]
    [InlineData("ab/+cd", 1, 1)]
    [InlineData("a👩‍👩‍👧b🇪🇸ce\u0301d/+漢字-/x", 9, 0)]
    [InlineData("line/+one\r\n\r\nline-/two\n", 30, 0)]
    [InlineData("abc/+שלום-/123 مرحبا/+def", 60, 0)]
    [InlineData("a\rlong/+line\fand/+another\u0085then/+more\u2028last/+one", 30, 0)]
    [InlineData("aB3/+", 200, 1000)]
    public Task A_filled_secrets_lines_hold_it_whole(string part, int room, int times) => HeadlessSession.On(() =>
    {
        var value = string.Concat(Enumerable.Repeat(part, Math.Max(1, times)));
        using var text = new LineStyle(Token.Of<FontFamily>("KpMono"), 13, _line, Brushes.White, Brushes.Blue, Brushes.Red, Fills: true).Layout(value, room, 0);
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(value).Append(value.Length).ToHashSet();
        var at = 0;

        foreach (var line in text.TextLines)
        {
            Assert.Equal(at, line.FirstTextSourceIndex);
            Assert.Contains(at, starts);
            Assert.True(line.Width <= room + 0.1 || new System.Globalization.StringInfo(value.Substring(at, line.Length)).LengthInTextElements == 1, $"the line at {at} is {line.Width} wide in {room}");
            at += line.Length;
        }

        Assert.Equal(value.Length, at);
    });

    /// <summary>Nothing about a row's buttons, the pointer, the keyboard or a copy, moves a line of its value.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(1000)]
    [InlineData(720)]
    public Task A_shown_values_lines_stay_put_while_its_buttons_come_and_go(int width) => HeadlessSession.On(() =>
    {
        using var shell = Long();
        shell.Window.Width = width;
        shell.OpenPane();
        var key = Fold(shell, "Signing key");
        Reveal(shell, key);
        var (cell, row) = (key.FindAncestorOfType<CopyableValue>()!, key.FindAncestorOfType<FieldRow>()!);
        var username = Fold(shell, "UsernameRow").GetVisualDescendants().OfType<SelectableValueText>().Single();
        WindowInput.Leave(shell.Window);
        shell.Settle();
        var before = Lines();
        Assert.True(before.Room > 0);

        WindowInput.Hover(shell.Window, cell);
        shell.Settle();
        Assert.Equal(before, Lines());

        row.Focus(NavigationMethod.Tab);
        shell.Settle();
        Assert.True(cell.KeyHints);
        Assert.Equal(before, Lines());

        shell.Tap(cell.CopyButton);
        shell.Settle();
        Assert.True(cell.ShowsCheck);
        Assert.Equal(before, Lines());

        (double Room, double Height, string Starts) Lines() =>
            (FieldCell.GetBesideFirstLine(Drawn(key)), Shown(key), string.Join(' ', username.TextLayout.TextLines.Select(line => line.FirstTextSourceIndex)));
    });

    /// <summary>The keys a row's buttons say take room, so a secret near the room kept for one shows no part of itself elsewhere for them.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task A_shown_secret_keeps_its_lines_and_size_as_the_keyboard_comes_to_its_row(int width) => HeadlessSession.On(() =>
    {
        foreach (var length in new[] { 20, 21, 22, 25, 27, 28, 31, 32, 36, 60 })
        {
            using var shell = new RenderedShell("keypaste-secret-keys-", vault => Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Password = new string('m', length) }).Outcome));
            shell.Window.Width = width;
            shell.OpenPane();
            var password = Fold(shell, "PasswordRow");
            Reveal(shell, password);
            var (cell, row, drawn) = (password.FindAncestorOfType<CopyableValue>()!, password.FindAncestorOfType<FieldRow>()!, Drawn(password));
            shell.Window.FocusManager!.Focus(null);
            WindowInput.Hover(shell.Window, cell);
            shell.Settle();
            Assert.False(cell.KeyHints);
            var before = (Shown(password), drawn.RenderedFontSize);

            row.Focus(NavigationMethod.Tab);
            shell.Settle();
            Assert.True(cell.KeyHints);
            Assert.True(before == (Shown(password), drawn.RenderedFontSize), $"{length} characters: {before} became {(Shown(password), drawn.RenderedFontSize)}");
        }
    });

    private static void Finish(Task task) =>
        Eventually.Holds(() => { RenderedShell.Drain(); return task.IsCompletedSuccessfully; }, TimeSpan.FromSeconds(30), "the share did not open");

    private static void Drag(RenderedShell shell, Control text, Point from, Point to)
    {
        shell.Window.MouseDown(text.TranslatePoint(from, shell.Window)!.Value, MouseButton.Left);
        shell.Window.MouseMove(text.TranslatePoint(to, shell.Window)!.Value, RawInputModifiers.LeftMouseButton);
        shell.Window.MouseUp(text.TranslatePoint(to, shell.Window)!.Value, MouseButton.Left);
        shell.Settle();
    }

    private static uint[] Pixels(RenderedShell shell, Control text, params Point[] at)
    {
        using var frame = shell.Window.CaptureRenderedFrame()!;
        var scale = shell.Window.RenderScaling;
        var places = at.Select(point => text.TranslatePoint(point, shell.Window)!.Value * scale).ToList();
        return FramePixels.Read(frame, pixels =>
        {
            var read = new uint[places.Count];

            for (var i = 0; i < read.Length; i++)
            {
                read[i] = System.Runtime.InteropServices.MemoryMarshal.Read<uint>(pixels.Row((int)places[i].Y).Slice(4 * (int)places[i].X, 4));
            }

            return read;
        });
    }

    private static async Task Paste(RenderedShell shell, string text)
    {
        await shell.Window.Clipboard!.SetTextAsync(text);
        shell.Clipboard.Plant(text);
        shell.Window.KeyPressQwerty(PhysicalKey.V, Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
        RenderedShell.Drain();
        shell.Settle();
    }

    private static bool Says(RenderedShell shell, string note) => shell.Window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && !block.Classes.Contains("live") && block.Text == note);

    private static void Reveal(RenderedShell shell, FoldedLines hidden)
    {
        var cell = hidden.FindAncestorOfType<CopyableValue>()!;
        WindowInput.Reveal(shell.Window, cell);
        shell.Toggle(cell.FindAncestorOfType<FieldRow>()?.GetVisualDescendants().OfType<RevealButton>().Single(reveal => reveal.IsVisible) ?? cell.RevealToggle);
        shell.Settle();
    }

    private static RevealedValue Drawn(FoldedLines hidden) => hidden.GetVisualDescendants().OfType<RevealedValue>().Single();

    private static double Shown(FoldedLines folded) => folded.GetVisualDescendants().OfType<FoldedLinesArea>().Single().Bounds.Height;

    private static ShowAllButton Link(FoldedLines folded) => folded.GetVisualDescendants().OfType<ShowAllButton>().Single();

    private static FoldedLines Fold(RenderedShell shell, string row) =>
        Fold(row.EndsWith("Row", StringComparison.Ordinal) ? shell.Named<FieldRow>(row) : ItemEditTests.FieldRowOf(shell, row));

    private static FoldedLines Fold(FieldRow row) => row.GetVisualDescendants().OfType<FoldedLines>().Single();

    private static FieldRow EditedRow(RenderedShell shell, string field) =>
        shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.IsEffectivelyVisible && row.DataContext is EditedFieldRow { OpenedName: var name } && name == field);

    private static RenderedShell Long(Action<Vault>? then = null) => new("keypaste-long-values-", vault =>
    {
        Assert.True(vault.AddField(_item, new FieldWrite("Job", _long, Type: FieldType.Text)));
        Assert.True(vault.AddField(_item, new FieldWrite("Signing key", _key, Type: FieldType.Secret)));
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Username = _long, Url = _address, Password = _long }).Outcome);
        then?.Invoke(vault);
    });
}
