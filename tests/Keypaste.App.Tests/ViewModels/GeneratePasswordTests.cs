using Avalonia.Controls;
using Keypaste.App.Clipboard;
using Keypaste.App.Session;
using Keypaste.App.Tests.Clipboard;
using Keypaste.App.Tests.Controls;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

/// <summary>
/// A password generated where it goes, or on its own: into the field it is for, a filled one written only by its
/// form's Save with the old value kept in history, and from Generate password… copied through the clearing clipboard,
/// made a new item's password or added to the chosen item as a field, with nothing generated in the automation tree.
/// </summary>
[Trait("Level", "UI")]
public sealed class GeneratePasswordTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _checking = new("Banking", "Checking");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-generate-").FullName;
    private readonly string _vaultPath;

    public GeneratePasswordTests()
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
        Assert.False(detail.NewPassword.HasValue);
        detail.NewPasswordGenerator!.ApplyCommand.Execute(null);

        Assert.True(detail.NewPassword.IsGenerated);
        Assert.Equal(PasswordGenerator.DefaultLength, detail.NewPassword.MaskedLength);

        detail.SaveCommand.Execute(null);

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
        Assert.False(detail.HasGeneratorPanel);
        Assert.False(detail.NewPassword.HasValue);

        detail.SaveCommand.Execute(null);

        Assert.Equal(before, context.Vault.Find(_checking)!.Password);
    }

    [Fact]
    public void Applying_the_new_passwords_choices_leaves_a_value_generated_in_another_field_as_it_was()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditCommand.Execute(null);
        var pin = Edited(detail, "PIN").Value;
        detail.OpenFieldGeneratorCommand.Execute(pin);
        detail.GeneratorPanel!.ApplyCommand.Execute(null);
        var field = pin.Compose();

        detail.OpenGeneratorCommand.Execute(null);
        var panel = detail.NewPasswordGenerator!;
        panel.Generator.UseWords = true;
        var chosen = panel.Reveal();
        panel.ApplyCommand.Execute(null);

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
        Assert.False(edited.Value.HasValue);
        var panel = detail.GeneratorPanel!;
        Assert.Same(edited.Value, panel.Target);
        panel.Generator.UseWords = true;
        var chosen = panel.Reveal();
        panel.ApplyCommand.Execute(null);

        Assert.True(edited.Value.IsGenerated);
        Assert.Equal(chosen, edited.Value.Compose());

        detail.SaveCommand.Execute(null);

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
        detail.GeneratorPanel!.ApplyCommand.Execute(null);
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
        detail.GeneratorPanel!.ApplyCommand.Execute(null);
        detail.Generator.Letters = false;
        detail.Generator.Digits = false;
        detail.Generator.Symbols = false;

        Assert.True(Edited(detail, "PIN").Value.IsGenerated);
        Assert.False(Edited(detail, "PIN").Value.HasValue);

        detail.SaveCommand.Execute(null);

        Assert.True(detail.IsEditing);
        Assert.Equal("4321", context.Vault.ReadField(_checking, "PIN"));

        detail.Generator.Digits = true;
        detail.SaveCommand.Execute(null);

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
        detail.NewPasswordGenerator!.ApplyCommand.Execute(null);
        detail.Generator.Letters = false;
        detail.Generator.Digits = false;
        detail.Generator.Symbols = false;

        Assert.False(detail.NewPassword.HasValue);

        detail.SaveCommand.Execute(null);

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
        var panel = detail.GeneratorPanel!;

        Assert.True(panel.Applies);
        Assert.Same(added.Value, panel.Target);
        Assert.Null(detail.NewPasswordGenerator);
        Assert.False(added.Value.HasValue);

        panel.CancelCommand.Execute(null);
        Assert.False(detail.HasGeneratorPanel);
        Assert.False(added.Value.HasValue);

        added.GenerateCommand.Execute(null);
        panel = detail.GeneratorPanel!;
        panel.Generator.UseWords = true;
        var chosen = panel.Reveal();
        panel.ApplyCommand.Execute(null);

        Assert.False(detail.HasGeneratorPanel);
        Assert.Equal(chosen, added.Value.Compose());
        Assert.True(added.Value.IsGenerated);
        Assert.True(detail.Generator.UseWords);

        added.GenerateCommand.Execute(null);
        detail.CancelCommand.Execute(null);
        Assert.False(detail.HasGeneratorPanel);
    }

    [Fact]
    public void Edits_generator_puts_its_value_in_the_new_password_on_Apply_and_closes_with_the_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditCommand.Execute(null);

        detail.OpenGeneratorCommand.Execute(null);
        var panel = detail.NewPasswordGenerator!;
        Assert.False(panel.KeepsElsewhere);
        Assert.False(detail.NewPassword.HasValue);

        var chosen = panel.Reveal();
        panel.ApplyCommand.Execute(null);
        Assert.Equal(chosen, detail.NewPassword.Compose());

        detail.OpenGeneratorCommand.Execute(null);
        Assert.Equal(chosen, detail.NewPasswordGenerator!.Reveal());
        detail.CancelCommand.Execute(null);

        Assert.False(detail.IsEditing);
        Assert.False(detail.HasGeneratorPanel);
    }

    [Fact]
    public void Edits_username_box_suggests_the_vaults_usernames_once_something_is_typed()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        context.Vault.AddEntry(new VaultEntry { Title = "mail", Username = "dan@example.com", Password = "dan-secret-password" });
        var detail = context.Open(_checking);

        detail.EditCommand.Execute(null);
        Assert.Empty(detail.SuggestedUsernames);

        detail.DraftUsername = "example";

        Assert.Contains("dan@example.com", detail.SuggestedUsernames);
        Assert.DoesNotContain(detail.SuggestedUsernames, username => username.Contains("secret", StringComparison.Ordinal));
        Assert.NotNull(detail.SuggestedUsernamesSpoken);

        detail.CancelCommand.Execute(null);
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
        var dialog = shell.GeneratorDialog!;
        dialog.Generator.Letters = false;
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
        var dialog = shell.GeneratorDialog!;
        await dialog.CopyCommand.ExecuteAsync(null);

        Assert.Equal(PasswordGenerator.DefaultLength, clipboard.Content!.Length);
        Assert.True(clipboard.ContentWasSetAsASecret);

        dialog.CancelCommand.Execute(null);

        Assert.Null(shell.GeneratorDialog);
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
        var dialog = shell.GeneratorDialog!;

        Assert.False(commands.Menus.SelectMany(menu => menu.Entries).OfType<AppCommand>().Single(command => command.Header == "New item…").CanRun());

        var window = new Window { Content = new GeneratePasswordView { DataContext = dialog } };
        window.Show();
        AutomationSurface.AssertNothingExposes(window, dialog.Reveal()!);
        window.Close();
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
