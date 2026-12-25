using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// Each field type's row in the item pane: what it shows and holds, which actions it offers, the line saying what agents get, a type
/// loosened elsewhere waiting for confirmation, Type and rules, and a new field's guessed type.
/// </summary>
[Trait("Level", "Integration")]
public sealed class FieldTypeRowsTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _note = "Rotate each quarter.\nOwner: Maya";

    private static readonly EntryName _item = new("Work", "deploy-box");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-field-types-").FullName;
    private readonly string _vaultPath;

    public FieldTypeRowsTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        KeePassInterop.WriteForeignUnchecked(_vaultPath, System.Text.Encoding.UTF8.GetBytes(_master), null, "AES-KDF", "AES-256");

        using var vault = ClaimedVault.Open(_vaultPath, _master);
        vault.AddEntry(new VaultEntry { Title = _item.Title, GroupPath = _item.GroupPath, Username = "deploy", Notes = _note });
        vault.SetFields(_item,
        [
            new FieldWrite("Runbook", _note, Type: FieldType.Note),
            new FieldWrite("SSH key", FieldScreensExport.DemoKey, Type: FieldType.PrivateKey),
            new FieldWrite("Public key", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIEA91H8iBp703/MA0t81cLho6hXn/+G9AgXNeSk+YAsT deploy@acme", Type: FieldType.Text),
            new FieldWrite("Certificate", FieldScreensExport.DemoCertificate("api.acme.dev", AppClock.Start.AddDays(20), "api.acme.dev"), Type: FieldType.Certificate),
            new FieldWrite("2FA", "JBSWY3DPEHPK3PXP", Type: FieldType.OneTimeCode),
            new FieldWrite("Region", "eu-west-1", Type: FieldType.Text),
            new FieldWrite("Production", "true", Type: FieldType.Checkbox),
        ]);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_note_shows_its_lines()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var note = Row(context.Open(_item), "Runbook");

        Assert.Equal(FieldType.Note, note.Type);
        Assert.False(note.IsMasked);
        Assert.Equal(_note, note.DisplayValue);
        Assert.Null(note.RevealSource);
    }

    [Fact]
    public void A_note_someone_hid_shows_its_lines_only_when_revealed()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetNoteHidden(_item, "Runbook", hidden: true));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var note = Row(context.Open(_item), "Runbook");

        Assert.Equal(FieldType.Note, note.Type);
        Assert.True(note.IsMasked);
        Assert.Null(note.Value);
        Assert.DoesNotContain(Strings(note), text => text.Contains("Owner", StringComparison.Ordinal));
        Assert.Equal(_note, note.Reveal());
    }

    /// <summary>The item's own notes are a Note too: hidden until shown, copied through the clipboard that clears itself.</summary>
    [Fact]
    public async Task The_items_notes_start_hidden_and_copy_through_the_countdown()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);

        Assert.Equal(EntryFieldRow.MaskWidth, detail.NotesShown.MaskedLength);
        Assert.Equal(_note, detail.NotesShown.Reveal());

        await detail.CopyNotesCommand.PressAsync();

        Assert.Equal(_note, context.Clipboard.Content);
        Assert.True(context.Countdown.IsCounting);
    }

    [Fact]
    public void A_private_key_shows_its_kind_and_fingerprint_and_never_holds_reveals_or_copies_the_key()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var key = Row(context.Open(_item), "SSH key");

        Assert.Equal("ED25519", key.Key!.KeyType);
        Assert.Equal("SHA256:koeA…bJvY", key.KeyText);
        Assert.False(key.Copies);
        Assert.False(key.CopyValueCommand.CanExecute(null));
        Assert.Null(key.Reveal());
        Assert.DoesNotContain(Strings(key), text => text.Contains("OPENSSH", StringComparison.Ordinal) || text.Contains("b3BlbnNzaC1rZXkt", StringComparison.Ordinal));
        Assert.Equal(Resources.Strings.AgentsDontGetItsValueUnlessYouAllowItInKeypaste, key.AgentsGet);
    }

    [Fact]
    public async Task Copy_public_key_in_the_header_copies_the_public_half_only()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);

        Assert.True(detail.HasPublicKey);
        await detail.CopyPublicKeyCommand.PressAsync();

        Assert.StartsWith("ssh-ed25519 ", context.Clipboard.Content, StringComparison.Ordinal);
    }

    /// <summary>Starts hidden in Type and rules hides a note and shows it again, whichever kind it is, and no other type's switch can be pressed.</summary>
    [Theory]
    [InlineData("Runbook")]
    [InlineData("Notes")]
    public void Starts_hidden_hides_a_note_and_shows_it_again(string name)
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        ItemField Note() => name == "Notes" ? detail.NotesField : Row(detail, name);
        var lines = Note().DisplayValue;
        Assert.NotEmpty(lines);

        foreach (var hidden in new[] { true, false })
        {
            Note().TypeAndRulesCommand!.Execute(null);
            Assert.True(detail.TypeAndRules!.CanHide);
            Assert.Equal(!hidden, detail.TypeAndRules.StartsHidden);
            detail.TypeAndRules.HideCommand!.Execute(null);
            Eventually.Holds(() => Note().StartsHidden == hidden, TimeSpan.FromSeconds(10), "the note's switch did not take");

            Assert.Null(detail.TypeAndRules);
            Assert.Equal(hidden ? string.Empty : lines, Note().DisplayValue);
            Assert.Equal(hidden ? lines : null, Note().RevealSource?.Reveal());
        }

        Row(detail, "Region").TypeAndRulesCommand.Execute(null);
        Assert.False(detail.TypeAndRules!.CanHide);
        Assert.False(string.IsNullOrEmpty(detail.TypeAndRules.HiddenTip));
    }

    /// <summary>A field keypaste only guessed is a Note is masked until the person makes it one, by the type menu or by turning Starts hidden off.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_guessed_note_is_masked_until_the_person_makes_it_a_note(bool byTheSwitch)
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_item, [new FieldWrite("Config", _note, Type: FieldType.Note, TypeGuessed: true)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        var guessed = Row(detail, "Config");
        Assert.True(guessed.IsMasked);
        Assert.Equal(string.Empty, guessed.DisplayValue);
        Assert.Equal(_note, guessed.RevealSource!.Reveal());

        guessed.TypeAndRulesCommand.Execute(null);
        Assert.True(detail.TypeAndRules!.StartsHidden);

        if (byTheSwitch)
        {
            detail.TypeAndRules.HideCommand!.Execute(null);
        }
        else
        {
            var note = detail.TypeAndRules.Menu.Options.Single(option => option.Type == FieldType.Note);
            note.Command.Execute(note);
        }

        Eventually.Holds(() => !Row(detail, "Config").StartsHidden, TimeSpan.FromSeconds(10), "the field did not become the person's note");
        Assert.False(Row(detail, "Config").IsTypeGuessed);
        Assert.Equal(_note, Row(detail, "Config").DisplayValue);
    }

    /// <summary>One turn of Starts hidden shows a guessed Note the person also hid, where the guess alone would still hide it, as one revision.</summary>
    [Theory]
    [InlineData("Config", false)]
    [InlineData("Address", true)]
    public void Starts_hidden_off_shows_a_hidden_guess_in_one_turn(string name, bool isProtected)
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_item, [new FieldWrite(name, _note, Protect: isProtected, Type: FieldType.Note, TypeGuessed: true)]));
            Assert.True(vault.SetNoteHidden(_item, name, hidden: true));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        var revisions = context.Vault.ReadHistory(_item)!.Count;
        Row(detail, name).TypeAndRulesCommand.Execute(null);
        detail.TypeAndRules!.HideCommand!.Execute(null);

        Eventually.Holds(() => !Row(detail, name).StartsHidden, TimeSpan.FromSeconds(10), "one turn did not show the note");
        Assert.Equal(_note, Row(detail, name).DisplayValue);
        Assert.False(Row(detail, name).IsTypeGuessed);
        Assert.Equal(revisions + 1, context.Vault.ReadHistory(_item)!.Count);
    }

    /// <summary>
    /// A guessed Note this computer still decides as a Private key waits on the rules' sheet whichever way the person makes it a Note; Cancel
    /// leaves the field and what agents get as they were.
    /// </summary>
    [Theory]
    [InlineData("switch")]
    [InlineData("menu")]
    [InlineData("edit")]
    public async Task Making_a_guess_held_as_a_private_key_a_note_asks_first(string way)
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_item, [new FieldWrite("Config", _note, Type: FieldType.Note, TypeGuessed: true)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        Assert.Null(context.Session.ConfirmTypes(_item, [("Config", FieldType.PrivateKey)]));
        var detail = context.Open(_item);
        Assert.Equal(FieldType.PrivateKey, context.Vault.TypeOfCustom(_item, "Config"));

        await MakeNote();
        Assert.Contains(detail.Loosening!.Facts, fact => fact.ToString().Contains("Private key", StringComparison.Ordinal));
        detail.Loosening.Cancel.Execute(null);
        Assert.True(context.Vault.Fields(_item)!.Single(field => field.Name == "Config").IsTypeGuessed);
        Assert.Equal(FieldType.PrivateKey, context.Vault.TypeOfCustom(_item, "Config"));

        if (way == "edit")
        {
            await detail.SaveCommand.PressAsync();
        }
        else
        {
            await MakeNote();
        }

        detail.Loosening!.Confirm.Execute(null);
        Eventually.Holds(() => context.Vault.TypeOfCustom(_item, "Config") == FieldType.Note, TimeSpan.FromSeconds(10), "the confirmed type was not recorded");
        Eventually.Holds(() => !detail.IsEditing && !Row(detail, "Config").StartsHidden, TimeSpan.FromSeconds(10), "the field did not become the person's note");

        async Task MakeNote()
        {
            if (way == "edit")
            {
                detail.EditCommand.Press();
                var edited = detail.EditedFields.Single(row => row.OpenedName == "Config");
                Choose(edited.TypeChooser);
                await detail.SaveCommand.PressAsync();
                return;
            }

            Row(detail, "Config").TypeAndRulesCommand.Execute(null);

            if (way == "switch")
            {
                detail.TypeAndRules!.HideCommand!.Execute(null);
            }
            else
            {
                Choose(detail.TypeAndRules!.Menu);
            }
        }

        static void Choose(FieldTypeMenu menu)
        {
            var note = menu.Options.Single(option => option.Type == FieldType.Note);
            note.Command.Execute(note);
        }
    }

    /// <summary>A guessed Note whose name holds no secret is shown; Starts hidden hides it, and turning it off shows it again and leaves it a guess.</summary>
    [Fact]
    public void A_guessed_note_known_to_hold_no_secret_is_shown_and_hides_and_shows_again()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_item, [new FieldWrite("Address", _note, Protect: false, Type: FieldType.Note, TypeGuessed: true)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        Assert.Equal(_note, Row(detail, "Address").DisplayValue);

        foreach (var hidden in new[] { true, false })
        {
            Row(detail, "Address").TypeAndRulesCommand.Execute(null);
            detail.TypeAndRules!.HideCommand!.Execute(null);
            Eventually.Holds(() => Row(detail, "Address").StartsHidden == hidden, TimeSpan.FromSeconds(10), "Starts hidden did not change");
            Assert.True(Row(detail, "Address").IsTypeGuessed);
        }

        Assert.Equal(_note, Row(detail, "Address").DisplayValue);
    }

    /// <summary>Save a copy writes the certificate where the person chose, only where nothing is, and never a field of another type.</summary>
    [Fact]
    public async Task A_certificates_Save_a_copy_writes_it_where_chosen_and_nothing_else()
    {
        var picker = new FakeVaultFilePicker { AttachmentDestination = Path.Combine(_directory, "api.pem") };
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory, picker: picker);
        var detail = context.Open(_item);

        await Row(detail, "Certificate").SaveCopyCommand.PressAsync();

        Assert.StartsWith("-----BEGIN CERTIFICATE-----", File.ReadAllText(picker.AttachmentDestination), StringComparison.Ordinal);
        Assert.Equal(CertificateSaveOutcome.NotFound, context.Vault.SaveCertificate(_item, "SSH key", Path.Combine(_directory, "key.pem"), out _));
    }

    /// <summary>A certificate pasted as a bundle with its private key saves the certificate alone: the key never reaches the disk.</summary>
    [Fact]
    public void A_bundles_Save_a_copy_writes_its_certificates_and_never_its_private_key()
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        var bundle = FieldScreensExport.DemoCertificate("bundle.acme.dev", AppClock.Start.AddDays(90), "bundle.acme.dev") + "\n" + key.ExportPkcs8PrivateKeyPem();
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.SetFields(_item, [new FieldWrite("Bundle", bundle, Type: FieldType.Certificate)]);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var path = Path.Combine(_directory, "bundle.pem");

        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "Bundle", Type: FieldType.Certificate });
        Assert.NotNull(FieldFacts.CertificatesOnly(bundle));
        Assert.Equal(CertificateSaveOutcome.Saved, context.Vault.SaveCertificate(_item, "Bundle", path, out _));
        var written = File.ReadAllText(path);
        Assert.Contains("BEGIN CERTIFICATE", written, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", written, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_directory, "key.pem")));
    }

    [Fact]
    public void A_certificate_inside_the_warning_window_says_so_and_offers_no_copy()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var certificate = Row(context.Open(_item), "Certificate");

        Assert.Equal("api.acme.dev", certificate.CertificateName);
        Assert.Equal(20, certificate.DaysLeft);
        Assert.True(certificate.ExpiresSoon);
        Assert.False(certificate.Copies);
        Assert.Null(certificate.AgentsGet);
    }

    [Fact]
    public void A_one_time_code_shows_its_current_code_and_no_line_while_agents_get_only_that()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var code = Row(context.Open(_item), "2FA");

        Assert.Matches("^[0-9]{3} [0-9]{3}$", code.Code!.Code);
        Assert.Equal(code.Code.Code.Replace(" ", string.Empty, StringComparison.Ordinal), code.Reveal());
        Assert.DoesNotContain(Strings(code).Concat(Strings(code.Code)), text => text.Contains("JBSWY3DP", StringComparison.Ordinal));
        // An ordinary field row: what agents get from its code goes unsaid until a rule lets its setup key leave.
        Assert.Null(code.AgentsGet);
        Assert.False(code.HasLinesUnder);
        Assert.InRange(code.Code.Left, 0, 1);
        Assert.Matches("^Next code in [0-9]+ s$", code.Code.Countdown);
    }

    [Fact]
    public async Task A_checkbox_toggles_and_saves_on_a_click()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        Assert.True(Row(detail, "Production").IsChecked);

        await Row(detail, "Production").ToggleCommand.PressAsync();

        Assert.False(Row(detail, "Production").IsChecked);
        Assert.Equal("false", context.Vault.ReadField(_item, "Production"));
    }

    /// <summary>A field this computer's app holds as a Secret, typed Text elsewhere, keeps the Secret until the person confirms the Text here.</summary>
    [Fact]
    public async Task A_type_loosened_elsewhere_waits_in_its_row_until_confirmed_here()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        Assert.Null(context.Session.ConfirmTypes(_item, [("Region", FieldType.Secret)]));

        var detail = context.Open(_item);
        var region = Row(detail, "Region");
        Assert.Equal(FieldType.Secret, region.HeldAs);
        Assert.Contains("Secret", region.HeldText, StringComparison.Ordinal);

        await region.ConfirmTypeCommand.PressAsync();

        Assert.Null(Row(detail, "Region").HeldAs);
        using var read = context.Session.Read();
        Assert.Equal(FieldType.Text, context.Session.ReadAgentRules(read.Vault!).ConfirmedFor(read.Vault!.EntryUuid(_item)!, "Region"));
    }

    [Fact]
    public void Type_and_rules_says_the_types_default_and_retyping_saves_and_records_it()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);

        Row(detail, "Region").TypeAndRulesCommand.Execute(null);
        var popover = detail.TypeAndRules!;
        Assert.Equal(FieldType.Text, popover.Type);
        Assert.False(popover.StartsHidden);
        Assert.Equal(Resources.Strings.AllowedLogged, popover.AgentsRule);

        var secret = popover.Menu.Options.Single(option => option.Type == FieldType.Secret);
        secret.Command.Execute(secret);
        Eventually.Holds(() => Row(detail, "Region").Type == FieldType.Secret, TimeSpan.FromSeconds(10), "the type chosen in Type and rules was not saved");

        Assert.Null(detail.TypeAndRules);
        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "Region", Type: FieldType.Secret, IsProtected: true });
    }

    /// <summary>
    /// A new field starts hidden until it is named; its value then pasted in the clear guesses its type, marked guessed until the person chooses,
    /// and a hidden type chosen moves the value into the drawn editor. Keeping it keeps the mark on a guess.
    /// </summary>
    [Fact]
    public async Task A_new_fields_pasted_value_guesses_its_type_and_a_choice_clears_the_guess()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        detail.BeginAddFieldCommand.Press();
        var added = detail.AddedFields[^1];

        Assert.Equal(FieldType.Secret, added.Type);
        added.Name = "Deploy hook";
        added.Text = "https://hooks.acme.dev/deploy";
        added.SettleTypeCommand.Execute(null);
        Assert.Equal(FieldType.Url, added.Type);
        Assert.True(added.IsTypeGuessed);
        Assert.True(added.TakesText);

        var secret = added.TypeChooser.Options.Single(option => option.Type == FieldType.Secret);
        secret.Command.Execute(secret);
        Assert.Equal(FieldType.Secret, added.Type);
        Assert.False(added.IsTypeGuessed);
        Assert.True(added.TakesSecret, "a new field made hidden kept its value in a text box");
        Assert.True(added.Value.Holds("https://hooks.acme.dev/deploy"));

        await detail.SaveCommand.PressAsync();

        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "Deploy hook", Type: FieldType.Secret, IsProtected: true, IsTypeGuessed: false });
    }

    /// <summary>A new field's value typed masked stays masked and saves protected whatever it is named after; only a type the person chooses shows it.</summary>
    [Theory]
    [InlineData("hunter2", "Host", FieldType.Secret)]
    [InlineData("https://eu.example.com", "Homepage", FieldType.Secret)]
    [InlineData("first line\nsecond line", "Host", FieldType.Note)]
    public async Task Naming_a_new_field_never_uncovers_the_value_typed_masked(string typed, string name, FieldType type)
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        detail.BeginAddFieldCommand.Press();
        var added = detail.AddedFields[^1];
        added.Value.Replace(typed);

        added.Name = name;
        Assert.Equal((type, true, true, string.Empty), (added.Type, added.IsTypeGuessed, added.TakesSecret, added.Text));
        Assert.True(added.Value.Holds(typed));

        await detail.SaveCommand.PressAsync();
        Assert.Contains(context.Vault.Fields(_item)!, field => field.Name == name && field.Type == type && field.IsProtected);
        Assert.Equal(typed, context.Vault.ReadField(_item, name));
    }

    /// <summary>A token typed or set whole into a plainly named new field moves to the masked editor once, whole, and stays there as it is typed on or renamed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_token_in_a_plainly_named_new_field_moves_to_the_masked_editor(bool whole)
    {
        const string token = "ghp_0123456789abcdefghijABCDEFGHIJ012345";
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        detail.BeginAddFieldCommand.Press();
        var added = detail.AddedFields[^1];
        added.Name = "Host";
        Assert.Equal(FieldType.Text, added.Type);

        if (whole)
        {
            added.Text = token;
        }
        else
        {
            foreach (var character in token)
            {
                if (added.TakesSecret)
                {
                    added.Value.Type(character);
                }
                else
                {
                    added.Text += character;
                }
            }
        }

        Assert.Equal((FieldType.Secret, string.Empty), (added.Type, added.Text));
        Assert.True(added.Value.Holds(token), "the masked editor does not hold the token as it was entered");

        added.Name = "Port";
        Assert.Equal((FieldType.Secret, string.Empty), (added.Type, added.Text));
    }

    /// <summary>The setup sheet computes the code a key gives, to check before saving, and saving keeps the key hidden: the pane then holds only codes.</summary>
    [Fact]
    public async Task The_setup_sheet_shows_the_keys_current_code_before_it_is_saved()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        detail.BeginSetTotpCommand.Execute(null);
        Assert.False(detail.HasSetupCode);

        foreach (var c in "JBSWY3DPEHPK3PXP")
        {
            detail.NewTotp.Type(c);
        }

        Assert.Matches("^[0-9]{3} [0-9]{3}$", detail.SetupCode);
        await detail.ConfirmSetTotpCommand.PressAsync();

        Assert.Matches("^[0-9]{3} [0-9]{3}$", detail.Totp!.Code);
        Assert.DoesNotContain(Strings(detail).Concat(Strings(detail.Totp)), text => text.Contains("JBSWY3DP", StringComparison.Ordinal));
    }

    /// <summary>Typing @ in a new value lists other items' fields with their types; choosing one stores a reference, shown as its source.</summary>
    [Fact]
    public async Task Typing_at_links_a_field_to_another_items_field_as_a_reference()
    {
        var other = new EntryName("Work", "github");
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = other.Title, GroupPath = other.GroupPath, Password = "demo-gh" });
            vault.SetFields(other, [new FieldWrite("GITHUB_TOKEN", "demo-ghp", Type: FieldType.Secret)]);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        detail.BeginAddFieldCommand.Press();
        var added = detail.AddedFields[^1];
        added.Name = "GH_TOKEN";
        added.Text = "@git";

        Assert.True(added.IsPicking);
        var pick = added.PickOptions.Single(option => option.Field == "GITHUB_TOKEN");
        Assert.Equal(FieldType.Secret, pick.Type);
        Assert.Equal("Work/github › GITHUB_TOKEN", pick.Shown);
        added.ChoosePickCommand.Execute(pick);

        Assert.Equal(FieldType.Reference, added.Type);
        Assert.Equal("Work/github › GITHUB_TOKEN", added.Linked);
        Assert.False(added.IsPicking);
        await detail.SaveCommand.PressAsync();

        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "GH_TOKEN", Type: FieldType.Reference });
        Assert.Equal("Work/github › GITHUB_TOKEN", Row(detail, "GH_TOKEN").ReferenceText);
    }

    /// <summary>A Reference says what agents get by naming its source, and one that leads nowhere says only why.</summary>
    [Fact]
    public void A_reference_that_leads_nowhere_says_why_and_nothing_of_what_agents_get()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_item,
            [
                new FieldWrite("Linked", FieldReferences.To(_item with { Uuid = vault.EntryUuid(_item) }, "Region"), Type: FieldType.Reference),
                new FieldWrite("Lost", FieldReferences.To(_item with { Uuid = vault.EntryUuid(_item) }, "Nowhere"), Type: FieldType.Reference),
                new FieldWrite("By title", "{REF:P@T:Sentry}", Type: FieldType.Reference),
            ]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);

        Assert.Equal("Agents get what Work/deploy-box › Region gives.", Row(detail, "Linked").AgentsGet);

        foreach (var name in (string[])["Lost", "By title"])
        {
            var row = Row(detail, name);
            Assert.False(row.HasAgentsGet);
            Assert.NotEmpty(row.ReferenceText);
        }
    }

    /// <summary>A Private key made Text in Type and rules waits on the rules' sheet, which names what agents then get; Cancel keeps the type.</summary>
    [Fact]
    public void Retyping_a_private_key_as_text_asks_first_and_Cancel_keeps_it()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);

        Row(detail, "SSH key").TypeAndRulesCommand.Execute(null);
        var text = detail.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Text);
        text.Command.Execute(text);

        var sheet = detail.Loosening!;
        Assert.Contains("SSH key", sheet.Statement, StringComparison.Ordinal);
        Assert.Contains("without asking", sheet.Statement, StringComparison.Ordinal);
        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "SSH key", Type: FieldType.PrivateKey });

        sheet.Cancel.Execute(null);
        Assert.Null(detail.Loosening);
        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "SSH key", Type: FieldType.PrivateKey });

        Row(detail, "SSH key").TypeAndRulesCommand.Execute(null);
        text = detail.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Text);
        text.Command.Execute(text);
        var rebuilt = false;
        detail.FieldRebuilt += _ => Volatile.Write(ref rebuilt, true);
        detail.Loosening!.Confirm.Execute(null);

        // After its save the retype records the confirmed type in the home folder, which Dispose deletes, so the test waits for both.
        Eventually.Holds(() => Volatile.Read(ref rebuilt), TimeSpan.FromSeconds(10), "the confirmed type was not saved and recorded");
        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "SSH key", Type: FieldType.Text });
    }

    /// <summary>In Edit, a saved hidden field given a readable type keeps its value out of the text box until it is saved, and one given a hidden type hides at once.</summary>
    [Fact]
    public void Retyping_a_saved_field_in_Edit_never_shows_its_hidden_value_and_hides_a_shown_one_at_once()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        detail.EditCommand.Press();

        var hidden = detail.EditorOf("2FA");
        hidden.TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        Assert.Equal((true, string.Empty), (hidden.ShowsTextBox, hidden.Text));
        Assert.Null(hidden.ToEdit()!.Value);

        var shown = detail.EditorOf("Region");
        Assert.Equal((true, "eu-west-1"), (shown.ShowsTextBox, shown.Text));
        shown.TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        Assert.Equal((true, false), (shown.TakesSecret, shown.ShowsTextBox));
    }

    /// <summary>A looser type chosen while the field is edited in place waits on the same sheet when it is kept; nothing is written until it is confirmed.</summary>
    [Fact]
    public async Task A_looser_type_in_Edit_is_confirmed_before_Save_writes_it()
    {
        using var context = new UnlockedScreens(_vaultPath, _master, home: _directory);
        var detail = context.Open(_item);
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        var key = detail.EditedFields.Single(row => row.OpenedName == "SSH key");
        var text = key.TypeChooser.Options.Single(option => option.Type == FieldType.Text);
        text.Command.Execute(text);
        await detail.SaveCommand.PressAsync();

        Assert.NotNull(detail.Loosening);
        Assert.True(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        detail.Loosening!.Confirm.Execute(null);

        // The keep then says what the edit does as it always does, such as that the key is no longer protected, and Return again writes it.
        Eventually.Holds(() => !detail.IsEditing || detail.IsConfirmingSave, TimeSpan.FromSeconds(10), "the keep did not go on once confirmed");
        Assert.Null(detail.Loosening);

        if (detail.IsEditing)
        {
            await detail.SaveCommand.PressAsync();
        }

        Assert.False(detail.IsEditing);
        Assert.Contains(context.Vault.Fields(_item)!, field => field is { Name: "SSH key", Type: FieldType.Text });
    }

    /// <summary>Type and rules names the agent a rule gives the most, not only what the rule for every agent says (SECURITY guarantee 4).</summary>
    [Fact]
    public void Type_and_rules_names_the_agent_a_rule_gives_the_most()
    {
        var rules = Core.Agents.AgentRules.Defaults with { Agents = [new Core.Agents.KnownAgent("claude-code", null)] };
        rules = rules.Setting(new Core.Agents.TypeRule(new Core.Agents.RuledType(FieldType.Secret), "claude-code", false, null, Core.Agents.AccessRule.Allow), Core.Agents.AccessRule.Allow, confirmed: true);

        var popover = new TypeAndRulesViewModel("API token", FieldType.Secret, false, rules, [], true, _ => { }, () => { }, () => { }) { StartsHidden = true };

        Assert.Equal(Resources.Strings.AllowedLogged, popover.AgentsRule);
        Assert.Equal("claude-code gets the value without asking.", popover.AgentLine);
    }

    private static EntryFieldRow Row(EntryDetailViewModel detail, string name) => detail.Fields.Single(row => row.Name == name);

    /// <summary>Every string property a model answers, skipping one that refuses in its state.</summary>
    private static IEnumerable<string> Strings(object model)
    {
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (property.PropertyType != typeof(string) || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            string? text;

            try
            {
                text = (string?)property.GetValue(model);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            yield return text ?? string.Empty;
        }
    }
}
