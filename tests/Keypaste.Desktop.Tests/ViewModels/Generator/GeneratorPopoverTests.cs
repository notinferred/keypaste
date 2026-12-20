using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Generator;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Generator;

/// <summary>
/// A password generated where it goes, or on its own: the popover's Use puts it in the field it is for, a filled one
/// written only by its form's Save with the old value kept in history; each value used or copied is kept in the
/// generator history (THREATS T-71) and the settings it was made by remembered on its item; and from Generate password…
/// it is copied through the clearing clipboard, with nothing generated in the automation tree.
/// </summary>
[Trait("Level", "UI")]
public sealed class GeneratorPopoverTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _checking = new("Banking", "Checking");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-generate-").FullName;
    private readonly string _vaultPath;

    public GeneratorPopoverTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        KeePassInterop.WriteForeignUnchecked(_vaultPath, System.Text.Encoding.UTF8.GetBytes(_master), null, "AES-KDF", "AES-256");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_generated_value_fills_its_field_and_what_is_typed_replaces_it_whole()
    {
        using var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        var recipe = new GeneratorViewModel().Recipe!.Value;
        var replaced = 0;
        field.GeneratedValueReplaced += (_, _) => replaced++;

        field.Type('a');
        field.Generate(recipe);

        Assert.True(field.IsGenerated);
        Assert.Equal(PasswordGenerator.DefaultLength, field.MaskedLength);

        field.Type('x');

        Assert.False(field.IsGenerated);
        Assert.Equal("x", field.Compose());
        Assert.Equal(1, replaced);

        field.Generate(recipe);
        field.Backspace();

        Assert.Equal(0, field.MaskedLength);
        Assert.False(field.IsGenerated);
    }

    [Fact]
    public void Generate_on_the_saved_password_opens_Edit_with_the_generator_and_Save_keeps_the_old_in_history()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = context.Vault.Find(_checking)!.Password;
        var revisions = context.Vault.ReadHistory(_checking)!.Count;

        detail.GeneratePasswordCommand.Execute(null);

        Assert.True(detail.IsEditing);
        Assert.True(detail.NewPassword.Holds(before), "the password's editor did not start from the stored password");
        detail.NewPasswordGenerator!.UseCommand.Press();

        Assert.True(detail.NewPassword.IsGenerated);
        Assert.Equal(PasswordGenerator.DefaultLength, detail.NewPassword.MaskedLength);

        detail.KeepCommand.Press();

        var after = context.Vault.Find(_checking)!.Password;
        Assert.NotEqual(before, after);
        Assert.Equal(PasswordGenerator.DefaultLength, after.Length);
        var history = context.Vault.ReadHistory(_checking)!;
        Assert.Equal(revisions + 1, history.Count);
        Assert.Contains(history, revision => revision.Fields.Password == before);
    }

    [Fact]
    public void Cancel_on_the_saved_passwords_generator_leaves_nothing_for_Save_to_write()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = context.Vault.Find(_checking)!.Password;

        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.CancelCommand.Execute(null);

        Assert.True(detail.IsEditing);
        Assert.False(detail.HasGeneratorPopover);
        Assert.True(detail.NewPassword.Holds(before));

        detail.KeepCommand.Press();

        Assert.Equal(before, context.Vault.Find(_checking)!.Password);
    }

    [Fact]
    public void Applying_the_new_passwords_choices_leaves_a_value_generated_in_another_field_as_it_was()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditPartCommand.Press(ItemParts.Field("PIN"));
        var pin = Edited(detail, "PIN").Value;
        detail.OpenFieldGeneratorCommand.Execute(pin);
        detail.GeneratorPopover!.UseCommand.Press();
        var field = pin.Compose();

        detail.OpenGeneratorCommand.Execute(null);
        var panel = detail.NewPasswordGenerator!;
        panel.Generator.UseWords = true;
        var chosen = panel.Reveal();
        panel.UseCommand.Press();

        Assert.Equal(chosen, detail.NewPassword.Compose());
        Assert.Equal(field, pin.Compose());
        Assert.True(detail.Generator.UseWords);
    }

    [Fact]
    public void Generate_on_a_protected_field_opens_Edit_with_the_generator_on_it_and_writes_on_Save()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var pin = detail.Fields.Single(field => field.Name == "PIN");

        Assert.True(pin.CanGenerate);
        Assert.False(detail.Fields.Single(field => field.Name == "otp").CanGenerate);

        pin.GenerateCommand.Execute(null);

        Assert.True(detail.IsEditing);
        var edited = Edited(detail, "PIN");
        Assert.True(edited.Value.Holds("4321"), "the field's editor did not start from the stored value");
        var panel = detail.GeneratorPopover!;
        Assert.Same(edited.Value, panel.Target);
        panel.Generator.UseWords = true;
        var chosen = panel.Reveal();
        panel.UseCommand.Press();

        Assert.True(edited.Value.IsGenerated);
        Assert.Equal(chosen, edited.Value.Compose());

        detail.KeepCommand.Press();

        var written = context.Vault.ReadField(_checking, "PIN");
        Assert.NotEqual("4321", written);
        Assert.Contains(PasswordGenerator.DefaultSeparator, written!);
    }

    [Fact]
    public void A_generated_field_follows_the_length_chosen()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var pin = detail.Fields.Single(field => field.Name == "PIN");

        pin.GenerateCommand.Execute(null);
        detail.GeneratorPopover!.UseCommand.Press();
        detail.Generator.Length = 32;

        Assert.True(Edited(detail, "PIN").Value.IsGenerated);
        Assert.Equal(32, Edited(detail, "PIN").Value.MaskedLength);
    }

    [Fact]
    public void Choices_the_generator_refuses_empty_a_generated_field_and_its_form_writes_nothing_until_they_change()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var pin = detail.Fields.Single(field => field.Name == "PIN");

        pin.GenerateCommand.Execute(null);
        detail.GeneratorPopover!.UseCommand.Press();
        detail.Generator.Uppercase = false;
        detail.Generator.Lowercase = false;
        detail.Generator.Digits = false;
        detail.Generator.Symbols = false;

        Assert.True(Edited(detail, "PIN").Value.IsGenerated);
        Assert.False(Edited(detail, "PIN").Value.HasValue);

        detail.KeepCommand.Press();

        Assert.True(detail.IsEditing);
        Assert.Equal("4321", context.Vault.ReadField(_checking, "PIN"));

        detail.Generator.Digits = true;
        detail.KeepCommand.Press();

        var written = context.Vault.ReadField(_checking, "PIN")!;
        Assert.False(detail.IsEditing);
        Assert.Equal(PasswordGenerator.DefaultLength, written.Length);
        Assert.All(written, character => Assert.True(char.IsAsciiDigit(character)));
    }

    [Fact]
    public void Choices_the_generator_refuses_keep_Save_from_writing_the_password_generated_before_them()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = context.Vault.Find(_checking)!.Password;

        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.UseCommand.Press();
        detail.Generator.Uppercase = false;
        detail.Generator.Lowercase = false;
        detail.Generator.Digits = false;
        detail.Generator.Symbols = false;

        Assert.False(detail.NewPassword.HasValue);

        detail.KeepCommand.Press();

        Assert.True(detail.IsEditing);
        Assert.Equal(before, context.Vault.Find(_checking)!.Password);
    }

    [Fact]
    public void A_new_fields_generator_fills_only_its_field_and_only_on_Apply()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.BeginAddFieldCommand.Execute(null);
        var added = detail.EditedFields[^1];

        added.GenerateCommand.Execute(null);
        var panel = detail.GeneratorPopover!;

        Assert.True(panel.Uses);
        Assert.Same(added.Value, panel.Target);
        Assert.Null(detail.NewPasswordGenerator);
        Assert.False(added.Value.HasValue);

        panel.CancelCommand.Execute(null);
        Assert.False(detail.HasGeneratorPopover);
        Assert.False(added.Value.HasValue);

        added.GenerateCommand.Execute(null);
        panel = detail.GeneratorPopover!;
        panel.Generator.UseWords = true;
        var chosen = panel.Reveal();
        panel.UseCommand.Press();

        Assert.False(detail.HasGeneratorPopover);
        Assert.Equal(chosen, added.Value.Compose());
        Assert.True(added.Value.IsGenerated);
        Assert.True(detail.Generator.UseWords);

        added.GenerateCommand.Execute(null);
        detail.RestoreCommand.Execute(null);
        Assert.False(detail.HasGeneratorPopover);
    }

    [Fact]
    public void Edits_generator_puts_its_value_in_the_new_password_on_Apply_and_closes_with_the_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditPartCommand.Press(ItemParts.Password);

        detail.OpenGeneratorCommand.Execute(null);
        var panel = detail.NewPasswordGenerator!;
        Assert.False(panel.StandsAlone);
        Assert.True(detail.NewPassword.Holds(context.Vault.Find(_checking)!.Password));

        var chosen = panel.Reveal();
        panel.UseCommand.Press();
        Assert.Equal(chosen, detail.NewPassword.Compose());

        detail.OpenGeneratorCommand.Execute(null);
        Assert.Equal(chosen, detail.NewPasswordGenerator!.Reveal());
        detail.RestoreCommand.Execute(null);

        Assert.False(detail.IsEditing);
        Assert.False(detail.HasGeneratorPopover);
    }

    [Fact]
    public void Edits_username_box_suggests_the_vaults_usernames_once_something_is_typed()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        context.Vault.AddEntry(new VaultEntry { Title = "mail", Username = "alex@example.com", Password = "alex-secret-password" });
        var detail = context.Open(_checking);

        detail.EditPartCommand.Press(ItemParts.Username);
        Assert.Empty(detail.SuggestedUsernames);

        detail.DraftUsername = "example";

        Assert.Contains("alex@example.com", detail.SuggestedUsernames);
        Assert.DoesNotContain(detail.SuggestedUsernames, username => username.Contains("secret", StringComparison.Ordinal));
        Assert.NotNull(detail.SuggestedUsernamesSpoken);

        detail.RestoreCommand.Execute(null);
        Assert.Empty(detail.SuggestedUsernames);
    }

    [Fact]
    public Task Generate_password_offers_nothing_to_hand_over_while_its_choices_are_refused() => HeadlessSession.On(() =>
    {
        using var vault = new TempVault();
        using var session = Unlocked(vault);
        using var shell = new ShellViewModel(session, vault.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
        var items = Assert.IsType<EntriesViewModel>(shell.Content);
        items.Selected = items.Rows.Single();

        shell.OpenGeneratorCommand.Execute(null);
        var dialog = shell.GeneratorPopover!;
        dialog.Generator.Uppercase = false;
        dialog.Generator.Lowercase = false;
        dialog.Generator.Digits = false;
        dialog.Generator.Symbols = false;

        Assert.NotNull(dialog.Generator.Error);
        Assert.False(dialog.Value.HasValue);
        Assert.Null(dialog.Reveal());
        Assert.False(dialog.CopyCommand.CanExecute(null));
        Assert.False(dialog.RegenerateCommand.CanExecute(null));

        dialog.Generator.Symbols = true;

        Assert.True(dialog.Value.HasValue);
        Assert.True(dialog.CopyCommand.CanExecute(null));
        Assert.True(dialog.RegenerateCommand.CanExecute(null));
    });

    [Fact]
    public Task Generate_password_copies_through_the_countdown() => HeadlessSession.On(async () =>
    {
        using var vault = new TempVault();
        using var session = Unlocked(vault);
        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(session, vault.Home, null, clipboard: clipboard, clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());

        shell.OpenGeneratorCommand.Execute(null);
        var dialog = shell.GeneratorPopover!;
        await dialog.CopyCommand.ExecuteAsync(null);

        Assert.Equal(PasswordGenerator.DefaultLength, clipboard.Content!.Length);
        Assert.True(clipboard.ContentWasSetAsASecret);

        dialog.CancelCommand.Execute(null);

        Assert.Null(shell.GeneratorPopover);
        Assert.True(dialog.Value.IsZeroed);
    });

    [Fact]
    public Task The_dialog_holds_the_shell_still_and_draws_no_value_into_the_automation_tree() => HeadlessSession.On(() =>
    {
        using var vault = new TempVault();
        using var session = Unlocked(vault);
        using var shell = new ShellViewModel(session, vault.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
        var commands = new AppCommands(new AppCommandHost { Session = session, Shell = () => shell, Unlock = () => null });

        shell.OpenGeneratorCommand.Execute(null);
        var dialog = shell.GeneratorPopover!;

        Assert.False(commands.Menus.SelectMany(menu => menu.Entries).OfType<AppCommand>().Single(command => command.Header == "New item…").CanRun());

        var window = new Window { Content = new GeneratorPopover { DataContext = dialog } };
        window.Show();
        Rendering.WindowInput.Drain();

        // The preview is drawn in the clear, and still never published.
        Assert.True(window.GetVisualDescendants().OfType<RevealedValue>().Single().IsRevealed);
        AutomationSurface.AssertNothingExposes(window, dialog.Reveal()!);
        window.Close();
    });

    [Fact]
    public void Use_keeps_the_value_in_the_generator_history_for_its_item_before_Save_and_writes_nothing_to_the_item()
    {
        var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = context.Vault.Find(_checking)!.Password;
        var revisions = context.Vault.ReadHistory(_checking)!.Count;

        detail.GeneratePasswordCommand.Execute(null);
        var chosen = detail.NewPasswordGenerator!.Reveal();
        detail.NewPasswordGenerator!.UseCommand.Press();

        var kept = Assert.Single(context.Vault.ReadGeneratorHistory());
        Assert.Equal(context.Vault.EntryUuid(_checking), kept.ItemUuid);
        using (var value = context.Vault.ReadGenerated(kept.Id))
        {
            Assert.Equal(chosen, new string(value!.Value));
        }

        Assert.Equal(before, context.Vault.Find(_checking)!.Password);
        Assert.Equal(revisions, context.Vault.ReadHistory(_checking)!.Count);

        // Kept in the file, not only in memory: a value used and not yet saved survives the app closing.
        context.Dispose();
        using var reopened = new UnlockedScreens(_vaultPath, _master);
        Assert.Single(reopened.Vault.ReadGeneratorHistory());
    }

    [Fact]
    public void Save_remembers_the_settings_on_the_item_in_the_same_revision_and_its_generator_starts_from_them()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var revisions = context.Vault.ReadHistory(_checking)!.Count;

        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;
        popover.Generator.UseWords = true;
        popover.Generator.WordCount = 8;
        popover.Generator.Capitalize = true;
        popover.UseCommand.Press();

        Assert.Null(context.Vault.ReadGeneratorSettings(_checking));

        detail.KeepCommand.Press();

        var remembered = context.Vault.ReadGeneratorSettings(_checking)!.Value;
        Assert.Equal(SecretRecipeKind.Words, remembered.Kind);
        Assert.Equal(8, remembered.Words.WordCount);
        Assert.True(remembered.Words.Capitalize);
        Assert.Equal(revisions + 1, context.Vault.ReadHistory(_checking)!.Count);

        var again = context.Open(_checking);
        again.GeneratePasswordCommand.Execute(null);

        Assert.True(again.NewPasswordGenerator!.Generator.UseWords);
        Assert.Equal(8, again.NewPasswordGenerator.Generator.WordCount);
        Assert.True(again.NewPasswordGenerator.Generator.Capitalize);
    }

    [Fact]
    public void Cancel_keeps_nothing_and_remembers_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.Generator.UseWords = true;
        detail.NewPasswordGenerator!.CancelCommand.Execute(null);
        detail.KeepCommand.Press();

        Assert.Empty(context.Vault.ReadGeneratorHistory());
        Assert.Null(context.Vault.ReadGeneratorSettings(_checking));
    }

    [Fact]
    public void The_strength_is_KeePass_s_estimate_of_the_value_itself()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;

        Assert.Equal(PasswordStrength.EstimateBits(popover.Reveal()), popover.StrengthBits);

        // A random draw is usually Strong, but KeePass's estimate puts one with repeated characters at Good, so the level is the value's own.
        var level = PasswordStrength.LevelOf(popover.StrengthBits!.Value);
        Assert.NotEqual(PasswordStrengthLevel.Weak, level);
        Assert.Equal((level == PasswordStrengthLevel.Strong, level == PasswordStrengthLevel.Good), (popover.IsStrong, popover.IsGood));
        Assert.Equal($"About {popover.StrengthBits} bits on this value", popover.StrengthTip);

        var raised = new List<string?>();
        popover.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        popover.Generator.Length = 8;
        popover.Generator.Uppercase = false;
        popover.Generator.Lowercase = false;
        popover.Generator.Symbols = false;

        Assert.Equal(PasswordStrength.EstimateBits(popover.Reveal()), popover.StrengthBits);
        Assert.Equal("Weak", popover.Strength);
        Assert.True(popover.IsWeak);
        Assert.Contains(nameof(GeneratorPopoverViewModel.Strength), raised);
        Assert.Contains(nameof(GeneratorPopoverViewModel.StrengthShare), raised);
    }

    /// <summary>
    /// An item lists the passwords the generator made for it, masked, newest first, each named by when it was made and offering its eye and Copy,
    /// which goes through the clipboard that clears itself; no row offers Use, as A10 draws them.
    /// </summary>
    [Fact]
    public async Task Details_lists_the_items_generated_passwords_masked_with_reveal_and_copy_only()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        Assert.Empty(detail.GeneratedPasswords);

        detail.GeneratePasswordCommand.Execute(null);
        var first = detail.NewPasswordGenerator!.Reveal();
        detail.NewPasswordGenerator!.UseCommand.Press();
        detail.KeepCommand.Press();

        var row = Assert.Single(detail.GeneratedPasswords);
        Assert.Equal(first, row.Reveal());
        Assert.DoesNotContain(first!, row.Spoken, StringComparison.Ordinal);
        Assert.DoesNotContain(first!, row.Generated, StringComparison.Ordinal);
        Assert.StartsWith("Generated ", row.Generated, StringComparison.Ordinal);
        Assert.False(row.Uses, "a generated password in Details offers Use");

        await row.CopyCommand.ExecuteAsync(null);

        Assert.Equal(first, context.Clipboard.Content);
        Assert.True(context.Countdown.IsCounting);
    }

    [Fact]
    public void Another_items_generated_passwords_stay_out_of_its_Details()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.UseCommand.Press();
        detail.RestoreCommand.Press();

        var another = context.Vault.ReadEntries().First(entry => entry.Title != _checking.Title);
        var other = context.Open(new EntryName(another.GroupPath, another.Title));

        Assert.Empty(other.GeneratedPasswords);
    }

    [Fact]
    public async Task Copy_from_an_items_edit_popover_keeps_the_value_for_the_item_though_the_popover_is_then_cancelled()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;
        var copied = popover.Reveal();

        await popover.CopyCommand.ExecuteAsync(null);
        popover.CancelCommand.Execute(null);

        var kept = Assert.Single(context.Vault.ReadGeneratorHistory());
        Assert.Equal(context.Vault.EntryUuid(_checking), kept.ItemUuid);
        using var value = context.Vault.ReadGenerated(kept.Id);
        Assert.Equal(copied, new string(value!.Value));
        Assert.True(detail.NewPassword.Holds(context.Vault.Find(_checking)!.Password), "a cancelled popover changed the password being edited");
    }

    [Fact]
    public async Task A_value_copied_again_or_then_used_is_kept_once_and_a_new_value_once_more()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;

        await popover.CopyCommand.ExecuteAsync(null);
        await popover.CopyCommand.ExecuteAsync(null);
        Assert.Single(context.Vault.ReadGeneratorHistory());

        popover.RegenerateCommand.Execute(null);
        await popover.CopyCommand.ExecuteAsync(null);
        popover.UseCommand.Press();

        Assert.Equal(2, context.Vault.ReadGeneratorHistory().Count);
    }

    [Fact]
    public async Task A_value_the_history_could_not_keep_is_neither_copied_nor_used_and_the_popover_says_why()
    {
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        var closed = false;
        using var popover = new GeneratorPopoverViewModel(countdown, new GeneratorViewModel(), field, _ => Task.FromResult<string?>("The vault is locked."), value => field.TakeFrom(value), () => closed = true);

        await popover.CopyCommand.ExecuteAsync(null);

        Assert.Null(clipboard.Content);
        Assert.Equal("The vault is locked.", popover.KeepProblem);

        popover.UseCommand.Press();

        Assert.False(field.HasValue);
        Assert.False(closed);
    }

    /// <summary>A value generated again while the last one is being kept is not copied, nor counted kept, since the history holds only the last one (D.6).</summary>
    [Fact]
    public async Task A_value_regenerated_while_the_last_is_kept_is_neither_copied_nor_counted_kept()
    {
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        var keeping = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var keeps = 0;
        using var popover = new GeneratorPopoverViewModel(countdown, new GeneratorViewModel(), field, _ => ++keeps == 1 ? keeping.Task : Task.FromResult<string?>(null), value => field.TakeFrom(value), () => { });
        popover.RegenerateCommand.Execute(null);

        var copying = popover.CopyCommand.ExecuteAsync(null);
        popover.RegenerateCommand.Execute(null);
        keeping.SetResult(null);
        await copying;

        Assert.Null(clipboard.Content);

        await popover.CopyCommand.ExecuteAsync(null);

        Assert.Equal(2, keeps);
        Assert.NotNull(clipboard.Content);
    }

    /// <summary>Use pressed while Copy's keep is still saving waits for that keep rather than keeping the value a second time (D.6).</summary>
    [Fact]
    public async Task Use_while_Copys_keep_saves_shares_it_and_keeps_the_value_once()
    {
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        using var field = new SecretField(countdown);
        var keeping = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var keeps = 0;
        var closed = false;
        using var popover = new GeneratorPopoverViewModel(countdown, new GeneratorViewModel(), field, _ => { keeps++; return keeping.Task; }, value => field.TakeFrom(value), () => closed = true);
        popover.RegenerateCommand.Execute(null);

        var copying = popover.CopyCommand.ExecuteAsync(null);
        var using_ = popover.UseCommand.ExecuteAsync(null);
        keeping.SetResult(null);
        await copying;
        await using_;

        Assert.Equal(1, keeps);
        Assert.NotNull(clipboard.Content);
        Assert.True(field.HasValue);
        Assert.True(closed);
    }

    [Fact]
    public void Save_remembers_no_settings_when_the_popovers_password_was_typed_over_or_the_value_was_a_custom_field()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.Generator.UseWords = true;
        detail.NewPasswordGenerator!.UseCommand.Press();
        detail.NewPassword.Type('x');
        detail.KeepCommand.Press();

        Assert.Null(context.Vault.ReadGeneratorSettings(_checking));

        detail.EditPartCommand.Press(ItemParts.Field("PIN"));
        var pin = Edited(detail, "PIN").Value;
        detail.OpenFieldGeneratorCommand.Execute(pin);
        detail.GeneratorPopover!.UseCommand.Press();
        detail.KeepCommand.Press();

        Assert.Null(context.Vault.ReadGeneratorSettings(_checking));
        var pinRow = Assert.Single(detail.GeneratedPasswords, row => row.Field == "PIN");
        Assert.False(pinRow.Uses);
        Assert.Contains("PIN", pinRow.Caption, StringComparison.Ordinal);
    }

    [Fact]
    public Task News_generator_and_History_use_the_vault_in_view_not_the_first_opened() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-generator-two-vaults-", secondVault: "acme");
        var other = shell.Shell.VaultMenuRows.Single(row => !ReferenceEquals(row.Vault.Session, shell.Session));
        shell.Shell.ShowVaultFromMenuCommand.Execute(other);
        RenderedShell.Drain();

        shell.Shell.OpenGeneratorCommand.Execute(null);
        await shell.Shell.GeneratorPopover!.CopyCommand.ExecuteAsync(null);
        shell.Shell.CloseGeneratorCommand.Execute(null);

        Assert.Empty(shell.Session.Unlocked!.ReadGeneratorHistory());
        Assert.Single(other.Vault.Session.Unlocked!.ReadGeneratorHistory());

        shell.Named<Button>("NewButton").Focus();
        shell.Shell.OpenGeneratorHistoryCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Single(shell.Shell.GeneratorHistory!.Rows);

        // Closing History gives the keyboard back to where it was.
        shell.Shell.CloseGeneratorHistoryCommand.Execute(null);
        RenderedShell.Drain();
        Assert.Equal("NewButton", (shell.Window.FocusManager?.GetFocusedElement() as Control)?.Name);
    });

    [Fact]
    public Task A_variables_generated_value_is_kept_on_its_item_and_its_settings_remembered_there() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-variable-");
        var project = shell.OpenProject();
        var row = project.Variables[0];
        project.BeginReplace(row);
        RenderedShell.Drain();

        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        project.ReplacementGenerator!.Generator.Length = 32;
        project.ReplacementGenerator!.UseCommand.Press();
        project.ConfirmReplaceCommand.Press();

        var vault = shell.Session.Unlocked!;
        var kept = Assert.Single(vault.ReadGeneratorHistory());
        Assert.Equal(vault.EntryUuid(row.Source.Entry), kept.ItemUuid);
        Assert.Equal(row.Source.Field, kept.Field);
        Assert.Equal(32, vault.ReadGeneratorSettings(row.Source.Entry)?.Characters.Length);
    });

    [Fact]
    public Task Generate_password_on_its_own_keeps_a_copied_value_for_no_item() => HeadlessSession.On(async () =>
    {
        using var vault = new TempVault();
        using var session = Unlocked(vault);
        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(session, vault.Home, null, clipboard: clipboard, clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());

        shell.OpenGeneratorCommand.Execute(null);
        Assert.Empty(session.Unlocked!.ReadGeneratorHistory());

        await shell.GeneratorPopover!.CopyCommand.ExecuteAsync(null);

        var kept = Assert.Single(session.Unlocked!.ReadGeneratorHistory());
        Assert.Null(kept.ItemUuid);
        using var value = session.Unlocked!.ReadGenerated(kept.Id);
        Assert.Equal(clipboard.Content, new string(value!.Value));
    });

    [Fact]
    public Task Generate_history_lists_every_kept_value_masked_deletes_one_and_clears_after_asking() => HeadlessSession.On(() =>
    {
        using var vault = new TempVault();
        using var session = Unlocked(vault);
        using var shell = new ShellViewModel(session, vault.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
        var values = new List<string>();

        for (var i = 0; i < 3; i++)
        {
            using var value = new SecretBuffer();
            value.Append($"generated-value-{i}");
            values.Add($"generated-value-{i}");
            session.Unlocked!.KeepGenerated(value, null);
        }

        shell.OpenGeneratorHistoryCommand.Execute(null);
        var history = shell.GeneratorHistory!;

        Assert.Equal(3, history.Rows.Count);
        Assert.All(history.Rows, row => Assert.Equal("Generated password", row.Item));

        var window = new Window { Content = new GeneratorHistoryView { DataContext = history } };
        window.Show();
        foreach (var value in values)
        {
            AutomationSurface.AssertNothingExposes(window, value);
        }

        window.Close();

        history.Rows[0].ForgetCommand.Press();
        Assert.Equal(2, history.Rows.Count);
        Assert.Equal(2, session.Unlocked!.ReadGeneratorHistory().Count);

        history.ClearCommand.Execute(null);
        Assert.True(history.IsConfirmingClear);
        Assert.Equal(2, session.Unlocked!.ReadGeneratorHistory().Count);

        history.ConfirmClearCommand.Press();
        Assert.True(history.IsEmpty);
        Assert.Empty(session.Unlocked!.ReadGeneratorHistory());

        history.CloseCommand.Execute(null);
        Assert.Null(shell.GeneratorHistory);
    });

    private static AppVaultSession Unlocked(TempVault vault)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: vault.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(vault.Path_, master.Value));
        return session;
    }

    private static EditedFieldRow Edited(EntryDetailViewModel detail, string field) => detail.EditedFields.Single(row => row.OpenedName == field);
}
