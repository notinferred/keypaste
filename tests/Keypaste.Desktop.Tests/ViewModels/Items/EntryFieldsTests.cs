using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Import;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// The entry pane's custom fields and tags: listed without a value, and each change made through
/// core as one revision, refused with a sentence when core or the file refuses it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EntryFieldsTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _secret = "SENTINEL-FIELD-VALUE-2c77d1";

    private static readonly EntryName _checking = new("Banking", "Checking");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-entry-fields-").FullName;
    private readonly string _vaultPath;

    public EntryFieldsTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        KeePassInterop.WriteForeignUnchecked(_vaultPath, System.Text.Encoding.UTF8.GetBytes(_master), null, "AES-KDF", "AES-256");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static EntryField Guessed(string name, FieldType type) => new(name, true, false) { Type = type, IsTypeGuessed = true };

    [Fact]
    public void The_pane_lists_fields_by_name_and_kind_and_holds_no_value()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        Assert.Equal(["PIN", "otp"], detail.Fields.Select(field => field.Name));
        Assert.Equal(["protected", "KeePassXC"], detail.Fields.Select(field => field.Kind));
        Assert.All(detail.Fields, field => Assert.Equal(EntryFieldRow.MaskWidth, field.MaskedLength));
        Assert.False(detail.Fields[1].GenerateCommand.CanExecute(null));
        Assert.False(detail.Fields[1].RemoveCommand!.CanExecute(null));
        Assert.Equal("4321", detail.Fields[0].Reveal());
    }

    /// <summary>An item of no kind, such as a password on its own, shows at rest only what it holds; Edit offers it a username and a website.</summary>
    [Fact]
    public void An_item_of_no_kind_shows_only_what_it_holds_until_it_is_edited()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        context.Session.Unlocked!.AddEntry(new VaultEntry { Title = "alone", Password = _secret });
        context.Session.Unlocked.AddEntry(new VaultEntry { Title = "login", Password = _secret, Kind = ItemKind.Login });
        context.Entries.Reload();
        var alone = context.Open(new EntryName(string.Empty, "alone"));

        Assert.False(alone.ShowsUsernameRow || alone.ShowsUrlRow);
        alone.EditCommand.Press();
        Assert.True(alone.ShowsUsernameRow && alone.ShowsUrlRow);
        alone.CancelCommand.Press();
        Assert.False(alone.ShowsUsernameRow || alone.ShowsUrlRow);

        var login = context.Open(new EntryName(string.Empty, "login"));
        Assert.True(login.ShowsUsernameRow && login.ShowsUrlRow);
    }

    /// <summary>A passkey signs in as the password does, so it follows it, whatever fields the item listed before it.</summary>
    [Fact]
    public void A_passkey_follows_the_password_and_no_longer_stands_among_the_added_fields()
    {
        var name = new EntryName(string.Empty, "login");

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = name.Title, Password = _secret, Kind = ItemKind.Login });
            Assert.True(vault.SetFields(name, [new FieldWrite("Region", "eu", Protect: false)]));
            vault.Save();
        }

        ForeignEdit.Apply(_vaultPath, _master, name.Title, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), entry => entry.Strings.Set("KPEX_PASSKEY_PRIVATE_KEY_PEM", new ProtectedString(true, _secret)));
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(name);

        Assert.Equal(["KPEX_PASSKEY_PRIVATE_KEY_PEM"], detail.TrailFields.Select(field => field.Name));
        Assert.Equal(["Region"], detail.ListedFields.Select(field => field.Name));
    }

    /// <summary>A card made from its template is a card on the pane, in the Cards place and to agents, whose protected fields are card values.</summary>
    [Fact]
    public void A_card_from_its_template_reads_as_a_card_and_its_number_as_a_card_value()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var form = NewItemForm.Open(context.Entries, "Visa", ItemTemplate.Card);
        foreach (var c in _secret)
        {
            form.CustomFields.Single(custom => custom.Name == "Number").Secret.Type(c);
        }

        context.Entries.ConfirmAddCommand.Press();
        var detail = context.Open(new EntryName(string.Empty, "Visa"));

        Assert.Equal("Card", detail.KindLabel);
        Assert.Equal(["Number"], detail.Fields.Select(field => field.Name));
        Assert.Equal(["Credit Card"], detail.Tags.Select(chip => chip.Tag));
        Assert.Equal(_secret, detail.Fields[0].Reveal());
        context.Entries.Place = ItemPlace.Cards;
        Assert.Equal(["Visa"], context.Entries.Rows.Select(row => row.Path));
        Assert.Equal(FieldType.Secret, FieldTypes.OfRequest("Number", ItemKind.Card, null, isProtected: true));
    }

    /// <summary>A Bitwarden card or identity lands with its kind's icon and its tag, which make it a card or an identity on the list, in the sidebar's count and on the pane.</summary>
    [Fact]
    public void A_card_and_an_identity_imported_from_bitwarden_are_a_card_and_an_identity_by_their_tags()
    {
        var export = Path.Combine(_directory, "bitwarden_export.json");
        File.WriteAllText(export, """
            {
              "encrypted": false,
              "folders": [],
              "items": [
                { "id": "item-card", "type": 3, "name": "Visa", "card": { "cardholderName": "bw-holder", "number": "bw-number", "code": "bw-code" } },
                { "id": "item-identity", "type": 4, "name": "Me", "identity": { "firstName": "bw-first", "passportNumber": "bw-passport" } }
              ]
            }
            """);

        using var context = new UnlockedScreens(_vaultPath, _master);
        using (var source = ExportImport.Open(export, ExportImport.Readers)!)
        {
            source.Commit(context.Session.Unlocked!, source.Plan(context.Session.Unlocked!, "imported"), vault => vault.Save());
        }

        context.Entries.Reload();
        Assert.Equal(ItemKind.Card, context.Session.Unlocked!.Find(new EntryName("imported", "Visa"))!.Kind);
        Assert.Equal(EntryKind.Card, context.Entries.Rows.Single(row => row is { GroupPath: "imported", Title: "Visa" }).Kind);
        Assert.Equal(EntryKind.Identity, context.Entries.Rows.Single(row => row is { GroupPath: "imported", Title: "Me" }).Kind);
        Assert.Equal("Identity", context.Open(new EntryName("imported", "Me")).KindLabel);

        context.Entries.Place = ItemPlace.Cards;
        Assert.Equal(["imported/Visa"], context.Entries.Rows.Select(row => $"{row.GroupPath}/{row.Title}"));

        var section = new VaultSection(context.Session);
        section.Count();
        Assert.Equal(1, section.CountOf(ItemPlace.Cards));
    }

    [Fact]
    public void Adding_a_field_is_one_revision_protected_as_its_type_says_and_placed_last()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var revisions = Revisions();

        Add(detail, "STRIPE_SECRET_KEY", _secret, protect: true);
        Add(detail, "Region", "eu", protect: false);

        Assert.Null(context.Entries.Error);
        Assert.Equal(revisions + 2, Revisions());
        // The unlock's upgrade typed the fields another program wrote, which keeps their order; each added field keeps its type and goes last.
        Assert.Equal(
            [Guessed("PIN", FieldType.Secret), new EntryField("otp", true, true) { Type = FieldType.OneTimeCode, IsTypeGuessed = true }, new EntryField("STRIPE_SECRET_KEY", true, false) { Type = FieldType.Secret }, new EntryField("Region", false, false) { Type = FieldType.Text }],
            Fields());
        Assert.Equal(_secret, Read("STRIPE_SECRET_KEY"));
        Assert.Equal(["PIN", "otp", "STRIPE_SECRET_KEY", "Region"], detail.Fields.Select(field => field.Name));
    }

    [Theory]
    [InlineData("otp")]
    [InlineData("Password")]
    [InlineData("KPXC_X")]
    [InlineData("PIN")]
    public void A_name_the_pane_refuses_writes_nothing_and_says_why(string name)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = File.ReadAllBytes(_vaultPath);

        Add(detail, name, _secret, protect: true);

        Assert.NotNull(detail.EditedFields[^1].Problem);
        Assert.Null(context.Entries.Error);
        Assert.True(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    [Fact]
    public void Replacing_a_value_keeps_its_protection_and_retyping_it_keeps_its_value()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var revisions = Revisions();

        // The value's editor starts holding the stored value, which the replacement is typed over.
        detail.EditCommand.Press();
        Assert.True(Edited(detail, "PIN").Value.Holds("4321"));
        Edited(detail, "PIN").Value.Clear();

        foreach (var c in "9876")
        {
            Edited(detail, "PIN").Value.Type(c);
        }

        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing);
        Assert.Equal("9876", Read("PIN"));
        Assert.Contains(Guessed("PIN", FieldType.Secret), Fields());

        // Its type decides its protection: made Text in Type and rules, it is no longer protected.
        detail.Fields.Single(field => field.Name == "PIN").TypeAndRulesCommand.Execute(null);
        var text = detail.TypeAndRules!.Menu.Options.Single(option => option.Type == FieldType.Text);
        text.Command.Execute(text);

        // Text gives agents the value without asking, so the rules' sheet asks first.
        detail.Loosening!.Confirm.Execute(null);
        Eventually.Holds(() => detail.Fields.Single(field => field.Name == "PIN").Kind == "plain", TimeSpan.FromSeconds(10), "the type chosen in Type and rules was not saved");
        Assert.Contains(Fields(), field => field is { Name: "PIN", IsProtected: false, Type: FieldType.Text, IsTypeGuessed: false });
        Assert.Equal("9876", Read("PIN"));
        Assert.Equal(revisions + 2, Revisions());
        Assert.Equal("plain", detail.Fields.Single(field => field.Name == "PIN").Kind);
    }

    [Fact]
    public void Removing_a_field_asks_first_and_is_one_revision()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var revisions = Revisions();

        detail.Fields.Single(field => field.Name == "PIN").RemoveCommand!.Press();
        Assert.True(detail.IsRemovingField);
        Assert.Equal(revisions, Revisions());

        detail.ConfirmRemoveFieldCommand.Press();

        Assert.False(detail.IsRemovingField);
        Assert.Equal(["otp"], detail.Fields.Select(field => field.Name));
        Assert.Equal(revisions + 1, Revisions());
    }

    /// <summary>
    /// A field that is not a variable and that nothing names is renamed in place and kept at once, as one revision that
    /// keeps its value and protection.
    /// </summary>
    [Fact]
    public void Renaming_a_plain_field_is_one_revision_that_keeps_its_value_and_protection()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        Add(detail, "Region", "eu", protect: false);
        var revisions = Revisions();

        detail.EditCommand.Press();
        Assert.Equal("Region", Edited(detail, "Region").Name);

        Edited(detail, "Region").Name = "Zone";
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.False(detail.IsEditing);
        Assert.Contains(new EntryField("Zone", false, false) { Type = FieldType.Text }, Fields());
        Assert.DoesNotContain(Fields(), field => field.Name == "Region");
        Assert.Equal("eu", Read("Zone"));
        Assert.Equal(revisions + 1, Revisions());
        Assert.Contains(detail.Fields, field => field.Name == "Zone");
    }

    /// <summary>
    /// A field named as a project variable is renamed only after its keep has named the environments it
    /// leaves and the references it breaks, never a value; Esc writes nothing.
    /// </summary>
    [Fact]
    public void Renaming_a_variable_names_what_it_breaks_first_and_cancelled_writes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        SaveTag(detail, "env:billing:staging");
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        Edited(detail, "PIN").Name = "PIN_CODE";
        detail.SaveCommand.Press();

        Assert.True(detail.IsConfirmingSave);
        Assert.Equal(
            "PIN is a variable of billing/staging. Renamed, those stages give PIN_CODE instead, and nothing there gives PIN.",
            detail.SaveLines[0]);
        Assert.Contains(detail.SaveLines, line => line.StartsWith("These references name PIN and will find nothing: kp://", StringComparison.Ordinal));
        Assert.All(detail.SaveLines, line => Assert.DoesNotContain("4321", line, StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        detail.CancelCommand.Press();
        Assert.False(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        detail.EditCommand.Press();
        Edited(detail, "PIN").Name = "PIN_CODE";
        detail.SaveCommand.Press();
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.False(detail.IsEditing);
        Assert.Contains(Guessed("PIN_CODE", FieldType.Secret), Fields());
        Assert.Equal("4321", Read("PIN_CODE"));
    }

    /// <summary>
    /// A lower-case field on a project's own item is one of its variables, so renaming it names the stages it leaves
    /// before anything is written, as renaming a capitalised one does.
    /// </summary>
    /// <remarks>A lower-case field is a variable only on the item its title names, so the item is titled with it.</remarks>
    [Fact]
    public void Renaming_a_lower_case_variable_of_a_projects_own_item_names_its_stages_first()
    {
        var home = new EntryName(EnvConvention.GroupPath("billing"), "token");
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = home.GroupPath, Title = home.Title });
            Assert.True(vault.SetFields(home, [new FieldWrite("token", "t-1")]));
            Assert.True(vault.AddTag(home, "env:billing:staging"));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(home);
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        Edited(detail, "token").Name = "token2";
        detail.SaveCommand.Press();

        Assert.True(detail.IsConfirmingSave, "the rename of a project's own lower-case variable was saved without naming the stages it leaves");
        Assert.Equal(
            "token is a variable of billing/staging. token2 is not a variable here, since a lower-case variable is the one its item's title names, so those stages stop giving token.",
            detail.SaveLines[0]);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    /// <summary>
    /// An item's Environments line judges its variables as the stage's own screen does: one the stage cannot release
    /// is named with why in place of "set".
    /// </summary>
    [Fact]
    public void An_environment_line_names_a_variable_its_stage_cannot_release()
    {
        var other = new EntryName("Banking", "Savings");
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.AddTag(_checking, "env:billing:staging"));
            Assert.True(vault.AddTag(_checking, "env:billing:dev"));
            vault.AddEntry(new VaultEntry { GroupPath = other.GroupPath, Title = other.Title });
            Assert.True(vault.SetFields(other, [new FieldWrite("PIN", "9999")]));
            Assert.True(vault.AddTag(other, "env:billing:staging"));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var lines = context.Open(_checking).Environments.ToDictionary(line => line.Label, line => line);

        Assert.True(lines["billing · staging"].IsUnusable, $"staging holds PIN on two items, yet its line says '{lines["billing · staging"].Status}'");
        Assert.Equal("PIN on two items", lines["billing · staging"].Status);
        Assert.False(lines["billing · dev"].IsUnusable, $"dev holds PIN once, yet its line says '{lines["billing · dev"].Status}'");
        Assert.DoesNotContain("9999", lines["billing · staging"].ToString(), StringComparison.Ordinal);
    }

    /// <summary>A name keypaste does not write is refused before anything is asked or written.</summary>
    [Theory]
    [InlineData("Password")]
    [InlineData("otp")]
    public void A_refused_field_rename_writes_nothing_and_says_why(string name)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        Edited(detail, "PIN").Name = name;
        detail.SaveCommand.Press();
        detail.SaveCommand.Press();

        Assert.NotNull(Edited(detail, "PIN").NameProblem);
        Assert.True(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    // Adds a tag as a person does: Edit, the tag, Save, and Save again once Save has named what a project tag reaches.
    private static void SaveTag(EntryDetailViewModel detail, string tag)
    {
        detail.EditCommand.Press();
        detail.DraftTag = tag;
        detail.SaveCommand.Press();
        Assert.True(detail.IsConfirmingSave);
        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing);
    }

    [Fact]
    public void Tags_are_chips_a_project_tag_shows_its_environment_and_protection_and_each_change_is_a_revision()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var revisions = Revisions();

        SaveTag(detail, "env:billing:prod");
        SaveTag(detail, "env:billing:Prod");

        var project = detail.Tags.Single(chip => chip.Tag == "env:billing:prod");
        Assert.Equal(("billing · prod", true, true), (project.Display, project.IsProject, project.IsProtected));
        var malformed = detail.Tags.Single(chip => chip.Tag == "env:billing:Prod");
        Assert.Equal((false, true, true), (malformed.IsProject, malformed.IsMalformed, malformed.IsProtected));
        var plain = detail.Tags.Single(chip => chip.Tag == "finance");
        Assert.Equal("finance", plain.Display);
        Assert.False(plain.IsProtected);
        Assert.Null(plain.Tip);

        // Details' Projects says the project the item is in. The malformed tag puts it in none, so only the Tags row can show it.
        Assert.Equal(["finance", "env:billing:Prod"], detail.RowTags.Select(chip => chip.Tag).OrderDescending(StringComparer.Ordinal));

        Assert.Null(project.RemoveCommand);
        detail.EditCommand.Press();
        Assert.Equal(["finance", "env:billing:Prod"], detail.DraftTags.Select(chip => chip.Tag).OrderDescending(StringComparer.Ordinal));
        detail.DraftTags.Single(chip => chip.Tag == "env:billing:Prod").RemoveCommand!.Press();
        detail.SaveCommand.Press();
        detail.SaveCommand.Press();

        Assert.Equal(["env:billing:prod", "finance"], Tags().Order(StringComparer.Ordinal));
        Assert.Equal(revisions + 3, Revisions());
        Assert.Empty(detail.DraftTag);
    }

    [Fact]
    public void A_project_tag_change_names_its_environment_and_fields_first_and_cancelled_writes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        detail.DraftTag = "env:billing:staging";
        detail.AddTagCommand.Press();
        detail.SaveCommand.Press();

        Assert.True(detail.IsConfirmingSave);
        Assert.Equal(
            ["env:billing:staging puts Banking/Checking in billing/staging.", "Joining billing/staging: PIN."],
            detail.SaveLines);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        detail.CancelCommand.Press();
        Assert.False(detail.IsConfirmingSave);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
        Assert.DoesNotContain("env:billing:staging", Tags());

        SaveTag(detail, "env:billing:staging");
        Assert.Contains("env:billing:staging", Tags());
        Assert.Empty(detail.DraftTag);

        detail.EditCommand.Press();
        detail.DraftTag = "work";
        detail.SaveCommand.Press();
        Assert.False(detail.IsConfirmingSave);
        Assert.Contains("work", Tags());
    }

    /// <summary>
    /// A project's tag shows under Details' Projects, so Edit doesn't draw it: Save keeps it through any change to the other tags, typing it again
    /// adds nothing, and leaving Edit with only it there asks about no change.
    /// </summary>
    [Fact]
    public void Edit_draws_no_project_tag_and_Save_keeps_it()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        SaveTag(detail, "env:billing:staging");
        Assert.Equal(["env:billing:staging", "finance"], Tags().Order(StringComparer.Ordinal));
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        Assert.Equal(["finance"], detail.DraftTags.Select(chip => chip.Tag));
        detail.DraftTag = "env:billing:staging";
        detail.AddTagCommand.Press();
        Assert.Equal(["finance"], detail.DraftTags.Select(chip => chip.Tag));
        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        detail.EditCommand.Press();
        detail.DraftTags.Single().RemoveCommand!.Press();
        detail.DraftTag = "work";
        detail.SaveCommand.Press();
        Assert.False(detail.IsConfirmingSave);
        Assert.False(detail.IsEditing);
        Assert.Equal(["env:billing:staging", "work"], Tags().Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Edit's Save, asked to add a project tag, names each variable joining whose value holds a KeePass placeholder by keyword,
    /// since it fills in from the item wherever the variable leaves, and never the value.
    /// </summary>
    [Fact]
    public void A_project_tag_change_names_each_joining_variable_holding_a_placeholder()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_checking, [new FieldWrite("API_URL", "https://{USERNAME}:{S:PIN}@" + _secret)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        detail.EditCommand.Press();
        detail.DraftTag = "env:billing:staging";
        detail.SaveCommand.Press();

        Assert.True(detail.IsConfirmingSave);
        Assert.Equal(
            [
                "env:billing:staging puts Banking/Checking in billing/staging.",
                "Joining billing/staging: API_URL, PIN.",
                "API_URL fills in {USERNAME} and {S:PIN} from Banking/Checking when it leaves.",
            ],
            detail.SaveLines);
        Assert.DoesNotContain(detail.SaveLines, line => line.Contains(_secret, StringComparison.Ordinal) || line.Contains("4321", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refused_tag_writes_nothing_and_says_why()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = File.ReadAllBytes(_vaultPath);

        detail.EditCommand.Press();
        detail.DraftTag = "a,b";
        detail.AddTagCommand.Press();
        Assert.NotNull(context.Entries.Error);
        Assert.DoesNotContain(detail.DraftTags, chip => chip.Tag == "a,b");

        detail.DraftTag = "finance";
        detail.AddTagCommand.Press();
        Assert.Single(detail.DraftTags, chip => chip.Tag == "finance");
        detail.SaveCommand.Press();
        Assert.False(detail.IsEditing);

        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    [Fact]
    public void A_change_over_a_file_something_else_saved_is_refused_and_says_so()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        using (var elsewhere = ClaimedVault.Open(_vaultPath, _master))
        {
            elsewhere.AddEntry(new VaultEntry { Title = "from-the-terminal", Password = "x" });
            elsewhere.Save();
        }

        Add(detail, "LATE", _secret, protect: true);

        Assert.Contains("changed this vault", detail.EditedFields[^1].Problem, StringComparison.Ordinal);
        Assert.Null(context.Entries.Error);
        Assert.DoesNotContain(Fields(), field => field.Name == "LATE");
    }

    /// <summary>A form announces the lines and buttons that read it, or a binding keeps a stale prompt or a live button.</summary>
    [Fact]
    public void Opening_a_form_announces_the_lines_and_buttons_that_read_it()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var raised = new List<string>();
        detail.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        var asked = new List<string>();
        detail.RotateCommand.CanExecuteChanged += (_, _) => asked.Add("rotate");
        detail.SaveCommand.CanExecuteChanged += (_, _) => asked.Add("save");
        detail.AddEditedFieldCommand.CanExecuteChanged += (_, _) => asked.Add("add field");

        detail.EditCommand.Press();

        Assert.Equal(["add field", "rotate", "save"], asked.Order(StringComparer.Ordinal));
        Assert.False(detail.RotateCommand.CanExecute(null));
        Assert.Contains(nameof(EntryDetailViewModel.HasOwnPrimary), raised);
        Assert.Contains(nameof(EntryDetailViewModel.IsEditing), raised);
        Assert.Contains(nameof(EntryDetailViewModel.TitleProblem), raised);
    }

    [Fact]
    public async Task Copying_a_field_goes_through_the_countdown_under_its_name()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        await detail.Fields.Single(field => field.Name == "PIN").CopyValueCommand.PressAsync();

        Assert.Equal("4321", context.Clipboard.Content);
        Assert.True(context.Countdown.IsCounting);
    }

    [Fact]
    public void Letting_go_of_the_pane_empties_its_fields_tags_and_forms()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.BeginAddFieldCommand.Press();
        var added = detail.EditedFields[^1].Value;
        added.Type('x');

        detail.Dispose();

        Assert.Empty(detail.Fields);
        Assert.Empty(detail.Tags);
        Assert.Empty(detail.EditedFields);
        Assert.Equal(0, added.MaskedLength);
    }

    /// <summary>One KEY=value line pasted into Add field names the field and fills its value, its type guessed from both (A10, paste-env-one).</summary>
    [Fact]
    public async Task One_pasted_env_line_names_the_new_field_and_fills_its_value()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.BeginAddFieldCommand.Press();
        var added = detail.EditedFields[^1];

        context.Clipboard.Plant("GITHUB_TOKEN=ghp_8sK2xQ7vTn4LmP0wRb9Z");
        await added.Value.PasteAt(0);

        Assert.Equal("GITHUB_TOKEN", added.Name);
        Assert.False(added.Paste.IsOffered);
        Assert.Equal(FieldType.Secret, added.Type);
        Assert.Equal("ghp_8sK2xQ7vTn4LmP0wRb9Z", added.Value.Compose());
        Assert.Empty(added.Text);
    }

    /// <summary>Several KEY=value lines offer Add N fields, which saves each as a field of its own with its guessed type (A10, paste-env-lines).</summary>
    [Fact]
    public async Task Several_pasted_env_lines_become_one_field_each()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.BeginAddFieldCommand.Press();
        var added = detail.EditedFields[^1];

        context.Clipboard.Plant("GITHUB_TOKEN=ghp_8sK2xQ7vTn4LmP0wRb9Z\nGITHUB_APP_ID=412907\nGITHUB_WEBHOOK_SECRET=whsec_Tq7v9fK2Lm4x\n");
        await added.Value.PasteAt(0);

        Assert.True(added.Paste.IsOffered);
        Assert.Equal("3 lines pasted", added.Paste.Summary);
        Assert.Equal("Add 3 fields", added.Paste.AddLabel);
        Assert.Equal(string.Empty, added.Name);

        added.Paste.AddCommand.Press();
        Assert.True(detail.IsEditing, "adding the pasted lines saved before Save");
        detail.SaveCommand.Press();

        var fields = Fields();
        Assert.Equal(FieldType.Secret, fields.Single(field => field.Name == "GITHUB_TOKEN").Type);
        Assert.All(fields.Where(field => field.Name.StartsWith("GITHUB_", StringComparison.Ordinal)), field => Assert.Equal(FieldTypeGuesser.Guess(field.Name, Read(field.Name)!, isProtected: false), field.Type));
        Assert.Equal("ghp_8sK2xQ7vTn4LmP0wRb9Z", Read("GITHUB_TOKEN"));
        Assert.Equal("412907", Read("GITHUB_APP_ID"));
        Assert.Equal("whsec_Tq7v9fK2Lm4x", Read("GITHUB_WEBHOOK_SECRET"));
        Assert.False(detail.IsEditing);
    }

    /// <summary>Fields added in Edit to an item that had none come back in the order they stood in, pasted or added one at a time, and so do those added next.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Added_fields_are_saved_in_the_order_they_stand_in(bool pasted)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var item = new EntryName(string.Empty, "alone");
        context.Session.Unlocked!.AddEntry(new VaultEntry { Title = item.Title, Password = _secret });
        context.Entries.Reload();
        var detail = context.Open(item);
        await Add("ZEBRA", "APPLE", "MANGO");
        Assert.Equal(["ZEBRA", "APPLE", "MANGO"], Saved());

        await Add("YAK", "BEAR");
        Assert.Equal(["ZEBRA", "APPLE", "MANGO", "YAK", "BEAR"], Saved());

        IEnumerable<string> Saved()
        {
            using var vault = ClaimedVault.Open(_vaultPath, _master);
            return [.. vault.Fields(item)!.Select(field => field.Name)];
        }

        async Task Add(params string[] names)
        {
            detail.BeginAddFieldCommand.Press();

            if (pasted)
            {
                context.Clipboard.Plant(string.Concat(names.Select(name => $"{name}=a value\n")));
                await detail.EditedFields[^1].Value.PasteAt(0);
                detail.EditedFields[^1].Paste.AddCommand.Press();
            }
            else
            {
                foreach (var name in names)
                {
                    if (name != names[0])
                    {
                        detail.AddEditedFieldCommand.Press();
                    }

                    detail.EditedFields[^1].Name = name;
                    detail.EditedFields[^1].Text = "a value";
                }
            }

            Assert.Equal(names, detail.EditedFields.TakeLast(names.Length).Select(row => row.Name));
            detail.SaveCommand.Press();
            Assert.False(detail.IsEditing);
        }
    }

    /// <summary>A new field left empty is not saved, and gives the item no order of its own.</summary>
    [Fact]
    public void An_empty_new_field_changes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        var before = File.ReadAllBytes(_vaultPath);

        detail.BeginAddFieldCommand.Press();
        detail.SaveCommand.Press();

        Assert.False(detail.IsEditing);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    /// <summary>A pasted line whose value takes lines is guessed a Note, and its value goes to the drawn editor, where Edit shows it and Save writes it.</summary>
    [Fact]
    public void A_pasted_line_guessed_a_note_keeps_its_value_in_the_drawn_editor()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.BeginAddFieldCommand.Press();
        var added = detail.AddedFields[^1];

        using var line = new PastedLine("RUNBOOK", "line one\nline two", context.Countdown);
        added.Take(line, typing: false);

        Assert.Equal(FieldType.Note, added.Type);
        Assert.True(added.TakesSecret, "a Note's value is not drawn");
        Assert.True(added.Value.Holds("line one\nline two"), "the Note's lines are not in the drawn editor");
        Assert.Equal(string.Empty, added.Text);

        detail.SaveCommand.Press();
        Assert.Null(context.Entries.Error);
        Assert.Equal("line one\nline two", Read("RUNBOOK"));
    }

    /// <summary>Keep as one value leaves the paste whole for the person to name: a Note's lines, or a Secret when any line reads as one, never less hidden than a line.</summary>
    [Theory]
    [InlineData("DEBUG=true\nHOMEPAGE=https://eu.example.com", FieldType.Note)]
    [InlineData("A=1\nB=2", FieldType.Secret)]
    [InlineData("REGION=eu\nGITHUB_TOKEN=ghp_8sK2xQ7vTn4LmP0wRb9Z\n", FieldType.Secret)]
    public async Task Pasted_env_lines_kept_as_one_value_stay_whole(string pasted, FieldType type)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);
        detail.BeginAddFieldCommand.Press();
        var added = detail.EditedFields[^1];
        context.Clipboard.Plant(pasted);
        await added.Value.PasteAt(0);

        added.Paste.KeepWholeCommand.Press();

        Assert.False(added.Paste.IsOffered);
        Assert.Equal(type, added.Type);
        Assert.Equal(pasted, added.Value.Compose());
        Assert.Equal(string.Empty, added.Text);
        Assert.Equal(string.Empty, added.Name);
    }

    /// <summary>
    /// Details' Changed names who changed the item only where that is known: no one for a change another program made, the person once they
    /// change it in the pane, and an agent, a terminal or a merge the audit log records at that moment.
    /// </summary>
    [Fact]
    public void Changed_names_who_changed_the_item_only_where_it_is_known()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_checking);

        Assert.DoesNotContain(",", detail.ChangedLine, StringComparison.Ordinal);

        Add(detail, "API_KEY", "abc", protect: false);

        Assert.EndsWith(", by you", detail.ChangedLine, StringComparison.Ordinal);

        var at = context.Clock.GetUtcNow();
        var ago = context.Clock.GetUtcNow().AddMinutes(25);
        Assert.Equal("25 minutes ago, by Claude Code", UseText.ChangedAgo(at, ago, new EntryChange(at, "Claude Code", EntryChangeWay.Agent), byYou: true));
        Assert.Equal("25 minutes ago, from a terminal", UseText.ChangedAgo(at, ago, new EntryChange(at, null, EntryChangeWay.Terminal), byYou: false));
        Assert.Equal("25 minutes ago, merged from another program", UseText.ChangedAgo(at, ago, new EntryChange(at, null, EntryChangeWay.Merge), byYou: false));
        Assert.Equal("25 minutes ago", UseText.ChangedAgo(at, ago, null, byYou: false));
        Assert.Equal("13 days ago, by you", UseText.ChangedAgo(at, at.AddDays(13), null, byYou: true));
        Assert.Equal("3 weeks ago, by you", UseText.ChangedAgo(at, at.AddDays(27), null, byYou: true));
        Assert.Equal($"{UseText.Day(at)}, by you", UseText.ChangedAgo(at, at.AddDays(28), null, byYou: true));
    }

    /// <summary>A generated value's row counts as Changed does: days, then weeks, then the day itself.</summary>
    [Fact]
    public void A_generated_values_age_is_told_in_days_then_weeks_then_by_its_day()
    {
        var at = new DateTimeOffset(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

        foreach (var (days, told) in new[] { (6, "6 days ago"), (7, "7 days ago"), (13, "13 days ago"), (14, "2 weeks ago"), (21, "3 weeks ago"), (27, "3 weeks ago"), (28, UseText.Day(at)), (60, UseText.Day(at)) })
        {
            Assert.Equal($"Generated {told}", UseText.GeneratedAgo(at, at.AddDays(days)));
            Assert.Equal($"PIN, generated {told}", UseText.FieldGeneratedAgo("PIN", at, at.AddDays(days)));
        }
    }

    /// <summary>Add field…, then the new row's name, value and protection, then Return, which keeps it.</summary>
    private static void Add(EntryDetailViewModel detail, string name, string value, bool protect)
    {
        detail.BeginAddFieldCommand.Press();
        var added = detail.EditedFields[^1];
        added.Name = name;
        added.TypeChoice = FieldTypeChoice.Of(protect ? FieldType.Secret : FieldType.Text);

        foreach (var c in value)
        {
            added.Value.Type(c);
        }

        detail.SaveCommand.Press();
    }

    private int Revisions()
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        return vault.ReadHistory(_checking)!.Count;
    }

    private IReadOnlyList<EntryField> Fields()
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        return vault.Fields(_checking)!;
    }

    private string? Read(string field)
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        return vault.ReadField(_checking, field);
    }

    private IReadOnlyList<string> Tags()
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        return vault.Tags(_checking)!;
    }

    private static EditedFieldRow Edited(EntryDetailViewModel detail, string field) => detail.EditedFields.Single(row => row.OpenedName == field);
}
