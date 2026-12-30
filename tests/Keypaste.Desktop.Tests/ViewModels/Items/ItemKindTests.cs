using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// An item follows its kind after Save as the New form does: its template's fields among its own rows in the template's order,
/// a known plain field in the clear and every other masked, and Edit offering only the rows its kind uses, a plain value
/// written out and a protected one kept behind its mask, with no placeholder.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ItemKindTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _secret = "SENTINEL-KIND-SECRET-9d41c2";
    private const string _plainSecret = "SENTINEL-PLAIN-SECRET-77ab01";

    private static readonly EntryName _db = new(string.Empty, "billing-db · app_rw");
    private static readonly EntryName _readOnly = new(string.Empty, "billing-db · app_ro");
    private static readonly EntryName _migrator = new(string.Empty, "billing-db · migrator");
    private static readonly EntryName _elsewhere = new(string.Empty, "reports-db");
    private static readonly EntryName _card = new(string.Empty, "Visa");
    private static readonly EntryName _wifi = new(string.Empty, "home wifi");
    private static readonly EntryName _login = new(string.Empty, "github");
    private static readonly EntryName _old = new(string.Empty, "old db");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-kind-").FullName;
    private readonly string _vaultPath;

    public ItemKindTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        Database(vault, _db, "app_rw", "DB.acme.internal", "read/write on billing\nno DDL", ["env:billing:prod"]);
        Database(vault, _readOnly, "app_ro", "db.acme.internal", "read only", ["env:billing:prod", "env:billing:staging"]);
        Database(vault, _migrator, "migrator", "db.acme.internal", "DDL", []);
        Database(vault, _elsewhere, "reporter", "reports.acme.internal", string.Empty, []);
        vault.SetExpiryUnchecked(_migrator, AppClock.Start.AddDays(12));

        vault.CreateEntry(
            new VaultEntry { Title = _card.Title, GroupPath = string.Empty, Kind = ItemKind.Card },
            [new FieldWrite("Security code", "123", Protect: true), new FieldWrite("Number", _secret, Protect: true), new FieldWrite("Cardholder name", "M Okafor", Protect: false), new FieldWrite("Expiration date", "09/29", Protect: false), new FieldWrite("Region", _plainSecret, Protect: false)],
            [ItemKinds.CardTag, "travel"]);
        vault.CreateEntry(new VaultEntry { Title = _wifi.Title, GroupPath = string.Empty, Password = "router-pw", Kind = ItemKind.Wifi }, [new FieldWrite("Network name", "acme-guest", Protect: false)], []);
        vault.CreateEntry(new VaultEntry { Title = _login.Title, GroupPath = string.Empty, Username = "maya", Password = "gh-pw", Url = "https://github.com", Kind = ItemKind.Login }, [new FieldWrite("Email", "maya@acme.dev", Protect: false)], []);
        vault.CreateEntry(
            new VaultEntry { Title = _old.Title, GroupPath = string.Empty, Username = "app", Password = "old-pw", Kind = ItemKind.Database },
            [new FieldWrite(IndexedEntry.HostField, "old.acme.internal", Protect: false), new FieldWrite(NewItemViewModel.ConnectionStringField, "postgres://app:old-pw@old.acme.internal/app", Protect: true)],
            []);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static void Database(Vault vault, EntryName name, string user, string host, string access, IReadOnlyList<string> tags) =>
        vault.CreateEntry(
            new VaultEntry { Title = name.Title, GroupPath = string.Empty, Username = user, Password = "pw-" + user, Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?sslmode={S:SSL mode}", Protect: true),
                new FieldWrite("Access", access, Protect: false),
                new FieldWrite(DatabaseEngines.SslModeField, "verify-full", Protect: false),
                new FieldWrite(DatabaseEngines.DatabaseField, "billing", Protect: false),
                new FieldWrite(DatabaseEngines.PortField, "5432", Protect: false),
                new FieldWrite(IndexedEntry.HostField, host, Protect: false),
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false),
            ],
            tags);

    [Theory]
    [InlineData("Database", "Engine,Host,Port", "Database,SSL mode,Options,DATABASE_URL,Connection string,Access")]
    [InlineData("Server", "Host,Port", "")]
    [InlineData("Card", "Cardholder name,Brand,Number,Expiration date,Security code,PIN", "")]
    [InlineData("Identity", "Name title,First name,Middle name,Last name,Company,Email,Phone,Address,City,State,Postal code,Country", "")]
    [InlineData("SshKey", "Private key,Public key,Fingerprint,Key type", "")]
    [InlineData("Wifi", "Network name", "")]
    [InlineData("Login", "", "")]
    public void The_registry_gives_each_kind_its_template_order(string template, string lead, string trail)
    {
        var choice = TemplateChoice.Of(Enum.Parse<ItemTemplate>(template));

        Assert.Equal(lead.Split(',', StringSplitOptions.RemoveEmptyEntries), choice.Lead.Select(field => field.Name));
        Assert.Equal(trail.Split(',', StringSplitOptions.RemoveEmptyEntries), choice.Trail.Select(field => field.Name));
        Assert.All(TemplateChoice.Kept, kept => Assert.Same(kept, TemplateChoice.For(EntryKinds.Of(new VaultEntry { Title = "x", Kind = kept.Kind }))));
    }

    [Fact]
    public void A_database_items_fields_join_its_card_in_template_order_around_its_user_and_password()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        Assert.Equal(["Engine", "Host", "Port"], detail.LeadFields.Select(row => row.Name));
        Assert.Equal(["Database", "SSL mode"], detail.TrailFields.Select(row => row.Name));
        Assert.Equal(["Access"], detail.UnderAddressFields.Select(row => row.Name));
        Assert.Equal(("SSL", "Always, and check its certificate and name"), (detail.TrailFields[1].DisplayName, detail.TrailFields[1].DisplayValue));
        Assert.Equal((true, $"postgresql://app_rw:{DatabaseForm.Mask}@DB.acme.internal:5432/billing"), (detail.ShowsAddress, detail.AddressShown.Split('?')[0]));
        Assert.Empty(detail.ListedFields);
        Assert.False(detail.HasListedFields);
        Assert.Equal("User", detail.UsernameLabel);
    }

    [Fact]
    public void A_cards_own_fields_lead_in_its_order_and_the_persons_own_stay_under_custom_fields()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_card);

        Assert.Equal(["Cardholder name", "Number", "Expiration date", "Security code"], detail.LeadFields.Select(row => row.Name));
        Assert.Equal(["Region"], detail.ListedFields.Select(row => row.Name));
        Assert.Equal("Username", detail.UsernameLabel);
    }

    /// <summary>A name of the kind's set the template does not offer, such as an imported card's Brand and PIN, is a row of the kind in the set's order on an item that holds it, and never an empty row.</summary>
    [Fact]
    public void A_set_field_the_template_does_not_offer_is_a_row_of_the_kind_only_when_held()
    {
        var imported = new EntryName(string.Empty, "Imported Visa");

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.CreateEntry(
                new VaultEntry { Title = imported.Title, GroupPath = string.Empty, Kind = ItemKind.Card },
                [new FieldWrite("PIN", "1234", Protect: true), new FieldWrite("Number", _secret, Protect: true), new FieldWrite("Brand", "Visa", Protect: false), new FieldWrite("Region", _plainSecret, Protect: false)],
                []);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var held = context.Open(imported);

        Assert.Equal(["Brand", "Number", "PIN"], held.LeadFields.Select(row => row.Name));
        Assert.Equal(["Region"], held.ListedFields.Select(row => row.Name));
        Assert.Equal("Visa", held.LeadFields[0].DisplayValue);

        held.EditCommand.Press();
        Assert.Equal(["Cardholder name", "Brand", "Number", "Expiration date", "Security code", "PIN"], held.EditedLeadFields.Select(row => row.Name));
        held.CancelCommand.Press();

        var bare = context.Open(_card);
        bare.EditCommand.Press();
        Assert.Equal(["Cardholder name", "Number", "Expiration date", "Security code"], bare.EditedLeadFields.Select(row => row.Name));
    }

    /// <summary>A known plain field shows its value; every other unprotected field stays masked and holds none, since imported items often keep a secret in one.</summary>
    [Fact]
    public void Known_plain_fields_show_their_values_and_any_other_unprotected_field_stays_masked()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var card = context.Open(_card);
        var rows = card.Fields.ToDictionary(row => row.Name);

        Assert.True(rows["Cardholder name"].ShowsInClear);
        Assert.Equal("M Okafor", rows["Cardholder name"].DisplayValue);
        Assert.Equal("09/29", rows["Expiration date"].Value);
        Assert.False(rows["Region"].ShowsInClear);
        Assert.Null(rows["Region"].Value);
        Assert.False(rows["Number"].ShowsInClear);
        Assert.Null(rows["Number"].Value);
        Assert.Equal(EntryFieldRow.MaskWidth, rows["Region"].MaskedLength);

        var db = context.Open(_db).Fields.ToDictionary(row => row.Name);
        Assert.Equal(("5432", "DB.acme.internal", "PostgreSQL"), (db["Port"].Value, db["Host"].Value, db["Engine"].Value));
        // Access is a named Note, whose lines show as any note's do.
        Assert.True(db["Access"].IsMultiline);
        Assert.True(db["Access"].ShowsInClear);
        Assert.NotEmpty(db["Access"].DisplayValue!);
        Assert.Null(db["DATABASE_URL"].Value);
    }

    /// <summary>A known name protected is secret again: masked, with no value read.</summary>
    [Fact]
    public void A_known_plain_field_that_is_protected_stays_masked()
    {
        using (var context = new UnlockedScreens(_vaultPath, _master))
        {
            Assert.True(context.Vault.SetFields(_wifi, [new FieldWrite("Network name", "acme-guest", Protect: true)]));
            context.Vault.Save();
        }

        using var reopened = new UnlockedScreens(_vaultPath, _master);
        var row = reopened.Open(_wifi).LeadFields.Single();

        Assert.False(row.ShowsInClear);
        Assert.Null(row.Value);
    }

    [Fact]
    public void A_card_and_an_identity_tag_is_kept_but_never_a_chip_in_the_view_or_in_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_card);

        Assert.Equal(["Credit Card", "travel"], detail.Tags.Select(chip => chip.Tag).Order(StringComparer.Ordinal));
        Assert.Equal(["travel"], detail.RowTags.Select(chip => chip.Tag));

        detail.EditCommand.Press();
        Assert.Equal(["travel"], detail.DraftTags.Select(chip => chip.Tag));
        Assert.Null(detail.EditDraft());
        detail.NewNotes.Replace("renewed");
        detail.SaveCommand.Press();

        Assert.Contains(ItemKinds.CardTag, context.Vault.Tags(_card)!);
        Assert.Equal(EntryKind.Card, detail.Kind);
    }

    [Theory]
    [InlineData("Visa", false, false, false, "Cardholder name,Number,Expiration date,Security code", "")]
    [InlineData("home wifi", false, true, false, "Network name", "")]
    [InlineData("github", true, true, true, "", "")]
    [InlineData("billing-db · app_rw", true, true, false, "", "Access")]
    public void Edit_offers_only_the_rows_the_kind_uses(string title, bool username, bool password, bool url, string lead, string trail)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(new EntryName(string.Empty, title));

        detail.EditCommand.Press();

        Assert.Equal((username, password, url), (detail.EditsUsername, detail.EditsPassword, detail.EditsUrl));
        Assert.Equal(lead.Split(',', StringSplitOptions.RemoveEmptyEntries), detail.EditedLeadFields.Select(row => row.Name));
        Assert.Equal(trail.Split(',', StringSplitOptions.RemoveEmptyEntries), detail.EditedTrailFields.Select(row => row.Name));
        Assert.All(detail.EditedLeadFields.Concat(detail.EditedTrailFields), row => Assert.True(row.IsTemplate));
    }

    /// <summary>A plain known value is in its box to change in place; a protected one, and any other plain one, is never read and keeps its value unless typed over.</summary>
    [Fact]
    public void Edit_opens_every_value_and_an_untouched_secret_writes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_card);

        detail.EditCommand.Press();
        var rows = detail.EditedLeadFields.Concat(detail.EditedFields).ToDictionary(row => row.Name);

        Assert.True(rows["Cardholder name"].TakesText);
        Assert.Equal("M Okafor", rows["Cardholder name"].Text);
        Assert.True(rows["Number"].TakesSecret);
        Assert.Null(rows["Number"].ValuePlaceholder);
        // Edit shows every secret, so each starts as the value it holds, in its buffer and never as text.
        Assert.Equal(string.Empty, rows["Number"].Text);
        Assert.True(rows["Number"].Value.Holds(_secret));
        Assert.True(rows["Region"].TakesSecret);
        Assert.Equal(string.Empty, rows["Region"].Text);
        Assert.True(rows["Region"].Value.Holds(_plainSecret));

        rows["Expiration date"].Text = "10/31";
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal("10/31", context.Vault.ReadField(_card, "Expiration date"));
        Assert.Equal(_secret, context.Vault.ReadField(_card, "Number"));
        Assert.Equal(_plainSecret, context.Vault.ReadField(_card, "Region"));
        Assert.Contains(new EntryField("Expiration date", false, false) { Type = FieldType.Date }, context.Vault.Fields(_card)!);
    }

    [Fact]
    public void A_template_field_the_item_lacks_is_offered_empty_and_left_empty_writes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_wifi);
        Assert.True(detail.ChangeKindCommand.CanExecute(TemplateChoice.Of(ItemTemplate.Card)));
        detail.ChangeKindCommand.Press(TemplateChoice.Of(ItemTemplate.Identity));
        detail = context.Entries.Detail!;

        detail.EditCommand.Press();
        Assert.Equal(["First name", "Last name", "Email", "Phone", "Address"], detail.EditedLeadFields.Select(row => row.Name));
        Assert.True(detail.EditedLeadFields.Single(row => row.Name == "Address").TakesLines);
        Assert.Null(detail.EditDraft());

        detail.EditedLeadFields.Single(row => row.Name == "Email").Text = "it@acme.dev";
        detail.SaveCommand.Press();

        // The unlock typed the item's fields, which keeps their order, so the new field goes last.
        Assert.Equal(["Network name", "Email"], context.Vault.Fields(_wifi)!.Select(field => field.Name));
        Assert.Equal("it@acme.dev", context.Vault.ReadField(_wifi, "Email"));
    }

    /// <summary>Older items whose connections differ stand side by side, a password only as the same one or another; choosing one fills Edit, and only Save writes.</summary>
    [Fact]
    public void Connections_that_differ_stand_side_by_side_until_one_is_chosen_and_saved()
    {
        const string pasted = "postgres://app:other-pw@old.acme.internal/app";
        const string url = "postgresql://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}";
        var three = new EntryName(string.Empty, "three");

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Database(vault, three, "app", "db2.acme.internal", string.Empty, []);
            Assert.True(vault.SetFields(three, [new FieldWrite(DatabaseEngines.UrlField, url, Protect: true), new FieldWrite(DatabaseEngines.ConnectionStringField, pasted, Protect: true)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(three);
        var revisions = context.Vault.ReadHistory(three)!.Count;

        Assert.True(detail.ShowsVersions);
        Assert.Equal("This item holds three different connections", detail.VersionsHeading);
        Assert.Equal(["The fields", "DATABASE_URL", "Connection string"], detail.VersionColumns.Select(column => column.Name));
        var rows = detail.VersionRows.ToDictionary(row => row.Label);
        Assert.Equal(["The saved one", "The saved one", "Another one"], rows["Password"].Cells);
        Assert.Equal(["5432", "Not set", "Not set"], rows["Port"].Cells);
        Assert.Equal([true, true, true, true, false], new[] { "Host", "Port", "Password", "SSL", "User" }.Select(label => rows[label].Differs));
        Assert.DoesNotContain(detail.VersionRows.SelectMany(row => row.Cells), cell => cell.Contains("pw", StringComparison.Ordinal));
        Assert.False(detail.ShowsAddress || detail.ShowsUsernameRow || detail.ShowsPasswordRow);
        Assert.Empty(detail.LeadFields);

        // Edit without a choice changes only what isn't the connection.
        detail.EditCommand.Press();
        Assert.Null(detail.DatabaseEdit);
        detail.NewNotes.Replace("a note");
        detail.SaveCommand.Press();
        Assert.Equal(url, context.Vault.ReadField(three, DatabaseEngines.UrlField));
        Assert.True(detail.ShowsVersions);

        detail.VersionColumns[2].UseCommand.Press();
        Assert.Equal(("old.acme.internal", "app", true), (detail.DatabaseEdit!.Host, detail.DatabaseEdit.DatabaseName, detail.NewPassword.Holds("other-pw")));
        Assert.Equal("Filled from Connection string. Saving writes DATABASE_URL again. Saving removes Connection string, which stays in the item's history.", detail.DatabaseEdit.PasteNote);
        detail.CancelCommand.Press();
        Assert.Equal(url, context.Vault.ReadField(three, DatabaseEngines.UrlField));

        detail.VersionColumns[0].UseCommand.Press();
        detail.SaveCommand.Press();
        Assert.Null(context.Entries.Error);
        Assert.Equal("postgresql://app:pw-app@db2.acme.internal:5432/billing?sslmode=verify-full", DatabaseItem.Read(context.Vault, three)!.Address);
        Assert.Null(context.Vault.ReadField(three, DatabaseEngines.ConnectionStringField));
        Assert.True(detail.ShowsAddress);
        Assert.Equal(revisions + 2, context.Vault.ReadHistory(three)!.Count);
    }

    /// <summary>Choosing an address that can't be read takes the rows out of the item, so the form names them before Save, which keeps them in history.</summary>
    [Fact]
    public void Choosing_an_address_that_cant_be_read_says_which_rows_go()
    {
        const string address = "postgresql://app:5ecr?t@db.internal/app";

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_db, [new FieldWrite(DatabaseEngines.UrlField, address, Protect: true)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        detail.VersionColumns[1].UseCommand.Press();

        Assert.Contains("Saving takes Host, Port, Database, SSL out of the item, since keypaste can't read them in this address. The item's history keeps them.", detail.DatabaseEdit!.PasteNote, StringComparison.Ordinal);
        Assert.Equal((string.Empty, string.Empty), (detail.DatabaseEdit.Port, detail.DatabaseEdit.DatabaseName));
        detail.SaveCommand.Press();
        Assert.Equal(address, context.Vault.ReadField(_db, DatabaseEngines.UrlField));
        Assert.Null(context.Vault.ReadField(_db, IndexedEntry.HostField));
        Assert.Equal("pw-app_rw", context.Vault.Find(_db)!.Password);
    }

    /// <summary>A pasted string something else reads stays through a save, and the form names what reads it.</summary>
    [Fact]
    public void A_pasted_string_something_reads_stays_through_a_save()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_old, [new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(DatabaseEngines.DatabaseField, "app", Protect: false), new FieldWrite("MIGRATE_URL", "{S:Connection string}", Protect: true)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_old);
        Assert.Equal(DatabaseLead.Fields, detail.Lead);

        detail.EditCommand.Press();
        Assert.Equal("Connection string stays, since MIGRATE_URL uses it.", detail.DatabaseEdit!.PasteNote);
        detail.SaveCommand.Press();

        Assert.NotNull(context.Vault.ReadField(_old, DatabaseEngines.ConnectionStringField));
        Assert.True(context.Vault.AddressFollowsFields(_old));
    }

    /// <summary>A text nobody can read is kept, shown hidden with Copy, and goes only once the person fills in a connection.</summary>
    [Fact]
    public async Task An_unread_paste_is_kept_until_it_is_replaced()
    {
        var name = new EntryName(string.Empty, "warehouse");

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.CreateEntry(new VaultEntry { Title = name.Title, Kind = ItemKind.Database }, [new FieldWrite(DatabaseEngines.ConnectionStringField, "dsn hunter2", Protect: true)], []);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(name);
        Assert.True(detail.ShowsPasteOnly);
        Assert.Equal("dsn hunter2", detail.AddressSource.Reveal());
        await detail.CopyAddressCommand.PressAsync();
        Assert.Null(context.Entries.Error);

        detail.EditCommand.Press();
        detail.NewNotes.Replace("a note");
        detail.SaveCommand.Press();
        Assert.Equal("dsn hunter2", context.Vault.ReadField(name, DatabaseEngines.ConnectionStringField));

        detail.EditCommand.Press();
        detail.DatabaseEdit!.EngineChoice = "PostgreSQL";
        detail.DatabaseEdit.Host = "wh.internal";
        detail.SaveCommand.Press();
        Assert.Null(context.Vault.ReadField(name, DatabaseEngines.ConnectionStringField));
        Assert.Equal("postgresql://wh.internal", DatabaseItem.Read(context.Vault, name)!.Address);
    }

    /// <summary>An address written by hand keeps its placeholders through an edit, and its parts never reach the fields as placeholders of themselves.</summary>
    [Fact]
    public void An_address_written_by_hand_keeps_its_placeholders()
    {
        const string byHand = "postgresql://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}?options=-c%20search_path%3Dnews";

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_db, new ItemEdit { Fields = [new FieldEdit(DatabaseEngines.UrlField, DatabaseEngines.UrlField, byHand)], AddressFollowsFields = false }).Outcome);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        Assert.Equal((DatabaseLead.Address, false), (detail.Lead, detail.AddressHoldsPassword));
        Assert.Equal($"postgresql://app_rw:{DatabaseForm.Mask}@DB.acme.internal/billing?{DatabaseForm.Mask}", detail.AddressShown);

        detail.EditCommand.Press();
        Assert.Null(detail.EditDraft());
        Assert.True(detail.DatabaseEdit!.KeptAddress.Holds(byHand));
        detail.DatabaseEdit.KeptAddress.Replace(byHand + "&connect_timeout=5");
        Assert.True(detail.NewPassword.Holds("pw-app_rw"));
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal(byHand + "&connect_timeout=5", context.Vault.ReadField(_db, DatabaseEngines.UrlField));
        Assert.Equal(("DB.acme.internal", "billing", "pw-app_rw"), (context.Vault.ReadField(_db, IndexedEntry.HostField), context.Vault.ReadField(_db, DatabaseEngines.DatabaseField), context.Vault.Find(_db)!.Password));
        Assert.False(context.Vault.AddressFollowsFields(_db));
    }

    /// <summary>A new list of hosts, each with its port, takes the port apart from the other users too, and an item whose address was kept is left as it is.</summary>
    [Fact]
    public void Updating_the_other_users_leaves_each_with_an_address()
    {
        const string kept = "jdbc:postgresql://db.acme.internal:5432/billing";

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_migrator, new ItemEdit { Fields = [new FieldEdit(DatabaseEngines.UrlField, DatabaseEngines.UrlField, kept)], AddressFollowsFields = false }).Outcome);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        detail.EditCommand.Press();
        Assert.Equal(1, detail.DatabaseEdit!.OtherUsers);
        detail.DatabaseEdit.Host = "one:5440,two:5440";
        detail.DatabaseEdit.UpdatesOtherUsers = true;
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal("postgresql://app_ro:pw-app_ro@one:5440,two:5440/billing?sslmode=verify-full", DatabaseItem.Read(context.Vault, _readOnly)!.Address);
        Assert.Null(context.Vault.ReadField(_readOnly, DatabaseEngines.PortField));
        Assert.Equal(("db.acme.internal", kept), (context.Vault.ReadField(_migrator, IndexedEntry.HostField), DatabaseItem.Read(context.Vault, _migrator)!.Address));
    }

    /// <summary>Edit writes the address and the other options protected, though another app left them bare.</summary>
    [Fact]
    public void Edit_protects_the_address_and_the_other_options()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.True(vault.SetFields(_db, [new FieldWrite(DatabaseEngines.UrlField, vault.ReadField(_db, DatabaseEngines.UrlField)! + "&a=b", Protect: false), new FieldWrite(KindFieldNames.Options, "a=b", Protect: false)]));
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        detail.EditCommand.Press();
        detail.DatabaseEdit!.Options.Replace("a=c");
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.All([DatabaseEngines.UrlField, KindFieldNames.Options], name => Assert.True(context.Vault.Fields(_db)!.Single(field => field.Name == name).IsProtected, name));
    }

    /// <summary>Another user gets the server's certificate and other settings, and never the certificate, key or option that signs this user in.</summary>
    [Fact]
    public void Another_user_gets_all_the_connection_needs_but_what_signs_in()
    {
        var name = new EntryName(string.Empty, "billing");
        const string address = "postgresql://app:pw@billing.internal:5433/billing?sslmode=verify-full&sslrootcert=/ca.pem&sslcert=/me.pem&sslkey=/me.key&sslpassword=hunter2&connect_timeout=5";
        var read = DatabaseConnection.TryParse(address)!;

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.CreateEntry(
                new VaultEntry { Title = name.Title, Username = "app", Password = "pw", Kind = ItemKind.Database },
                [
                    new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, read.Host, Protect: false), new FieldWrite(DatabaseEngines.PortField, read.Port, Protect: false),
                    new FieldWrite(DatabaseEngines.DatabaseField, "billing", Protect: false), new FieldWrite(DatabaseEngines.SslModeField, "verify-full", Protect: false),
                    new FieldWrite(KindFieldNames.Options, read.Options, Protect: true), new FieldWrite(DatabaseEngines.UrlField, read.Template()!, Protect: true),
                ],
                [], totp: null, addressFollows: true);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        context.Open(name).AddUserCommand.Press();
        var form = context.Entries.NewItem!;

        Assert.Equal($"postgresql://billing.internal:5433/billing?sslmode=verify-full&sslrootcert=/ca.pem&{DatabaseForm.Mask}", form.Database!.AddressShown);
        Assert.Equal("The connection comes from billing, without the settings that signed its user in. The user and password are missing.", form.Database.PasteNote);
        form.Title = "billing reports";
        form.Database.Username = "reports";
        context.Entries.ConfirmAddCommand.Press();

        Assert.Equal("postgresql://reports@billing.internal:5433/billing?sslmode=verify-full&sslrootcert=/ca.pem&connect_timeout=5", DatabaseItem.Read(context.Vault, new EntryName(string.Empty, "billing reports"))!.Address);
    }

    /// <summary>Every change made in Edit is in the address at once: engine, user, password, port, database, SSL and options, a first one or a last one.</summary>
    [Fact]
    public void Editing_a_database_writes_its_address_again()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_elsewhere);
        detail.EditCommand.Press();
        var form = detail.DatabaseEdit!;
        Assert.False(form.IsChanged);
        Assert.Null(detail.EditDraft());

        form.EngineChoice = "MySQL";
        form.Username = "re porter";
        detail.NewPassword.Replace("a/b@c");
        form.DatabaseName = string.Empty;
        form.Options.Replace("charset=utf8mb4");
        Assert.Equal($"mysql://re%20porter:{DatabaseForm.Mask}@reports.acme.internal/?ssl-mode=VERIFY_IDENTITY&{DatabaseForm.Mask}", form.AddressShown);
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal("mysql://re%20porter:a%2Fb%40c@reports.acme.internal/?ssl-mode=VERIFY_IDENTITY&charset=utf8mb4", detail.AddressSource.Reveal());
        Assert.Equal("mysql://{USERNAME}:{PASSWORD}@{S:Host}/?ssl-mode={S:SSL mode}&charset=utf8mb4", context.Vault.ReadField(_elsewhere, DatabaseEngines.UrlField));
        Assert.DoesNotContain(context.Vault.Fields(_elsewhere)!, field => field.Name is DatabaseEngines.PortField or DatabaseEngines.DatabaseField);
    }

    [Fact]
    public void A_database_item_lists_the_users_on_its_server_and_no_other()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        Assert.True(detail.ShowsServer);
        Assert.Equal("DB.acme.internal:5432", detail.ServerAddress);
        Assert.Equal("3 users on this server", detail.ServerCount);
        Assert.Equal(["app_ro", "app_rw", "migrator"], detail.ServerUsers.Select(row => row.Label));
        Assert.Equal([false, true, false], detail.ServerUsers.Select(row => row.IsThis));
        Assert.Equal(
            ["read only · billing:prod, billing:staging", "read/write on billing · billing:prod", "DDL · expires in 12 days"],
            detail.ServerUsers.Select(row => row.Detail));
        Assert.Equal("1 user on this server", context.Open(_elsewhere).ServerCount);
        Assert.False(context.Open(_card).ShowsServer);

        detail = context.Open(_db);
        detail.ServerUsers[0].OpenCommand.Press();
        Assert.Equal(_readOnly.Title, context.Entries.Detail!.Title);
    }

    /// <summary>Add another user… copies the connection and leaves the user and password for the person, so nothing secret is copied.</summary>
    [Fact]
    public void Add_another_user_copies_the_connection_and_leaves_user_and_password_blank()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.AddUserCommand.Press();
        var form = context.Entries.NewItem!;

        Assert.Equal(ItemTemplate.Database, form.Template);
        var database = form.Database!;
        Assert.Equal(("PostgreSQL", "DB.acme.internal", "5432", "billing", string.Empty), (database.EngineChoice, database.Host, database.Port, database.DatabaseName, database.Username));
        Assert.Equal("Always, and check its certificate and name", database.Ssl!.Label);
        Assert.Equal("The connection comes from billing-db · app_rw. Only the user and password are missing.", database.PasteNote);
        Assert.Equal("Another user on DB.acme.internal", form.SubLine);
        Assert.False(form.Password.HasValue);
        Assert.Null(form.UnsavedDraft);

        form.Title = "billing-db · analyst";
        database.Username = "analyst";
        context.Entries.ConfirmAddCommand.Press();

        var created = new EntryName(string.Empty, "billing-db · analyst");
        Assert.Equal("analyst", context.Vault.Find(created)!.Username);
        Assert.Equal(4, DatabaseServers.Of(context.Vault, created)!.Users.Count);
    }

    [Fact]
    public void Changing_a_host_offers_to_update_the_other_users_on_the_server()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        Assert.False(detail.DatabaseEdit!.OffersOtherUsers);

        detail.DatabaseEdit.Host = "db2.acme.internal";
        Assert.True(detail.DatabaseEdit.OffersOtherUsers);
        Assert.Equal("Update the other users (2) to this host and port", detail.DatabaseEdit.OtherUsersLabel);

        detail.DatabaseEdit.UpdatesOtherUsers = true;
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.All([_db, _readOnly, _migrator], name => Assert.Equal("db2.acme.internal", context.Vault.ReadField(name, IndexedEntry.HostField)));
        Assert.Equal("reports.acme.internal", context.Vault.ReadField(_elsewhere, IndexedEntry.HostField));
        Assert.Equal(3, DatabaseServers.Of(context.Vault, _db)!.Users.Count);
    }

    [Fact]
    public void Changing_a_host_without_the_offer_changes_only_this_item()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        detail.DatabaseEdit!.Host = "db2.acme.internal";
        detail.SaveCommand.Press();

        Assert.Equal("db2.acme.internal", context.Vault.ReadField(_db, IndexedEntry.HostField));
        Assert.Equal("db.acme.internal", context.Vault.ReadField(_readOnly, IndexedEntry.HostField));
        Assert.Single(DatabaseServers.Of(context.Vault, _db)!.Users);
    }

    [Fact]
    public void Edit_sets_and_clears_a_database_users_expiry()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        Assert.True(detail.ShowsExpiryEdit);
        Assert.Null(detail.DraftExpires);
        detail.DraftExpires = new DateTime(2027, 3, 1);
        detail.SaveCommand.Press();

        // The day chosen is the last one it works: it expires as that day ends, where the person is.
        Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(new DateTime(2027, 3, 1, 23, 59, 59), DateTimeKind.Local)), context.Vault.ReadTimes(_db)!.Expires);

        detail.EditCommand.Press();
        Assert.Equal(new DateTime(2027, 3, 1), detail.DraftExpires);
        detail.ClearExpiresCommand.Press();
        detail.SaveCommand.Press();

        Assert.Null(context.Vault.ReadTimes(_db)!.Expires);
        Assert.False(context.Open(_card).ShowsExpiryEdit);
    }

    /// <summary>A port cleared for this user is cleared for the others it is moved with, so none keeps the old one with the new host; an emptied host is no new one.</summary>
    [Fact]
    public void Updating_the_other_users_gives_them_the_same_port_or_none()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        detail.DatabaseEdit!.Host = "db2.acme.internal";
        detail.DatabaseEdit.Port = string.Empty;
        detail.DatabaseEdit.UpdatesOtherUsers = true;
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.All([_db, _readOnly, _migrator], name => Assert.Equal(("db2.acme.internal", null), (context.Vault.ReadField(name, IndexedEntry.HostField), context.Vault.ReadField(name, DatabaseEngines.PortField))));
        Assert.Equal("postgresql://app_ro:pw-app_ro@db2.acme.internal/billing?sslmode=verify-full", DatabaseItem.Read(context.Vault, _readOnly)!.Address);
        Assert.All([_readOnly, _migrator], name => Assert.False(context.Vault.Fields(name)!.Single(field => field.Name == IndexedEntry.HostField).IsProtected));
    }

    /// <summary>A database's Generate, in New and in Edit, opens the one window for its password, whose Apply fills the row and the address.</summary>
    [Fact]
    public void A_databases_Generate_fills_its_password_from_the_one_window()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        detail.EditCommand.Press();
        detail.DatabaseEdit!.OpenGeneratorCommand.Execute(null);

        var shown = detail.Generators.Shown!;
        Assert.Same(detail.NewPassword, shown.Target);
        shown.UseCommand.Press();

        Assert.Null(detail.Generators.Shown);
        Assert.True(detail.DatabaseEdit.Password.IsGenerated && detail.DatabaseEdit.IsChanged is false && detail.EditDraft() is not null);
        detail.SaveCommand.Press();
        var saved = context.Vault.Find(_db)!.Password;
        Assert.NotEqual("pw-app_rw", saved);
        Assert.Equal($"postgresql://app_rw:{saved}@DB.acme.internal:5432/billing?sslmode=verify-full", DatabaseItem.Read(context.Vault, _db)!.Address);
    }

    /// <summary>Paste address while Rotate's window is open closes that window and keeps the edit it opened, even where only the password differs.</summary>
    [Fact]
    public async Task An_address_pasted_beside_Rotates_window_keeps_the_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        detail.GeneratePasswordCommand.Press();
        Assert.NotNull(detail.Generators.Shown);

        context.Clipboard.Plant("postgresql://app_rw:n3w-pw@DB.acme.internal:5432/billing?sslmode=verify-full");
        await detail.DatabaseEdit!.PasteCommand.PressAsync();

        Assert.Null(detail.Generators.Shown);
        Assert.True(detail.IsEditing && detail.NewPassword.Holds("n3w-pw"));
    }

    /// <summary>Symbols are left out of a database's generated password only while the item is a database; changed to another kind, the generator's default is back.</summary>
    [Fact]
    public void Leaving_the_database_kind_brings_the_generators_symbols_back()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        Assert.False(Offered());

        detail.ChangeKindCommand.Press(TemplateChoice.Of(ItemTemplate.Login));

        Assert.Equal(EntryKind.Login, detail.Kind);
        Assert.True(Offered());

        bool Offered()
        {
            detail.GeneratePasswordCommand.Press();
            var symbols = detail.Generators.Shown!.Generator.Symbols;
            detail.CancelCommand.Press();
            return symbols;
        }
    }
}
