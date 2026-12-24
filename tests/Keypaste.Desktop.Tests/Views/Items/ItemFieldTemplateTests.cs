using Avalonia;
using Avalonia.Automation;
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
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class ItemFieldTemplateTests
{
    private const string _password = "SENTINEL-STANDARD-90f5";
    private const string _custom = "SENTINEL-CUSTOM-2aed";
    private const string _note = "SENTINEL-NOTE-142e";
    private const string _otherNote = "SENTINEL-SECOND-NOTE-92c3";
    private const string _changed = "SENTINEL-CHANGED-1d77";

    [Fact]
    public Task Built_in_and_named_fields_take_the_same_typed_cell_and_only_their_own_actions() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-field-types-", Seed);
        var detail = Open(shell).Detail!;
        foreach (var (standard, named, type) in new[]
        {
            ("UsernameRow", "Alias", FieldType.Text),
            ("PasswordRow", "Token", FieldType.Secret),
            ("UrlRow", "Endpoint", FieldType.Url),
            ("NotesRow", "Steps", FieldType.Note),
        })
        {
            var fixedRow = shell.Named<FieldRow>(standard);
            var other = ItemEditTests.FieldRowOf(shell, named);
            var builtIn = Assert.IsType<BuiltInField>(fixedRow.DataContext);
            var custom = Assert.IsType<EntryFieldRow>(other.DataContext);
            Assert.Equal(type, builtIn.Type);
            Assert.Equal(type, custom.Type);
            Assert.Null(RowKeys.GetDelete(fixedRow));
            Assert.Same(custom, RowKeys.GetPart(other));
            Assert.Same(detail.DeleteFieldCommand, RowKeys.GetDelete(other));
            Assert.Equal($"CopyField:{named}", AutomationProperties.GetAutomationId(Copy(other)));

            foreach (var row in new[] { fixedRow, other })
            {
                var cell = Copy(row);
                var target = cell.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext).First(AppCommands.HasContextMenu);
                Assert.Same(row == other ? custom : type == FieldType.Note ? builtIn : detail, target);
                Assert.Equal(row.Label, cell.Subject);
                Assert.Equal(row.Label, ControlAutomationPeer.CreatePeerForElement(row).GetName());
                var hasReveal = type == FieldType.Secret;
                Assert.Equal(hasReveal, cell.Masked);
                Assert.Equal(cell.Masked, cell.RevealToggle.IsVisible);
                Assert.Equal(type == FieldType.Url, cell.OpenButton.IsVisible);
                Assert.Same(detail.EditCommand, RowKeys.GetEdit(row));
                if (type == FieldType.Note)
                {
                    var text = Assert.Single(cell.GetVisualDescendants().OfType<SelectableValueText>());
                    Assert.True(text.IsEffectivelyVisible && text.Text == (row == other ? _otherNote : _note));
                    var drawn = Assert.Single(cell.GetVisualDescendants().OfType<RevealedValue>());
                    Assert.False(drawn.IsEffectivelyVisible);
                    Assert.Null(drawn.Source);
                }
                else if (type == FieldType.Secret)
                {
                    var hidden = Assert.IsType<RevealedValue>(cell.Content);
                    Assert.False(hidden.WrapsShownValue);
                    Assert.Equal(new string('•', 12), hidden.Rendered);
                    Assert.Empty(cell.GetVisualDescendants().OfType<SelectableTextBlock>());
                    Assert.Same(hidden, cell.RevealToggle.Target);
                    Assert.NotNull(hidden.Source);
                }
                else
                {
                    Assert.IsType<SelectableValueText>(cell.Content);
                    Assert.Empty(cell.GetVisualDescendants().OfType<RevealedValue>());
                }
            }
        }

        var protectedText = Copy(ItemEditTests.FieldRowOf(shell, "Protected text"));
        Assert.True(protectedText.Masked);
        Assert.IsType<RevealedValue>(protectedText.Content);
        Assert.Empty(protectedText.GetVisualDescendants().OfType<SelectableTextBlock>());
        Assert.Same(detail.CopyUsernameCommand, shell.Named<CopyableValue>("CopyUsername").Command);
        Assert.Same(detail.CopyPasswordCommand, shell.Named<CopyableValue>("CopyPasswordValue").Command);
        Assert.Same(detail.CopyUrlCommand, shell.Named<CopyableValue>("CopyUrl").Command);
        Assert.Same(detail.CopyNotesCommand, shell.Named<CopyableValue>("CopyNotes").Command);
        Assert.Same(detail.OpenUrlCommand, shell.Named<CopyableValue>("CopyUrl").CommandClick);
        Assert.Equal(_note, shell.Named<SelectableTextBlock>("PlainNotesText").Text);
        Assert.Same(detail, shell.Named<RevealedValue>("CurrentPassword").Source);
        var date = Copy(ItemEditTests.FieldRowOf(shell, "Review date"));
        Assert.Equal(FieldType.Date, Assert.IsType<EntryFieldRow>(date.DataContext).Type);
        Assert.Equal(AppClock.Start.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture), Assert.IsType<SelectableValueText>(date.Content).Text);
        Assert.Null(date.CommandClick);
        Assert.False(date.RevealToggle.IsVisible);
        AssertPrivate(shell);
    });

    [Fact]
    public Task A_row_reused_for_another_item_hides_the_old_secret_and_targets_only_the_new_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-recycled-fields-", Seed);
        var entries = Open(shell);
        var before = entries.Detail!;
        var first = shell.Named<RevealedValue>("CurrentPassword");
        shell.Toggle(shell.ToggleOf(first));
        Assert.True(first.IsRevealed);
        AssertPrivate(shell);

        var custom = Assert.IsType<RevealedValue>(Copy(ItemEditTests.FieldRowOf(shell, "Token")).Content);
        shell.Toggle(shell.ToggleOf(custom));
        Assert.False(first.IsRevealed);
        Assert.True(custom.IsRevealed);
        AssertPrivate(shell);

        entries.Selected = entries.Rows.Single(row => row.Title == "Second");
        shell.Settle();
        Assert.NotSame(before, entries.Detail);
        Assert.False(custom.IsRevealed);
        Assert.Null(RevealedValue.Shown);
        var second = shell.Named<RevealedValue>("CurrentPassword");
        Assert.Same(entries.Detail, second.Source);
        Assert.False(second.IsRevealed);
        Assert.Same(entries.Detail!.CopyPasswordCommand, shell.Named<CopyableValue>("CopyPasswordValue").Command);
        var text = Copy(ItemEditTests.FieldRowOf(shell, "Token"));
        Assert.Equal("ordinary text", Assert.IsType<SelectableValueText>(text.Content).Text);
        Assert.False(text.RevealToggle.IsVisible);
        Assert.False(text.OpenButton.IsVisible);
        AssertPrivate(shell);

        var password = shell.Named<FieldRow>("PasswordRow");
        Assert.True(password.Focus(NavigationMethod.Tab));
        Return(shell);
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.Content == _changed; }, TimeSpan.FromSeconds(5), "the new password was not copied");
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.False(entries.Detail.IsEditing);
        Return(shell);
        Assert.True(entries.Detail.IsEditing);
        var editor = shell.Named<SecretEditor>("ReplacementPassword");
        Assert.True(editor.IsFocused);
        Assert.True(editor.ShowsValue);
        Assert.False(second.IsRevealed);
        AssertPrivate(shell);

        WindowInput.Deactivate(shell.Window);
        Assert.False(editor.ShowsValue);
        Assert.True(entries.Detail.IsEditing);
        AssertPrivate(shell);
        var held = entries.Detail.NewPassword;
        shell.PressLock();
        Assert.True(held.IsZeroed);
        Assert.Null(RevealedValue.Shown);
        AssertPrivate(shell);
    });

    [Fact]
    public Task A_wrong_type_does_not_inherit_a_previous_copy_open_or_reveal_target() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-wrong-field-type-", Seed);
        var detail = Open(shell).Detail!;
        var view = shell.Window.GetVisualDescendants().OfType<EntriesView>().Single();
        var template = Assert.IsType<ItemFieldTemplate>(view.Resources["ItemFieldRow"]);
        var password = shell.Named<FieldRow>("PasswordRow");
        Assert.False(template.Match(detail));
        Assert.Null(template.Build(detail, password));
        Assert.Null(template.Build(null, password));
        Assert.Same(password, template.Build(detail.PasswordField, password));
        Assert.NotSame(password, template.Build(detail.UsernameField, password));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BuiltInField(detail, NewItemField.Tags));
        using var file = new EntryFieldRow(detail, new EntryField("Token", true, false) { Type = FieldType.File });
        var filePanel = Assert.IsType<Grid>(template.Build(file, password));
        Assert.NotSame(password, Assert.Single(filePanel.Children.OfType<FieldRow>()));
        using var disguised = new EntryFieldRow(detail, new EntryField("Token", true, false) { Type = FieldType.Text });
        Assert.Equal(FieldType.Secret, disguised.Type);
        Assert.Empty(disguised.DisplayValue);
        var named = Assert.IsType<Grid>(template.Build(disguised, password));
        var row = Assert.Single(named.Children.OfType<FieldRow>());
        Assert.Empty(named.Children.OfType<BoxedTable>());
        Assert.NotSame(password, row);

        var refused = Assert.IsType<EntryFieldRow>(ItemEditTests.FieldRowOf(shell, "Authenticator").DataContext);
        Assert.Null(refused.Code);
        Assert.NotNull(refused.CodeProblem);
        foreach (var name in new[] { "Certificate", "Key material", "Authenticator", "Approval", "Sign in", "Linked text" })
        {
            var special = ItemEditTests.FieldRowOf(shell, name);
            Assert.Empty(special.GetVisualDescendants().OfType<CopyableValue>());
            Assert.Empty(special.GetVisualDescendants().OfType<SelectableTextBlock>());
            Assert.Empty(special.GetVisualDescendants().OfType<RevealedValue>());
            Assert.False(Assert.IsType<EntryFieldRow>(special.DataContext).CopyValueCommand.CanExecute(null));
        }

        var link = ItemEditTests.FieldRowOf(shell, "Linked text");
        var go = link.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "GoToSource");
        Assert.Same(Assert.IsType<EntryFieldRow>(link.DataContext).GoToSourceCommand, go.Command);
        Assert.True(go.IsEffectivelyEnabled);
        var check = Assert.Single(ItemEditTests.FieldRowOf(shell, "Approval").GetVisualDescendants().OfType<CheckBox>());
        Assert.Same(Assert.IsType<EntryFieldRow>(check.DataContext).ToggleCommand, check.Command);
        var passkey = ItemEditTests.FieldRowOf(shell, "Sign in");
        Assert.Equal(Strings.FieldTypePasskey, passkey.Label);
        Assert.Empty(passkey.GetVisualDescendants().OfType<Button>());

        var mail = Copy(ItemEditTests.FieldRowOf(shell, "Contact"));
        Assert.Equal(Strings.Write, mail.ClickVerb);
        Assert.Same(Assert.IsType<EntryFieldRow>(mail.DataContext).WriteCommand, mail.CommandClick);
        AssertPrivate(shell);
    });

    [Fact]
    public Task A_named_file_keeps_its_mask_and_copy_edit_and_type_actions_separate_from_attachments() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-named-file-", vault =>
        {
            Seed(vault);
            vault.SetFields(new EntryName(string.Empty, "First"), [new FieldWrite("Export", _custom, Type: FieldType.File)]);
        });
        var detail = Open(shell).Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "Export");
        var field = Assert.IsType<EntryFieldRow>(row.DataContext);
        Assert.Empty(detail.Attachments.Rows);
        Assert.Equal("Export", row.Label);
        Assert.Null(field.Value);
        var cell = Copy(row);
        var hidden = Assert.IsType<RevealedValue>(cell.Content);
        Assert.Null(hidden.Source);
        Assert.Null(cell.RevealToggle.Target);
        Assert.False(cell.RevealToggle.IsVisible);
        Assert.False(cell.OpenButton.IsVisible);
        Assert.Empty(cell.GetVisualDescendants().OfType<SelectableTextBlock>());
        hidden.ToggleReveal();
        Assert.False(hidden.IsRevealed);
        Assert.Equal(new string('•', 12), hidden.Rendered);
        AssertPrivate(shell);

        Assert.True(row.Focus(NavigationMethod.Tab));
        Return(shell);
        Eventually.Holds(() => { RenderedShell.Drain(); return shell.Clipboard.Content == _custom; }, TimeSpan.FromSeconds(5), "the named file was not copied");
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.Same(detail.EditCommand, RowKeys.GetEdit(row));
        field.TypeAndRulesCommand.Execute(null);
        var secret = detail.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Secret);
        Assert.True(secret.IsOffered && secret.Command.CanExecute(secret));
        secret.Command.Execute(secret);
        Eventually.Holds(() =>
        {
            shell.Settle();
            return detail.ListedFields.Any(item => item.Name == "Export" && item.Type == FieldType.Secret);
        }, TimeSpan.FromSeconds(5), "the new type was not saved");
        var changed = ItemEditTests.FieldRowOf(shell, "Export");
        Assert.True(Copy(changed).RevealToggle.IsVisible);
        Assert.True(RowKeys.Begin(changed));
        shell.Settle();
        Assert.True(detail.IsEditing);
        AssertPrivate(shell);
    });

    [Fact]
    public Task Changing_text_to_File_keeps_its_value_through_copy_rename_and_another_type_change() => HeadlessSession.On(async () =>
    {
        const string text = "sample report";
        var item = new EntryName(string.Empty, "First");
        using var shell = new RenderedShell("keypaste-file-rename-", vault => vault.CreateEntry(
            new VaultEntry { Title = item.Title, Kind = ItemKind.Login },
            [new FieldWrite("Export", text, Protect: false, Type: FieldType.Text)],
            []));
        var detail = Open(shell).Detail!;
        Assert.Equal(FieldType.Text, detail.ListedFields.Single().Type);
        ChangeType("Export", FieldType.File);

        var row = ItemEditTests.FieldRowOf(shell, "Export");
        var cell = Copy(row);
        Assert.Equal(new string('•', 12), Assert.IsType<RevealedValue>(cell.Content).Rendered);
        cell.Copy();
        shell.Settle();
        Assert.True(shell.Clipboard.Content == text);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(cell.ShowsCheck);
        Assert.Empty(detail.Attachments.Rows);
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.True(RowKeys.Begin(row));
        shell.Settle();

        var draft = Assert.Single(detail.AllEditedFields, field => field.OpenedName == "Export");
        var controls = shell.Window.GetVisualDescendants().OfType<Control>()
            .Where(control => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && ReferenceEquals(control.DataContext, draft))
            .ToList();
        Assert.Contains(controls, control => control.Name == "EditedFieldType");
        Assert.DoesNotContain(controls, control => control.Name is "EditedFieldText" or "EditedFieldValue" or "EditedFieldDate" or "EditedFieldCheck");
        var name = Assert.IsType<TextBox>(controls.Single(control => control.Name == "EditedFieldName"));
        Assert.True(name.Focus(NavigationMethod.Tab));
        name.Text = "Report";
        shell.Settle();
        Assert.True(detail.SaveCommand.CanExecute(null));
        await detail.SaveCommand.ExecuteAsync(null).ConfigureAwait(true);
        shell.Settle();
        Assert.False(detail.IsEditing);
        AssertSaved(FieldType.File);

        ChangeType("Report", FieldType.Secret);
        AssertSaved(FieldType.Secret);
        Assert.True(RowKeys.Begin(ItemEditTests.FieldRowOf(shell, "Report")));
        shell.Settle();
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<SecretEditor>(), editor =>
            editor is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Name: "EditedFieldValue", DataContext: EditedFieldRow { OpenedName: "Report" } });

        void ChangeType(string name, FieldType type)
        {
            detail.ListedFields.Single(field => field.Name == name).TypeAndRulesCommand.Execute(null);
            var option = detail.TypeAndRules!.Menu.Options.Single(choice => choice.Type == type);
            Assert.True(option.IsOffered && option.Command.CanExecute(option));
            option.Command.Execute(option);
            Eventually.Holds(() =>
            {
                shell.Settle();
                return detail.ListedFields.Any(field => field.Name == name && field.Type == type);
            }, TimeSpan.FromSeconds(5), "the new type was not saved");
        }

        void AssertSaved(FieldType type)
        {
            using var saved = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
            Assert.True(saved.ReadField(item, "Report") == text);
            Assert.Equal(type, saved.Fields(item)!.Single(field => field.Name == "Report").Type);
            Assert.Empty(detail.Attachments.Rows);
            AutomationSurface.AssertNothingExposes(shell.Window, text);
        }
    });

    [Fact]
    public Task A_name_error_marks_the_whole_row_and_preserves_the_field_and_caret() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-problem-", Seed);
        var detail = Open(shell).Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "Alias");
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.True(RowKeys.Begin(row));
        shell.Settle();
        var value = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(editor =>
            editor is { IsEffectivelyVisible: true, Name: "EditedFieldText", DataContext: EditedFieldRow { OpenedName: "Alias" } });
        Assert.True(value.IsFocused);
        Assert.Equal(value.FindResource("KpLetterSpacingValue"), value.LetterSpacing);
        var editing = value.FindAncestorOfType<FieldRow>()!;
        var name = Assert.IsType<TextBox>(editing.LabelContent);
        Assert.True(name.Focus(NavigationMethod.Tab));
        shell.Settle();
        var line = editing.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Surface");
        var start = value.TranslatePoint(default, editing);
        var height = editing.Bounds.Height;
        Assert.Equal(editing.FindResource(editing.ActualThemeVariant, "KpEditLine"), line.BoxShadow);

        name.Text = string.Empty;
        shell.Settle();
        var problem = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Classes.Contains("field-problem"));
        Assert.Equal(Assert.IsType<EditedFieldRow>(editing.DataContext).NameProblem, problem.Text);
        Assert.Equal(problem.Text, Announcer.GetSays(problem.FindAncestorOfType<ContentControl>()!));
        Assert.Equal(editing.FindResource(editing.ActualThemeVariant, "KpDangerLine"), line.BoxShadow);
        Assert.Equal(height, editing.Bounds.Height);
        Assert.Equal(start, value.TranslatePoint(default, editing));
        Assert.Equal("Example", value.Text);
        Assert.True(name.IsFocused);
        Assert.True(problem.TranslatePoint(default, editing)!.Value.Y >= height);
        Assert.False(shell.Named<Control>("EntriesError").IsEffectivelyVisible);

        name.Text = "Another alias";
        shell.Settle();
        Assert.Equal(editing.FindResource(editing.ActualThemeVariant, "KpEditLine"), line.BoxShadow);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Classes.Contains("field-problem"));
        detail.CancelCommand.Press();
        shell.Settle();
        Assert.False(detail.IsEditing);
        Assert.True(ItemEditTests.FieldRowOf(shell, "Alias").IsEffectivelyVisible);
    });

    [Fact]
    public Task Empty_fields_leave_no_actions_and_the_password_check_follows_the_same_height_rows() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-empty-item-fields-", Seed);
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var entries = Open(shell);
        entries.Selected = entries.Rows.Single(row => row.Title == "Second");
        shell.Settle();
        var frame = shell.Named<Border>("ItemFields");
        var card = shell.Named<Grid>("SecurityCard");
        Assert.True(card.IsEffectivelyVisible);
        Assert.Equal(frame.FindResource("KpHealthGap"), card.TranslatePoint(default, frame)!.Value.Y - frame.Bounds.Height);
        foreach (var name in new[] { "Username", "Password", "Url" })
        {
            var row = shell.Named<FieldRow>($"{name}Row");
            Assert.True(row.IsEffectivelyVisible);
            Assert.Equal(row.FindResource("KpFieldHeight"), row.Bounds.Height);
        }

        AssertEmptyValue(shell, "Url");
        Assert.False(shell.Named<FieldRow>("NotesRow").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("AddItemNote").IsEffectivelyVisible);
    });

    [Fact]
    public Task A_blank_Note_keeps_its_body_row_without_copy_or_reveal() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-blank-note-row-", vault =>
            vault.CreateEntry(new VaultEntry { Title = "First", Kind = ItemKind.SecureNote }, [], []));
        Open(shell);
        var row = shell.Named<FieldRow>("NotesRow");
        Assert.True(row.IsEffectivelyVisible);
        Assert.Equal(row.FindResource("KpFieldHeight"), row.Bounds.Height);
        AssertEmptyValue(shell, "Notes");
        Assert.False(shell.Named<Button>("AddItemNote").IsEffectivelyVisible);
    });

    private static void AssertEmptyValue(RenderedShell shell, string name)
    {
        var row = shell.Named<FieldRow>($"{name}Row");
        var hidden = Copy(row);
        Assert.True(shell.Named<TextBlock>($"No{name}").IsEffectivelyVisible);
        Assert.False(hidden.IsEffectivelyVisible);
        Assert.Null(hidden.Command);
        Assert.Null(hidden.CommandClick);
        Assert.Null(Assert.IsType<BuiltInField>(row.DataContext).RevealSource);
    }

    private static void Seed(Vault vault)
    {
        vault.CreateEntry(
            new VaultEntry { Title = "Second", Kind = ItemKind.Login, Username = "second", Password = _changed },
            [new FieldWrite("Token", "ordinary text", Protect: false, Type: FieldType.Text)],
            []);
        var source = new EntryName(string.Empty, "Second");
        vault.CreateEntry(
            new VaultEntry { Title = "First", Kind = ItemKind.Login, Username = "example", Password = _password, Url = "https://example.test/", Notes = _note },
            [
                new FieldWrite("Alias", "Example", Protect: false, Type: FieldType.Text),
                new FieldWrite("Protected text", _custom, Protect: true, Type: FieldType.Text),
                new FieldWrite("Token", _custom, Type: FieldType.Secret),
                new FieldWrite("Steps", _otherNote, Type: FieldType.Note),
                new FieldWrite("Endpoint", "https://example.test/service", Protect: false, Type: FieldType.Url),
                new FieldWrite("Review date", AppClock.Start.ToString(FieldTypes.DateFormat, System.Globalization.CultureInfo.InvariantCulture), Protect: false, Type: FieldType.Date),
                new FieldWrite("Contact", "example@example.test", Protect: false, Type: FieldType.Email),
                new FieldWrite("Approval", "false", Protect: false, Type: FieldType.Checkbox),
                new FieldWrite("Key material", _custom, Type: FieldType.PrivateKey),
                new FieldWrite("Sign in", _custom, Type: FieldType.Passkey),
                new FieldWrite("Linked text", FieldReferences.To(source with { Uuid = vault.EntryUuid(source) }, "Token"), Type: FieldType.Reference),
                new FieldWrite("Certificate", _custom, Type: FieldType.Certificate),
                new FieldWrite("Authenticator", "invalid!" + _custom, Type: FieldType.OneTimeCode),
            ],
            []);
    }

    private static EntriesViewModel Open(RenderedShell shell)
    {
        shell.Window.Width = 1380;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "First");
        shell.Settle();
        return entries;
    }

    private static CopyableValue Copy(FieldRow row) => Assert.Single(row.GetVisualDescendants().OfType<CopyableValue>());

    private static void Return(RenderedShell shell)
    {
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
    }

    private static void AssertPrivate(RenderedShell shell)
    {
        Check("automation", AutomationSurface.Of(shell.Window).Select(entry => entry.Text));
        Check("snapshot", ShownText.Runs(shell.Window));
        Check("label", shell.Window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        Check("editor", shell.Window.GetVisualDescendants().OfType<TextBox>().Select(box => box.Text));

        static void Check(string source, IEnumerable<string?> values)
        {
            string[] secrets = [_password, _custom, _changed];
            if (values.Any(value => value is not null && secrets.Any(secret => value.Contains(secret, StringComparison.Ordinal))))
            {
                Assert.Fail($"A fixture secret reached the {source}.");
            }
        }
    }
}
