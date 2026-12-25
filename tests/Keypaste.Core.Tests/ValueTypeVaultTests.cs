using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The type a vault keeps for a value with the whole decision on: decided at the update and at each new value, never over a type the person
/// picked, and never from hidden to shown by an older keypaste, another program or a new name.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ValueTypeVaultTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _token = "0123456789abcdef0123456789abcdef";
    private const string _layoutKey = "keypaste.fields";
    private const string _setupUri = "otpauth://totp/GitHub:sam?secret=JBSWY3DPEHPK3PXP&issuer=GitHub";

    private static readonly EntryName _item = new("work", "Acme");
    private static readonly DateTime _later = new(2036, 7, 26, 14, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-value-types-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_guess_is_decided_again_with_each_new_value_both_ways(bool byEdit)
    {
        using var vault = Created(new FieldWrite("PORT", "3000", Protect: false, Type: FieldType.Text, TypeGuessed: true), new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true));

        Write(vault, "PORT", _token, byEdit);
        Write(vault, "Contact", _token, byEdit);
        Assert.Equal(Guessed("PORT", FieldType.Secret), Field(vault, "PORT"));
        Assert.Equal(Guessed("Contact", FieldType.Secret), Field(vault, "Contact"));
        Assert.Equal(FieldType.Secret, vault.TypeOfCustom(_item, "PORT"));

        Write(vault, "PORT", "3000", byEdit);
        Write(vault, "Contact", "https://example.com/?q=1", byEdit);
        Assert.Equal(Guessed("PORT", FieldType.Text), Field(vault, "PORT"));
        Assert.Equal(Guessed("Contact", FieldType.Url), Field(vault, "Contact"));

        // The type is this computer's own decision, so nothing waits for a confirmation.
        Assert.Equal(FieldType.Text, vault.TypeOfCustom(_item, "PORT"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_type_the_person_picked_stays_whatever_the_value_becomes(bool byEdit)
    {
        using var vault = Created(new FieldWrite("PORT", _token, Type: FieldType.Secret), new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text), new FieldWrite("Deploy", "x", Type: FieldType.PrivateKey));

        Write(vault, "PORT", "3000", byEdit);
        Write(vault, "Region", _token, byEdit);
        Write(vault, "Deploy", "https://example.com/", byEdit);

        Assert.Equal(new EntryField("PORT", true, false) { Type = FieldType.Secret }, Field(vault, "PORT"));
        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Text }, Field(vault, "Region"));
        Assert.Equal(new EntryField("Deploy", true, false) { Type = FieldType.PrivateKey }, Field(vault, "Deploy"));
    }

    /// <summary>A looser type named in the terminal stays marked as a guess until the app confirms it, and is still the person's pick.</summary>
    [Fact]
    public void A_type_named_in_the_terminal_stays_whatever_the_value_becomes()
    {
        using var vault = Created(new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text, TypeGuessed: true));

        Write(vault, "Region", "us", byEdit: false);

        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Text, IsTypeGuessed = true }, Field(vault, "Region"));
    }

    /// <summary>Until the switch is on, a new value may hide a field and never show one.</summary>
    [Fact]
    public void With_the_switch_off_a_new_value_only_ever_hides()
    {
        using var vault = Created(new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true));
        vault.ShowsKnownValues = false;

        Write(vault, "Contact", _token, byEdit: false);
        Assert.Equal(Guessed("Contact", FieldType.Secret), Field(vault, "Contact"));

        Write(vault, "Contact", "sam@example.com", byEdit: false);
        Assert.Equal(Guessed("Contact", FieldType.Secret), Field(vault, "Contact"));
    }

    [Fact]
    public void A_projects_variable_is_decided_as_it_is_set()
    {
        using var vault = Created();
        var store = new EnvStore(vault);

        Assert.True(store.Set("shop", "dev", "PORT", "3000").WritesAnything);
        var port = new EntryName("env/shop", "PORT");
        Assert.Equal(Guessed("PORT", FieldType.Text), vault.Fields(port)!.Single());

        Assert.True(store.Set("shop", "dev", "PORT", _token).WritesAnything);
        Assert.Equal(Guessed("PORT", FieldType.Secret), vault.Fields(port)!.Single());

        Assert.True(store.Set("shop", "dev", "PORT", "3001").WritesAnything);
        Assert.Equal(Guessed("PORT", FieldType.Text), vault.Fields(port)!.Single());
    }

    /// <summary>
    /// 1.0.2 protected every variable, so the update looks past that flag for a project's variables alone, in the save that writes the format;
    /// any other item's protected field was somebody's choice.
    /// </summary>
    [Fact]
    public void The_update_shows_a_projects_well_known_settings_in_its_one_save()
    {
        var path = UpgradeFixture.Copy(_directory);
        ForeignEdit.InFile(path, UpgradeFixture.Password, database =>
        {
            Entry(database, UpgradeFixture.Home.Title).Strings.Set("PORT", new ProtectedString(true, "3000"));
            Entry(database, UpgradeFixture.Home.Title).Strings.Set("LOG_LEVEL", new ProtectedString(true, _token));
            Entry(database, UpgradeFixture.Stripe.Title).Strings.Set("Login page", new ProtectedString(true, "https://example.com/"));
            Entry(database, UpgradeFixture.Stripe.Title).Strings.Set("Docs", new ProtectedString(false, "https://example.com/?q=1"));
        });

        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            vault.ShowsKnownValues = true;
            Assert.NotNull(VaultUpgrade.Run(vault));
        }

        using var upgraded = ClaimedVault.Open(path, UpgradeFixture.Password);
        Assert.Null(VaultUpgrade.Run(upgraded));
        Assert.Equal(Guessed("PORT", FieldType.Text), Variable("PORT"));
        Assert.Equal(Guessed("api_url", FieldType.Url), Variable("api_url"));
        Assert.Equal(Guessed("LOG_LEVEL", FieldType.Secret), Variable("LOG_LEVEL"));
        Assert.Equal(Guessed("API_KEY", FieldType.Secret), Variable("API_KEY"));
        Assert.Equal(Guessed("DATABASE_URL", FieldType.Secret), Variable("DATABASE_URL"));
        Assert.Equal(Guessed("Login page", FieldType.Secret), upgraded.Fields(UpgradeFixture.Stripe)!.Single(field => field.Name == "Login page"));
        Assert.Equal(Guessed("Docs", FieldType.Url), upgraded.Fields(UpgradeFixture.Stripe)!.Single(field => field.Name == "Docs"));

        EntryField Variable(string name) => upgraded.Fields(new EntryName("env/shop", name))!.Single();
    }

    /// <summary>With the switch off, the same update shows none of a project's variables.</summary>
    [Fact]
    public void The_update_shows_no_variable_with_the_switch_off()
    {
        var path = UpgradeFixture.Copy(_directory);
        ForeignEdit.InFile(path, UpgradeFixture.Password, database => Entry(database, UpgradeFixture.Home.Title).Strings.Set("PORT", new ProtectedString(true, "3000")));

        using var vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        vault.ShowsKnownValues = false;
        VaultUpgrade.Run(vault);

        Assert.All(["PORT", "api_url"], name => Assert.Equal(Guessed(name, FieldType.Secret), vault.Fields(new EntryName("env/shop", name))!.Single()));
    }

    /// <summary>1.0.2 drops every type it does not know when it writes an item's fields; the types come back from the version it kept.</summary>
    [Fact]
    public void An_edit_by_1_0_2_keeps_every_type()
    {
        using (var vault = Created(
            new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Secret),
            new FieldWrite("Runbook", "one\ntwo", Protect: false, Type: FieldType.Note),
            new FieldWrite("Deploy", "x", Type: FieldType.PrivateKey),
            new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text),
            new FieldWrite("PORT", "3000", Protect: false, Type: FieldType.Text, TypeGuessed: true)))
        {
            vault.Save();
        }

        EditIn102(entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));
        Assert.DoesNotContain("secret", LayoutIn(), StringComparison.Ordinal);

        using var opened = Opened();
        Assert.Equal(new EntryField("Contact", false, false) { Type = FieldType.Secret }, Field(opened, "Contact"));
        Assert.Equal(new EntryField("Runbook", false, false) { Type = FieldType.Note }, Field(opened, "Runbook"));
        Assert.Equal(new EntryField("Deploy", true, false) { Type = FieldType.PrivateKey }, Field(opened, "Deploy"));
        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Text }, Field(opened, "Region"));
        Assert.Equal(Guessed("PORT", FieldType.Text), Field(opened, "PORT"));
    }

    /// <summary>1.0.2 keeps a shown type for any value it writes there, so a guess it wrote over is decided again.</summary>
    [Fact]
    public void A_secret_1_0_2_writes_over_a_shown_guess_is_hidden()
    {
        using (var vault = Created(new FieldWrite("PORT", "3000", Protect: false, Type: FieldType.Text, TypeGuessed: true)))
        {
            vault.Save();
        }

        EditIn102(entry => entry.Strings.Set("PORT", new ProtectedString(false, _token)));
        EditIn102(entry => entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, "kim")));

        using var opened = Opened();
        Assert.Equal(new EntryField("PORT", false, false) { Type = FieldType.Secret, IsTypeGuessed = true }, Field(opened, "PORT"));
    }

    /// <summary>A hidden field another program renamed stays hidden, its type following when the value says which it was.</summary>
    [Theory]
    [InlineData("sam@example.com", false)]
    [InlineData("kim@example.com", true)]
    public void A_field_renamed_in_another_app_stays_hidden(string value, bool isGuessed)
    {
        using (var vault = Created(new FieldWrite("Private address", "sam@example.com", Protect: false, Type: FieldType.Secret)))
        {
            vault.Save();
        }

        ForeignEdit.Apply(VaultPath, _master, _item.Title, _later, entry =>
        {
            entry.Strings.Remove("Private address");
            entry.Strings.Set("Contact", new ProtectedString(false, value));
        });

        using var opened = Opened();
        Assert.Equal(new EntryField("Contact", false, false) { Type = FieldType.Secret, IsTypeGuessed = isGuessed }, Field(opened, "Contact"));
    }

    /// <summary>What this computer knows a field by follows a rename made in keypaste or in another app, before its records are read or after.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_kept_private_kind_follows_a_rename(bool inAnotherApp, bool loadedFirst)
    {
        using (var vault = Created(new FieldWrite("Deploy", "note to self", Protect: false, Type: FieldType.Text)))
        {
            vault.Save();
        }

        if (inAnotherApp)
        {
            ForeignEdit.Apply(VaultPath, _master, _item.Title, _later, entry =>
            {
                entry.Strings.Remove("Deploy");
                entry.Strings.Set("Release", new ProtectedString(false, "note to self"));
            });
        }

        using var opened = Opened();
        var records = new Dictionary<string, FieldType>(StringComparer.Ordinal) { [AgentRules.RecordKey(opened.EntryUuid(_item)!, "Deploy")] = FieldType.PrivateKey };

        if (loadedFirst)
        {
            opened.Types.Load(records, full: false);
        }

        if (!inAnotherApp)
        {
            opened.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Deploy", "Release")] });
        }

        if (!loadedFirst)
        {
            opened.Types.Load(records, full: false);
        }

        Assert.Equal(FieldType.PrivateKey, opened.TypeOfCustom(_item, "Release"));
        Assert.Contains(AgentRules.RecordKey(opened.EntryUuid(_item)!, "Release"), opened.Types.Seen.Keys);
    }

    /// <summary>A new name alone hides a guess the name now says is secret, and shows none.</summary>
    [Fact]
    public void A_rename_in_keypaste_can_hide_a_guess_and_never_shows_one()
    {
        using var vault = Created(new FieldWrite("PORT", "3000", Protect: false, Type: FieldType.Text, TypeGuessed: true), new FieldWrite("Number", "3001", Type: FieldType.Secret, TypeGuessed: true));

        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("PORT", "Door code")] });
        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Number", "PORT")] });

        Assert.Equal(Guessed("Door code", FieldType.Secret), Field(vault, "Door code"));
        Assert.Equal(Guessed("PORT", FieldType.Secret), Field(vault, "PORT"));
    }

    /// <summary>A command reads a vault without typing its fields first, so a setup key another program just added gives only its code there too.</summary>
    [Fact]
    public void A_setup_key_in_an_untyped_field_gives_only_its_code()
    {
        using (var vault = Created(new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text)))
        {
            vault.Save();
        }

        ForeignEdit.Apply(VaultPath, _master, _item.Title, _later, entry =>
        {
            entry.Tags.Add("env:shop");
            entry.Strings.Set("SIGN_IN", new ProtectedString(true, _setupUri));
            entry.Strings.Set("DEPLOY", new ProtectedString(true, "-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----"));
        });

        using var read = Vault.OpenReadOnly(VaultPath, _master);
        Assert.Null(read.Fields(_item)!.Single(field => field.Name == "SIGN_IN").Type);
        Assert.Equal(FieldType.OneTimeCode, read.TypeOfCustom(_item, "SIGN_IN"));
        Assert.Equal(FieldType.PrivateKey, read.TypeOfCustom(_item, "DEPLOY"));
        Assert.Equal(FieldType.Secret, read.TypeOfCustom(_item, "gone"));

        var entry = read.ReadEnvSnapshot().Entries.Single(entry => entry.Name.Title == _item.Title);
        Assert.Equal((FieldType.OneTimeCode, FieldType.PrivateKey), (entry.TypeOf("SIGN_IN"), entry.TypeOf("DEPLOY")));
    }

    private Vault Created(params FieldWrite[] fields)
    {
        var vault = ClaimedVault.Create(VaultPath, _master);
        vault.ShowsKnownValues = true;
        vault.CreateGroup(string.Empty, _item.GroupPath, out _);
        vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title }, fields, []);
        return vault;
    }

    private Vault Opened()
    {
        var vault = ClaimedVault.Open(VaultPath, _master);
        vault.ShowsKnownValues = true;
        VaultUpgrade.Run(vault);
        return vault;
    }

    private static void Write(Vault vault, string field, string value, bool byEdit)
    {
        if (byEdit)
        {
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit(field, field, value)] }).Outcome);
            return;
        }

        Assert.True(vault.SetFields(_item, [new FieldWrite(field, value)]));
    }

    private static EntryField Field(Vault vault, string name) => vault.Fields(_item)!.Single(field => field.Name == name);

    private static EntryField Guessed(string name, FieldType type) =>
        new(name, FieldWrite.ProtectsNew(type), false) { Type = type, IsTypeGuessed = true };

    private static PwEntry Entry(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);

    private string LayoutIn() => ForeignEdit.Read(VaultPath, _master, database => Entry(database, _item.Title).CustomData.Get(_layoutKey));

    private void EditIn102(Action<PwEntry> edit) => EditIn102(VaultPath, _master, _item.Title, _later, edit);

    /// <summary>An edit as keypaste 1.0.2 saves one: a version of the item as it was, then its fields' layout with only the types that release knows, taken for the values they hold now.</summary>
    internal static void EditIn102(string path, string masterPassword, string title, DateTime at, Action<PwEntry> edit) =>
        ForeignEdit.Apply(path, masterPassword, title, at, entry =>
        {
            edit(entry);
            JsonArray layout = [];

            foreach (var field in JsonNode.Parse(entry.CustomData.Get(_layoutKey))!.AsArray())
            {
                var name = (string)field!["name"]!;
                JsonObject kept = new() { ["name"] = name };

                if ((string?)field["type"] is "text" or "url" or "email" or "date" or "checkbox")
                {
                    kept["type"] = (string)field["type"]!;
                    kept["fingerprint"] = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Strings.ReadSafe(name)))[..16]);
                }

                layout.Add(kept);
            }

            entry.CustomData.Set(_layoutKey, layout.ToJsonString());
        });
}
