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
        using var shell = Long();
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
        var (keyRow, region) = (EditedRow(shell, "Signing key"), EditedRow(shell, "Region"));
        Assert.Equal(Level<FieldTypeChip>(region), Level<FieldTypeChip>(keyRow));
        Assert.Equal(Level<HoverActions>(region), Level<HoverActions>(keyRow));
        var password = shell.Named<SecretEditor>("ReplacementPassword");
        Assert.Equal(6 * _line, password.Bounds.Height, 1);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");

        static double Level<T>(FieldRow row) where T : Control
        {
            var part = row.GetVisualDescendants().OfType<T>().First(part => part.IsEffectivelyVisible).GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible);
            return Math.Round(part.TranslatePoint(new Point(0, part.Bounds.Height / 2), row)!.Value.Y, 1);
        }

        static TextBox Boxes(FieldRow row) => row.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible && !box.Classes.Contains("field-name"));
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
        var (card, inset) = (view.GetVisualDescendants().OfType<BoxedTable>().Single(table => table.IsEffectivelyVisible), Token.Of<Thickness>("KpBoxedRowInset"));
        Assert.All(card.GetVisualDescendants().OfType<FieldRow>(), row => Assert.Equal(inset.Left, row.GetVisualDescendants().OfType<TextBlock>().Single(part => part.Name == "Label").TranslatePoint(default, card)!.Value.X));
        shell.Tap(Link(folded));
        Assert.True(Shown(folded) > 12 * _line);
        Assert.Equal(_line, Shown(key), 1);
        Reveal(shell, key);
        Assert.Equal(Token.Of<FontFamily>("KpMono"), Drawn(key).RenderedFontFamily);
        Assert.Equal(42 * _line, Shown(key), 1);
        AutomationSurface.AssertNothingExposes(shell.Window, "SENTINELKEYLINE");
    });

    private static void Finish(Task task) =>
        Eventually.Holds(() => { RenderedShell.Drain(); return task.IsCompletedSuccessfully; }, TimeSpan.FromSeconds(30), "the share did not open");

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
        shell.Toggle(cell.RevealToggle);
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
