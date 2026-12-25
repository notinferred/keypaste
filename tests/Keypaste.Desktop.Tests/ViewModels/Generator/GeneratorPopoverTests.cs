using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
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

        detail.SaveCommand.Press();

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

        detail.SaveCommand.Press();

        Assert.Equal(before, context.Vault.Find(_checking)!.Password);
    }

    [Fact]
    public void Applying_the_new_passwords_choices_leaves_a_value_generated_in_another_field_as_it_was()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditCommand.Press();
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

        detail.SaveCommand.Press();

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

        detail.SaveCommand.Press();

        Assert.True(detail.IsEditing);
        Assert.Equal("4321", context.Vault.ReadField(_checking, "PIN"));

        detail.Generator.Digits = true;
        detail.SaveCommand.Press();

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

        detail.SaveCommand.Press();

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
        detail.CancelCommand.Execute(null);
        Assert.False(detail.HasGeneratorPopover);
    }

    [Fact]
    public void Edits_generator_puts_its_value_in_the_new_password_on_Apply_and_closes_with_the_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditCommand.Press();

        detail.OpenGeneratorCommand.Execute(null);
        var panel = detail.NewPasswordGenerator!;
        Assert.False(panel.StandsAlone);
        Assert.True(detail.NewPassword.Holds(context.Vault.Find(_checking)!.Password));

        var chosen = panel.Reveal();
        panel.UseCommand.Press();
        Assert.Equal(chosen, detail.NewPassword.Compose());

        detail.OpenGeneratorCommand.Execute(null);
        Assert.Equal(chosen, detail.NewPasswordGenerator!.Reveal());
        detail.CancelCommand.Execute(null);

        Assert.False(detail.IsEditing);
        Assert.False(detail.HasGeneratorPopover);
    }

    [Fact]
    public void Edits_username_box_suggests_the_vaults_usernames_once_something_is_typed()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        context.Vault.AddEntry(new VaultEntry { Title = "mail", Username = "alex@example.com", Password = "alex-secret-password" });
        var detail = context.Open(_checking);

        detail.EditCommand.Press();
        Assert.Empty(detail.SuggestedUsernames);

        detail.DraftUsername = "example";

        Assert.Contains("alex@example.com", detail.SuggestedUsernames);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_next_launch_remembers_the_last_valid_options_without_keeping_the_preview(bool cancelFirst) => HeadlessSession.On(() =>
    {
        using var vault = new TempVault();
        using var session = Unlocked(vault);
        string preview;
        using (var first = NewShell())
        {
            first.OpenGeneratorCommand.Execute(null);
            var popover = first.GeneratorPopover!;
            var choices = popover.Generator;
            choices.Length = 44;
            choices.Uppercase = false;
            choices.AvoidsLookalikes = true;
            choices.UseWords = true;
            choices.WordCount = 9;
            choices.Capitalize = true;
            choices.AddNumber = true;
            preview = popover.Reveal()!;
            choices.Separator = string.Empty;
            Assert.NotNull(choices.Error);
            if (cancelFirst)
            {
                popover.CancelCommand.Execute(null);
                Assert.True(popover.Value.IsZeroed);
            }
        }

        Assert.Empty(session.Unlocked!.ReadGeneratorHistory());
        using var second = NewShell();
        second.OpenGeneratorCommand.Execute(null);
        var restored = second.GeneratorPopover!.Generator;
        Assert.True(restored.UseWords);
        Assert.Equal(9, restored.WordCount);
        Assert.True(restored.Capitalize);
        Assert.True(restored.AddNumber);
        Assert.Null(restored.Error);
        Assert.True(preview != second.GeneratorPopover.Reveal());
        restored.UseWords = false;
        Assert.Equal(44, restored.Length);
        Assert.False(restored.Uppercase);
        Assert.True(restored.AvoidsLookalikes);
        Assert.Null(restored.Error);
        var file = File.ReadAllText(Keypaste.Core.Home.KeypasteHome.SettingsPath(vault.Home));
        Assert.DoesNotContain(preview, file, StringComparison.Ordinal);

        ShellViewModel NewShell() => new(session, vault.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
    });

    [Fact]
    public Task A_devices_choices_reach_all_generators_without_overwriting_a_database_rule_or_the_original_form() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-options-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        var first = shell.Shell.GeneratorPopover!;
        first.Generator.Length = 44;
        first.Generator.AvoidsLookalikes = true;
        first.Generator.UseWords = true;
        first.Generator.Separator = "\\";
        first.Generator.WordCount = 9;
        first.Generator.AddNumber = true;
        first.CancelCommand.Execute(null);
        shell.Settle();

        Assert.Null(shell.Shell.Preferences.Update(settings => settings with { IdleTimeoutSeconds = 600 }));
        var file = Keypaste.Core.Home.KeypasteHome.SettingsPath(shell.Home);
        var settings = Keypaste.Core.Settings.AppSettings.Load(file);
        var options = Assert.IsType<Keypaste.Core.Settings.GeneratorOptions>(settings.Generator);
        Assert.Equal(600, settings.IdleTimeoutSeconds);
        Assert.Null(options.Password.SymbolSet);
        Assert.Equal(PasswordGenerator.Lookalikes.Order(), options.Password.Excluded!.Order());
        Assert.Equal((0, 0), (options.Password.MinimumDigits, options.Password.MinimumSymbols));
        Assert.Equal('\\', options.Passphrase.Separator);
        Assert.True(options.UseWords);

        var items = shell.Show<EntriesViewModel>(Keypaste.Desktop.Navigation.DestinationKind.Entries);
        var database = NewItemForm.Open(items, template: ItemTemplate.Database);
        database.OpenGeneratorCommand.Execute(null);
        var safe = database.GeneratorPopover!;
        Assert.Equal(44, safe.Generator.Length);
        Assert.False(safe.Generator.Symbols);
        Assert.False(safe.Generator.UseWords);
        Assert.All(safe.Reveal()!, c => Assert.True(char.IsAsciiLetterOrDigit(c)));
        Assert.Equal((".", false), (safe.Generator.Separator, safe.Generator.HasOtherSeparator));
        safe.CancelCommand.Execute(null);
        Assert.False(database.Password.HasValue);
        Assert.Equal(options, shell.Shell.Preferences.Current.Generator);
        items.CancelAddCommand.Execute(null);

        var item = NewItemForm.Open(items);
        item.OpenGeneratorCommand.Execute(null);
        var chosen = item.GeneratorPopover!;
        Assert.True(chosen.Generator.UseWords);
        Assert.Equal(9, chosen.Generator.WordCount);
        Assert.Equal("\\", chosen.Generator.Separator);
        Assert.True(chosen.Generator.AddNumber);
        chosen.Generator.WordCount = 10;
        chosen.CancelCommand.Execute(null);
        Assert.False(item.Password.HasValue);
        items.CancelAddCommand.Execute(null);
        var project = shell.OpenProject();
        project.BeginReplace(project.Variables[0]);
        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        var replacement = project.ReplacementGenerator!;
        Assert.True(replacement.Generator.UseWords);
        Assert.Equal(10, replacement.Generator.WordCount);
        replacement.CancelCommand.Execute(null);
        Assert.False(project.ReplacementValue.HasValue);
        Assert.Empty(shell.Session.Unlocked!.ReadGeneratorHistory());
    });

    [Fact]
    public Task A_symbols_only_device_choice_cannot_leave_a_new_database_without_an_alphabet() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-symbols-");
        shell.Shell.OpenGeneratorCommand.Execute(null);
        var standalone = shell.Shell.GeneratorPopover!;
        standalone.Generator.Uppercase = false;
        standalone.Generator.Lowercase = false;
        standalone.Generator.Digits = false;
        standalone.CancelCommand.Execute(null);
        var items = shell.Show<EntriesViewModel>(Keypaste.Desktop.Navigation.DestinationKind.Entries);
        var database = NewItemForm.Open(items, template: ItemTemplate.Database);
        database.OpenGeneratorCommand.Execute(null);
        var safe = database.GeneratorPopover!;
        Assert.Null(safe.Generator.Error);
        Assert.False(safe.Generator.Symbols);
        Assert.All(safe.Reveal()!, c => Assert.True(char.IsAsciiLetterOrDigit(c)));
        safe.CancelCommand.Execute(null);
        Assert.Equal(PasswordAlphabet.Symbols, shell.Shell.Preferences.Current.Generator!.Password.Alphabet);
    });

    [Fact]
    public Task Existing_database_password_keeps_its_database_defaults() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-db-");
        var detail = shell.OpenPane();
        detail.ChangeKindCommand.Press(TemplateChoice.Of(ItemTemplate.Database));
        shell.Settle();
        SetDeviceDefaults(shell);
        detail = shell.OpenPane();
        Assert.Equal(EntryKind.Database, detail.Kind);
        Assert.False(detail.Generator.Symbols);
        Assert.Null(shell.Session.Unlocked!.ReadGeneratorSettings(new EntryName(string.Empty, "github")));
        detail.GeneratePasswordCommand.Execute(null);
        shell.Settle();
        var popover = detail.NewPasswordGenerator!;
        Assert.Equal(43, popover.Generator.Length);
        Assert.False(popover.Generator.Symbols);
        Assert.All(popover.Reveal()!, character => Assert.True(char.IsAsciiLetterOrDigit(character)));
        popover.CancelCommand.Execute(null);
        Assert.Equal(PasswordRecipe.Default.Alphabet, shell.Shell.Preferences.Current.Generator!.Password.Alphabet);
    });

    /// <summary>The command line saves a site's rules on an item. No choice here says them, and the app's next password still fits them and leaves them saved.</summary>
    [Fact]
    public Task An_items_saved_rules_stay_in_force_and_stay_saved() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-rules-");
        var name = new EntryName(string.Empty, "github");
        var rules = PasswordRecipe.Default with { Length = 24, SymbolSet = "-_", Excluded = "xyz", MinimumDigits = 3, MinimumSymbols = 2, MaximumRepeating = 2 };
        Assert.True(shell.Session.Unlocked!.RememberGeneratorSettings(name, SecretRecipe.For(rules)));
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        shell.Settle();
        var popover = detail.NewPasswordGenerator!;
        popover.Generator.Length = 30;

        for (var i = 0; i < 20; i++)
        {
            popover.RegenerateCommand.Execute(null);
            var value = popover.Reveal()!;
            Assert.Equal(30, value.Length);
            Assert.All(value, character => Assert.True(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'));
            Assert.DoesNotContain(value, character => character is 'x' or 'y' or 'z');
            Assert.True(value.Count(char.IsAsciiDigit) >= 3 && value.Count(character => character is '-' or '_') >= 2);
        }

        popover.UseCommand.Execute(null);
        shell.Settle();
        detail.SaveCommand.Execute(null);
        shell.Settle();
        Assert.Equal(SecretRecipe.For(rules with { Length = 30 }), shell.Session.Unlocked!.ReadGeneratorSettings(name));

        // They are the item's own, so nothing else on this device takes them.
        Assert.Null(shell.Shell.Preferences.Current.Generator!.Password.SymbolSet);
        Assert.Null(shell.Shell.Preferences.Current.Generator!.Password.Excluded);
        Assert.Equal(30, shell.Shell.Preferences.Current.Generator!.Password.Length);
    });

    /// <summary>A project's variables share one form, and the rules one item saved are no other item's.</summary>
    [Fact]
    public Task An_items_saved_rules_never_reach_the_next_variables_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-next-", vault => new EnvStore(vault).Set("billing", EnvProfileNames.Default, "MAIL_KEY", "mail-value"));
        var project = shell.OpenProject();
        var ruled = project.Variables.Single(row => row.Key == "STRIPE_KEY");
        var plain = project.Variables.Single(row => row.Key == "MAIL_KEY");
        Assert.NotEqual(ruled.Source.HeldBy, plain.Source.HeldBy);
        var rules = SecretRecipe.For(PasswordRecipe.Default with { SymbolSet = "-_", MinimumDigits = 3 });
        Assert.True(shell.Session.Unlocked!.RememberGeneratorSettings(ruled.Source.HeldBy, rules));

        Assert.Equal(rules, Replace(ruled));
        Assert.Null(shell.Shell.Preferences.Current.Generator);
        Assert.Equal(SecretRecipe.For(PasswordRecipe.Default), Replace(project.Variables.Single(row => row.Key == "MAIL_KEY")));

        // Applies the generator's first value to a variable, opens it again on that value and saves; what the item then remembers.
        SecretRecipe? Replace(EnvVariableRow row)
        {
            project.BeginReplace(row);
            project.OpenGeneratorCommand.Execute(project.ReplacementValue);
            var made = project.ReplacementGenerator!.Generator.Recipe;
            project.ReplacementGenerator.UseCommand.Press();
            project.OpenGeneratorCommand.Execute(project.ReplacementValue);
            Assert.Equal(made, project.ReplacementGenerator!.Generator.Recipe);
            project.ReplacementGenerator.CancelCommand.Execute(null);
            project.ConfirmReplaceCommand.Press();
            shell.Settle();
            Assert.False(project.IsReplacing);
            return shell.Session.Unlocked!.ReadGeneratorSettings(row.Source.HeldBy);
        }
    });

    [Fact]
    public Task A_project_replacement_prefers_the_items_saved_recipe() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-project-");
        var project = shell.OpenProject();
        var row = project.Variables[0];
        project.BeginReplace(row);
        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        project.ReplacementGenerator!.Generator.Length = 32;
        project.ReplacementGenerator!.UseCommand.Press();
        project.ConfirmReplaceCommand.Press();
        shell.Settle();
        SetDeviceDefaults(shell);
        project = shell.OpenProject();
        row = project.Variables[0];
        Assert.Equal(32, shell.Session.Unlocked!.ReadGeneratorSettings(row.Source.Entry)?.Characters.Length);
        project.BeginReplace(row);
        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        var saved = project.ReplacementGenerator!;
        Assert.Equal(32, saved.Generator.Length);
        saved.CancelCommand.Execute(null);
        Assert.Equal(43, shell.Shell.Preferences.Current.Generator!.Password.Length);

        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        var changed = project.ReplacementGenerator!;
        changed.Generator.Length = 36;
        var chosen = changed.Reveal();
        changed.UseCommand.Press();
        SetDeviceDefaults(shell);
        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        var reopened = project.ReplacementGenerator!;
        Assert.Equal(36, reopened.Generator.Length);
        Assert.True(chosen == reopened.Reveal());
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_items_own_recipe_leaves_its_other_mode_at_device_settings(bool words) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-other-");
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        var original = detail.NewPasswordGenerator!;
        original.Generator.UseWords = words;
        if (words)
        {
            original.Generator.WordCount = 8;
        }
        else
        {
            original.Generator.Length = 32;
        }

        original.UseCommand.Press();
        detail.SaveCommand.Press();
        shell.Settle();
        shell.Shell.OpenGeneratorCommand.Execute(null);
        var standalone = shell.Shell.GeneratorPopover!;
        standalone.Generator.UseWords = false;
        standalone.Generator.Length = 43;
        standalone.Generator.UseWords = true;
        standalone.Generator.WordCount = 9;
        standalone.Generator.UseWords = !words;
        standalone.CancelCommand.Execute(null);
        shell.Settle();
        var device = shell.Shell.Preferences.Current.Generator!;
        Assert.Equal(9, device.Passphrase.WordCount);
        Assert.Equal(43, device.Password.Length);
        detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;
        Assert.Equal(words, popover.Generator.UseWords);
        Assert.Equal(words ? 8 : 32, words ? popover.Generator.WordCount : popover.Generator.Length);
        popover.Generator.UseWords = !words;
        Assert.Equal(words ? 43 : 9, words ? popover.Generator.Length : popover.Generator.WordCount);
    });

    private static void SetDeviceDefaults(RenderedShell shell)
    {
        shell.Shell.OpenGeneratorCommand.Execute(null);
        var standalone = shell.Shell.GeneratorPopover!;
        standalone.Generator.Length = 43;
        standalone.CancelCommand.Execute(null);
        shell.Settle();
        Assert.Equal(43, shell.Shell.Preferences.Current.Generator!.Password.Length);
    }

    [Fact]
    public Task Opening_an_items_own_settings_never_changes_the_device_default() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-item-options-");
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        var first = detail.NewPasswordGenerator!;
        first.Generator.Length = 37;
        first.UseCommand.Press();
        detail.SaveCommand.Press();
        shell.Settle();

        shell.Shell.OpenGeneratorCommand.Execute(null);
        var standalone = shell.Shell.GeneratorPopover!;
        Assert.Equal(37, standalone.Generator.Length);
        standalone.Generator.Length = 28;
        standalone.CancelCommand.Execute(null);
        shell.Settle();

        var current = shell.OpenPane();
        current.GeneratePasswordCommand.Execute(null);
        var remembered = current.NewPasswordGenerator!;
        Assert.Equal(37, remembered.Generator.Length);
        remembered.OpenMoreCommand.Execute(null);
        remembered.RegenerateCommand.Execute(null);
        remembered.CancelCommand.Execute(null);
        Assert.Equal(28, shell.Shell.Preferences.Current.Generator!.Password.Length);
        Assert.Equal(37, shell.Session.Unlocked!.ReadGeneratorSettings(new EntryName(string.Empty, "github"))!.Value.Characters.Length);
    });

    [Fact]
    public Task An_unreadable_preferences_file_survives_a_generator_change_which_still_holds_this_run() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-unreadable-");
        var file = Keypaste.Core.Home.KeypasteHome.SettingsPath(shell.Home);
        const string unfinished = "[[settings]]\nidle_timeout_seconds =";
        File.WriteAllText(file, unfinished);
        shell.Shell.OpenGeneratorCommand.Execute(null);
        var generator = shell.Shell.GeneratorPopover!;
        generator.Generator.Length = 41;
        generator.CancelCommand.Execute(null);
        shell.Shell.OpenGeneratorCommand.Execute(null);
        Assert.Equal(41, shell.Shell.GeneratorPopover!.Generator.Length);
        Assert.Equal(unfinished, File.ReadAllText(file));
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
        var kept = Assert.Single(context.Vault.ReadGeneratorHistory());

        detail.SaveCommand.Press();

        Assert.Equal(kept.Id, Assert.Single(context.Vault.ReadGeneratorHistory()).Id);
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
        detail.SaveCommand.Press();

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
    /// KeePass's estimator reads a passphrase as random letters, so it rates six words from the list at about twice what their draw carries.
    /// </summary>
    [Fact]
    public void A_passphrase_is_rated_no_higher_than_its_draw()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;
        popover.Generator.UseWords = true;

        Assert.True(PasswordStrength.EstimateBits(popover.Reveal()) > popover.StrengthBits);
        Assert.Equal((uint)popover.Generator.Recipe!.Value.Bits, popover.StrengthBits);
        Assert.InRange(popover.StrengthBits!.Value, 77u, 78u);
        Assert.True(popover.IsGood);
        Assert.Equal("Password quality: Good", popover.Quality);
    }

    /// <summary>A value keeps the rating of its own draw, whatever another field's generator was set to since.</summary>
    [Fact]
    public void A_passphrase_carries_its_rating_into_the_field_it_fills()
    {
        using var clipboard = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var made = new SecretField(clipboard);
        using var field = new SecretField(clipboard);
        made.Generate(SecretRecipe.For(PassphraseRecipe.Default));

        field.TakeFrom(made);
        Assert.InRange(field.EstimateBits()!.Value, 77u, 78u);

        field.Generate(SecretRecipe.For(PasswordRecipe.Default));
        Assert.Equal(PasswordStrength.EstimateBits(field.Compose()), field.EstimateBits());

        // Past 256 characters KeePass's estimator doesn't run, and the draw still says what it carries.
        var longest = SecretRecipe.For(PassphraseRecipe.Default with { WordCount = PasswordGenerator.MaximumWords });
        do
        {
            field.Generate(longest);
        }
        while (field.Length <= 256);

        Assert.Equal((uint)longest.Bits, field.EstimateBits());
    }

    [Fact]
    public void The_popover_opens_without_its_settings_and_opens_them_step_by_step()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;
        var ready = popover.Reveal();

        Assert.Equal((false, false, false), (popover.IsSettingsOpen, popover.IsMoreOpen, popover.OffersMore));
        Assert.Equal("Change length or characters", popover.SettingsLabel);

        popover.OpenSettingsCommand.Execute(null);
        Assert.Equal((true, false, true), (popover.IsSettingsOpen, popover.IsMoreOpen, popover.OffersMore));

        popover.OpenMoreCommand.Execute(null);
        Assert.Equal((true, true, false), (popover.IsSettingsOpen, popover.IsMoreOpen, popover.OffersMore));

        // Opening settings changes none, so the value on screen stays.
        Assert.Equal(ready, popover.Reveal());
        Assert.False(popover.OffersHistory);
    }

    [Fact]
    public void A_passphrase_opens_all_its_settings_at_once()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        var popover = detail.NewPasswordGenerator!;
        popover.Generator.UseWords = true;

        Assert.Equal("Change words or separator", popover.SettingsLabel);
        popover.OpenSettingsCommand.Execute(null);
        Assert.True(popover.IsMoreOpen);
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
        detail.SaveCommand.Press();

        var row = Assert.Single(detail.GeneratedPasswords);
        Assert.Equal(first, row.Reveal());
        Assert.DoesNotContain(first!, row.Spoken, StringComparison.Ordinal);
        Assert.DoesNotContain(first!, row.Generated, StringComparison.Ordinal);
        Assert.StartsWith("Generated ", row.Generated, StringComparison.Ordinal);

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
        detail.CancelCommand.Press();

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
    public async Task A_direct_generation_needs_a_successful_keep_and_a_forgotten_one_needs_another()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.EditCommand.Press();
        detail.GenerateIntoCommand.Execute(detail.NewPassword);
        Assert.True(detail.NewPassword.IsGenerated);
        Assert.Empty(context.Vault.ReadGeneratorHistory());

        await OpenAndCopy();
        var first = Assert.Single(context.Vault.ReadGeneratorHistory());
        await OpenAndCopy();
        Assert.Equal(first.Id, Assert.Single(context.Vault.ReadGeneratorHistory()).Id);

        context.Vault.ForgetGenerated(first.Id);
        await OpenAndCopy();
        Assert.NotEqual(first.Id, Assert.Single(context.Vault.ReadGeneratorHistory()).Id);
        detail.GenerateIntoCommand.Execute(detail.NewPassword);
        await OpenAndCopy();
        Assert.Equal(2, context.Vault.ReadGeneratorHistory().Count);

        async Task OpenAndCopy()
        {
            detail.OpenGeneratorCommand.Execute(null);
            var popover = detail.NewPasswordGenerator!;
            await popover.CopyCommand.ExecuteAsync(null);
            Assert.Null(popover.KeepProblem);
            popover.CancelCommand.Execute(null);
        }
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

    [Theory]
    [InlineData("hidden")]
    [InlineData("shown-again")]
    [InlineData("regenerated")]
    [InlineData("closed")]
    [InlineData("refused")]
    public async Task Copy_stops_if_its_reveal_ends_or_saving_fails(string change)
    {
        var clipboard = new FakeClipboard();
        using var countdown = new ClipboardCountdown(clipboard, new ManualClock(AppClock.Start));
        var keeping = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saves = 0;
        using var panel = new GeneratorPopoverViewModel(countdown, _ =>
        {
            saves++;
            return keeping.Task;
        }, () => { });
        Assert.NotNull(panel.Reveal());
        var copying = panel.CopyCommand.ExecuteAsync(null);
        Assert.Equal(1, saves);
        Assert.False(copying.IsCompleted);
        Assert.Null(clipboard.Content);

        switch (change)
        {
            case "hidden":
                panel.Conceal();
                break;
            case "shown-again":
                panel.Conceal();
                Assert.NotNull(panel.Reveal());
                break;
            case "regenerated":
                panel.RegenerateCommand.Execute(null);
                Assert.NotNull(panel.Reveal());
                break;
            case "closed":
                panel.Dispose();
                break;
            case "refused":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }

        keeping.SetResult(change == "refused" ? "The vault is locked." : null);
        await copying;
        Assert.Null(clipboard.Content);
        Assert.Equal(0, clipboard.SetCount);
        if (change == "refused")
        {
            Assert.Equal("The vault is locked.", panel.KeepProblem);
        }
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

    /// <summary>The rules an item saved are its password's, so a passphrase given to another of its fields in the same edit leaves them.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_fields_passphrase_leaves_the_passwords_saved_rules(bool passwordFirst)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var rules = SecretRecipe.For(PasswordRecipe.Default with { Length = 24, SymbolSet = "-_", MinimumDigits = 3 });
        Assert.True(context.Vault.RememberGeneratorSettings(_checking, rules));
        var detail = context.Open(_checking);
        detail.EditCommand.Press();

        if (passwordFirst)
        {
            ApplyPassword();
            ApplyPassphrase();
            // Opened again, the password's generator still holds the settings that made it.
            detail.OpenGeneratorCommand.Execute(null);
            Assert.Equal(rules, detail.NewPasswordGenerator!.Generator.Recipe);
            detail.CloseGeneratorCommand.Execute(null);
        }
        else
        {
            ApplyPassphrase();
            ApplyPassword();
        }

        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing);
        Assert.Equal(rules, context.Vault.ReadGeneratorSettings(_checking));
        Assert.Contains(PasswordGenerator.DefaultSeparator, context.Vault.ReadField(_checking, "PIN")!);

        void ApplyPassword()
        {
            detail.OpenGeneratorCommand.Execute(null);
            Assert.Equal(rules, detail.NewPasswordGenerator!.Generator.Recipe);
            detail.NewPasswordGenerator.UseCommand.Press();
        }

        void ApplyPassphrase()
        {
            detail.OpenFieldGeneratorCommand.Execute(Edited(detail, "PIN").Value);
            detail.GeneratorPopover!.Generator.UseWords = true;
            detail.GeneratorPopover.UseCommand.Press();
        }
    }

    /// <summary>A passphrase tried on the password hides the item's rules, and going back to Password brings them back whatever was done in between.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Going_back_from_a_passphrase_keeps_the_saved_rules_after_another_field_was_given_a_value(bool fieldTakesWords, bool cancels)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var rules = SecretRecipe.For(PasswordRecipe.Default with { Length = 24, SymbolSet = "-_", MinimumDigits = 3 });
        Assert.True(context.Vault.RememberGeneratorSettings(_checking, rules));
        var detail = context.Open(_checking);
        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.Generator.UseWords = true;
        detail.NewPasswordGenerator.UseCommand.Press();
        detail.OpenFieldGeneratorCommand.Execute(Edited(detail, "PIN").Value);
        detail.GeneratorPopover!.Generator.UseWords = fieldTakesWords;
        detail.GeneratorPopover.UseCommand.Press();

        if (cancels)
        {
            detail.CancelCommand.Execute(null);
            detail.EditCommand.Press();
        }

        detail.OpenGeneratorCommand.Execute(null);
        Assert.Equal(!cancels, detail.NewPasswordGenerator!.RulesNote is not null);
        detail.NewPasswordGenerator.Generator.UseWords = false;
        Assert.Equal(rules, detail.NewPasswordGenerator.Generator.Recipe);
        detail.NewPasswordGenerator.UseCommand.Press();
        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing);
        Assert.Equal(rules, context.Vault.ReadGeneratorSettings(_checking));
    }

    /// <summary>A passphrase applied to the password replaces the item's rules, so the popover says it first, and only where it is so.</summary>
    [Fact]
    public Task The_popover_says_when_a_passphrase_replaces_the_items_saved_rules() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-replaces-");
        var name = new EntryName(string.Empty, "github");
        var rules = SecretRecipe.For(PasswordRecipe.Default with { SymbolSet = "-_" });
        Assert.True(shell.Session.Unlocked!.RememberGeneratorSettings(name, rules));
        var detail = shell.OpenPane();
        detail.GeneratePasswordCommand.Execute(null);
        detail.GeneratorPopover!.OpenMoreCommand.Execute(null);
        shell.Settle();
        var note = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "GeneratorRulesNote");
        var live = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live"));
        Assert.False(note.IsEffectivelyVisible);

        shell.Tap(shell.Named<RadioButton>("PassphraseKind"));
        shell.Settle();
        Assert.True(note.IsEffectivelyVisible);
        Assert.Equal("This replaces the password rules saved on this item.", note.Text);
        Assert.Equal(note.Text, live.Text);

        shell.Tap(shell.Named<RadioButton>("PasswordKind"));
        shell.Settle();
        Assert.False(note.IsEffectivelyVisible);

        // Another field's passphrase leaves the rules.
        detail.OpenFieldGeneratorCommand.Execute(Edited(detail, "API_TOKEN").Value);
        detail.GeneratorPopover!.Generator.UseWords = true;
        shell.Settle();
        Assert.False(note.IsEffectivelyVisible);
        detail.GeneratorPopover.UseCommand.Press();

        // Opened again on the applied passphrase, it still replaces what is saved.
        detail.OpenGeneratorCommand.Execute(null);
        detail.GeneratorPopover!.Generator.UseWords = true;
        detail.GeneratorPopover.UseCommand.Press();
        Assert.Equal(rules, shell.Session.Unlocked!.ReadGeneratorSettings(name));
        detail.OpenGeneratorCommand.Execute(null);
        Assert.NotNull(detail.GeneratorPopover!.RulesNote);
        detail.CloseGeneratorCommand.Execute(null);
        detail.SaveCommand.Press();
        shell.Settle();
        Assert.Equal(SecretRecipeKind.Words, shell.Session.Unlocked!.ReadGeneratorSettings(name)!.Value.Kind);

        // Remembered choices are no rules, so nothing is said of them.
        Assert.True(shell.Session.Unlocked!.RememberGeneratorSettings(name, SecretRecipe.For(PasswordRecipe.Default with { Length = 32 })));
        detail.GeneratePasswordCommand.Execute(null);
        detail.GeneratorPopover!.Generator.UseWords = true;
        Assert.Null(detail.GeneratorPopover.RulesNote);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_variables_passphrase_says_it_replaces_its_items_rules_only_where_there_are_some(bool ruled) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-replaces-variable-");
        var project = shell.OpenProject();
        var row = project.Variables[0];
        Assert.True(!ruled || shell.Session.Unlocked!.RememberGeneratorSettings(row.Source.HeldBy, SecretRecipe.For(PasswordRecipe.Default with { SymbolSet = "-_" })));
        project.BeginReplace(row);
        project.OpenGeneratorCommand.Execute(project.ReplacementValue);
        Assert.Null(project.ReplacementGenerator!.RulesNote);
        project.ReplacementGenerator.Generator.UseWords = true;
        Assert.Equal(ruled, project.ReplacementGenerator.RulesNote is not null);

        project.ReplacementGenerator.UseCommand.Press();
        project.ConfirmReplaceCommand.Press();
        shell.Settle();
        Assert.Equal(SecretRecipeKind.Words, shell.Session.Unlocked!.ReadGeneratorSettings(row.Source.HeldBy)!.Value.Kind);
    });

    [Fact]
    public void Save_remembers_no_settings_when_the_popovers_password_was_typed_over_or_the_value_was_a_custom_field()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        detail.GeneratePasswordCommand.Execute(null);
        detail.NewPasswordGenerator!.Generator.UseWords = true;
        detail.NewPasswordGenerator!.UseCommand.Press();
        detail.NewPassword.Type('x');
        detail.SaveCommand.Press();

        Assert.Null(context.Vault.ReadGeneratorSettings(_checking));

        detail.EditCommand.Press();
        var pin = Edited(detail, "PIN").Value;
        detail.OpenFieldGeneratorCommand.Execute(pin);
        detail.GeneratorPopover!.UseCommand.Press();
        detail.SaveCommand.Press();

        Assert.Null(context.Vault.ReadGeneratorSettings(_checking));
        var pinRow = Assert.Single(detail.GeneratedPasswords, row => row.Field == "PIN");
        Assert.Contains("PIN", pinRow.Caption, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Copying_a_used_password_again_keeps_it_once_and_a_second_open_vault_keeps_nothing(bool copyAgain) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-vaults-", secondVault: "acme");
        var entries = shell.Show<EntriesViewModel>(Keypaste.Desktop.Navigation.DestinationKind.Entries);
        var form = NewItemForm.Open(entries, "New account");
        var vault = shell.Session.Unlocked!;
        var other = Assert.Single(shell.Shell.Account.Vaults, section => !ReferenceEquals(section.Session, shell.Session)).Session.Unlocked!;
        form.OpenGeneratorCommand.Execute(null);
        var chosen = form.GeneratorPopover!.Reveal()!;
        form.GeneratorPopover.UseCommand.Press();
        shell.Settle();
        var original = Assert.Single(vault.ReadGeneratorHistory());

        if (copyAgain)
        {
            form.OpenGeneratorCommand.Execute(null);
            shell.Settle();
            var reopened = form.GeneratorPopover!;
            Assert.True(reopened.Reveal() == chosen);
            CopyWhole(shell, chosen);
            Assert.Null(reopened.KeepProblem);
            reopened.CancelCommand.Execute(null);
            shell.Settle();
        }

        Assert.Equal(original.Id, Assert.Single(vault.ReadGeneratorHistory()).Id);
        entries.ConfirmAddCommand.Press();
        shell.Settle();
        Assert.False(entries.IsAdding);
        var name = new EntryName(string.Empty, "New account");
        Assert.True(vault.Find(name)!.Password == chosen);
        var item = Assert.Single(vault.ReadGeneratorHistory());
        Assert.Equal(vault.EntryUuid(name), item.ItemUuid);
        using var kept = vault.ReadGenerated(item.Id);
        Assert.True(kept!.Value.SequenceEqual(chosen));
        Assert.Empty(other.ReadGeneratorHistory());
        Assert.Null(other.Find(name));
    });

    [Fact]
    public Task Saving_a_new_item_after_copying_an_alternative_preserves_both_values() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-generator-alternative-");
        var entries = shell.Show<EntriesViewModel>(Keypaste.Desktop.Navigation.DestinationKind.Entries);
        var form = NewItemForm.Open(entries, "New account");
        var vault = shell.Session.Unlocked!;
        form.OpenGeneratorCommand.Execute(null);
        var chosen = form.GeneratorPopover!.Reveal()!;
        form.GeneratorPopover.UseCommand.Press();
        shell.Settle();
        var original = Assert.Single(vault.ReadGeneratorHistory());
        form.OpenGeneratorCommand.Execute(null);
        var changed = form.GeneratorPopover!;
        changed.Generator.Length = 48;
        shell.Settle();
        var alternative = changed.Reveal()!;
        Assert.NotEqual(chosen.Length, alternative.Length);
        CopyWhole(shell, alternative);
        changed.CancelCommand.Execute(null);
        shell.Settle();
        var other = Assert.Single(vault.ReadGeneratorHistory(), entry => entry.Id != original.Id);
        using var before = vault.ReadGenerated(other.Id);
        Assert.True(before!.Value.SequenceEqual(alternative));
        entries.ConfirmAddCommand.Press();
        shell.Settle();
        Assert.False(entries.IsAdding);
        var name = new EntryName(string.Empty, "New account");
        Assert.True(vault.Find(name)!.Password == chosen);
        Assert.Equal(2, vault.ReadGeneratorHistory().Count);
        var linked = Assert.Single(vault.ReadGeneratorHistory(), entry => entry.ItemUuid == vault.EntryUuid(name));
        using var saved = vault.ReadGenerated(linked.Id);
        Assert.True(saved!.Value.SequenceEqual(chosen));
        var unlinked = Assert.Single(vault.ReadGeneratorHistory(), entry => entry.ItemUuid is null);
        Assert.Equal(other.Id, unlinked.Id);
        using var copied = vault.ReadGenerated(unlinked.Id);
        Assert.True(copied!.Value.SequenceEqual(alternative));
    });

    private static void CopyWhole(RenderedShell shell, string value)
    {
        var preview = shell.Named<SelectableReveal>("GeneratedValue");
        Assert.True(preview.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        shell.Window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.Control);
        shell.Settle();
        Assert.Equal(value.Length, preview.SelectionLength);
        var count = shell.Clipboard.SetCount;
        shell.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        shell.Window.KeyReleaseQwerty(PhysicalKey.C, RawInputModifiers.Control);
        shell.Settle();
        Assert.Equal(count + 1, shell.Clipboard.SetCount);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret && shell.Clipboard.Content == value);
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
