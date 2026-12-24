using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Each custom field's type and an item's field order, kept beside the values in the entry's custom data.</summary>
[Trait("Level", "Integration")]
public sealed class VaultFieldLayoutTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private const string _layoutKey = "keypaste.fields";

    private static readonly EntryName _stripe = new("api", "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-field-layout-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_item_with_no_stored_layout_reads_in_ordinal_order_with_no_types()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);

        Assert.Equal(
            [new EntryField("KEY", true, false), new EntryField("Region", false, false), new EntryField("b", false, false)],
            vault.Fields(_stripe));
        Assert.Null(LayoutIn(path));
    }

    [Fact]
    public void Types_and_order_an_edit_writes_survive_save_and_reopen()
    {
        var path = SeededPath();
        using (var vault = ClaimedVault.Open(path, _master))
        {
            var result = vault.EditItem(_stripe, new ItemEdit
            {
                Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text), new FieldEdit(null, "Login page", "https://example.com", Protect: false, Type: FieldType.Url)],
                Order = ["b", "Login page", "Region", "absent"],
            });
            Assert.Equal(ItemEditOutcome.Edited, result.Outcome);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(
            [
                new EntryField("b", false, false),
                new EntryField("Login page", false, false) { Type = FieldType.Url },
                new EntryField("Region", false, false) { Type = FieldType.Text },
                new EntryField("KEY", true, false),
            ],
            reopened.Fields(_stripe));
        Assert.Equal("https://example.com", reopened.ReadField(_stripe, "Login page"));
    }

    [Fact]
    public void A_new_item_keeps_the_types_and_order_its_fields_were_given_in()
    {
        var path = Path.Combine(_directory, "created.kdbx");
        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.CreateEntry(
                new VaultEntry { Title = "Created" },
                [new FieldWrite("Zone", "z1", Protect: false, Type: FieldType.Text), new FieldWrite("API_KEY", "k1", Type: FieldType.Secret), new FieldWrite("Account", "a1", Protect: false)],
                []);
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(
            [
                new EntryField("Zone", false, false) { Type = FieldType.Text },
                new EntryField("API_KEY", true, false) { Type = FieldType.Secret },
                new EntryField("Account", false, false),
            ],
            reopened.Fields(new EntryName(string.Empty, "Created")));
    }

    [Fact]
    public void A_new_item_given_no_type_stores_no_layout()
    {
        var path = Path.Combine(_directory, "untyped.kdbx");
        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.CreateEntry(new VaultEntry { Title = "Created" }, [new FieldWrite("Zone", "z1"), new FieldWrite("Account", "a1")], []);
            vault.Save();
        }

        Assert.Null(LayoutIn(path, "Created"));
        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(["Account", "Zone"], reopened.Fields(new EntryName(string.Empty, "Created"))!.Select(field => field.Name));
    }

    [Fact]
    public void A_renamed_field_keeps_its_type_and_place_and_a_removed_one_leaves_both()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);
        vault.EditItem(_stripe, new ItemEdit
        {
            Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text), new FieldEdit("b", "b", Type: FieldType.Note)],
            Order = ["Region", "b", "KEY"],
        });

        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Zone"), new FieldEdit("b", null)] });
        vault.Save();

        Assert.Equal([new EntryField("Zone", false, false) { Type = FieldType.Text }, new EntryField("KEY", true, false)], vault.Fields(_stripe));
        Assert.DoesNotContain("\"b\"", LayoutIn(path), StringComparison.Ordinal);
        Assert.DoesNotContain("Region", LayoutIn(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_a_field_alone_drops_it_from_the_stored_layout()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);
        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("b", "b", Type: FieldType.Text)], Order = ["b", "Region", "KEY"] });

        Assert.True(vault.RemoveField(_stripe, "b"));
        vault.Save();

        Assert.Equal(["Region", "KEY"], vault.Fields(_stripe)!.Select(field => field.Name));
        Assert.DoesNotContain("\"b\"", LayoutIn(path), StringComparison.Ordinal);
    }

    [Fact]
    public void A_retype_or_a_reorder_alone_is_one_revision_and_asking_for_what_is_stored_writes_nothing()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);
        var revisions = vault.ReadHistory(_stripe)!.Count;

        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Email)] }).Outcome);
        Assert.Equal(revisions + 1, vault.ReadHistory(_stripe)!.Count);
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_stripe, new ItemEdit { Order = ["b", "KEY", "Region"] }).Outcome);
        Assert.Equal(revisions + 2, vault.ReadHistory(_stripe)!.Count);
        vault.Save();

        Assert.Equal(ItemEditOutcome.Unchanged, vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Email)] }).Outcome);
        Assert.Equal(ItemEditOutcome.Unchanged, vault.EditItem(_stripe, new ItemEdit { Order = ["b", "KEY", "Region"] }).Outcome);
        Assert.Equal(revisions + 2, vault.ReadHistory(_stripe)!.Count);
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));
    }

    [Fact]
    public void An_order_back_to_ordinal_with_no_type_removes_the_stored_layout()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);
        vault.EditItem(_stripe, new ItemEdit { Order = ["b", "KEY", "Region"] });
        vault.Save();
        Assert.NotNull(LayoutIn(path));

        vault.EditItem(_stripe, new ItemEdit { Order = ["KEY", "Region", "b"] });
        vault.Save();

        Assert.Null(LayoutIn(path));
    }

    [Fact]
    public void A_revision_keeps_the_layout_the_item_had()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);
        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text)], Order = ["Region", "KEY", "b"] });
        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Date)] });

        var previous = vault.ReadHistory(_stripe)![0];
        Assert.Equal(
            [new EntryField("Region", false, false) { Type = FieldType.Text }, new EntryField("KEY", true, false), new EntryField("b", false, false)],
            previous.CustomFields);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"name\":\"Region\"}")]
    [InlineData("[1, null, \"Region\", {\"name\": 5}, {\"type\": \"text\"}]")]
    [InlineData("[{\"name\":\"Region\"},{\"name\":\"absent\",\"type\":\"text\"},{\"name\":\"Region\",\"type\":\"url\"},{\"name\":\"Title\",\"type\":\"text\"}]")]
    public void Stored_layout_that_is_malformed_or_names_what_the_item_lacks_reads_as_none(string stored)
    {
        var path = SeededPath();
        ForeignEdit.InFile(path, _master, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "Stripe").CustomData.Set(_layoutKey, stored));

        using var vault = ClaimedVault.Open(path, _master);
        var fields = vault.Fields(_stripe)!;

        Assert.All(fields, field => Assert.Null(field.Type));
        Assert.Equal(3, fields.Count);
        Assert.Equal(["KEY", "Region", "b"], fields.Select(field => field.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Two_fields_trading_names_trade_their_types_and_places_with_them()
    {
        var path = SeededPath();
        using var vault = ClaimedVault.Open(path, _master);
        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("KEY", "KEY", Type: FieldType.Secret)], Order = ["KEY", "b", "Region"] });

        vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("KEY", "Region"), new FieldEdit("Region", "KEY")] });

        Assert.Equal(
            [new EntryField("Region", true, false) { Type = FieldType.Secret }, new EntryField("b", false, false), new EntryField("KEY", false, false)],
            vault.Fields(_stripe));
    }

    [Fact]
    public void A_shown_type_lapses_when_another_program_changes_the_value_and_a_secret_type_stays()
    {
        var path = SeededPath();
        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Url), new FieldEdit("KEY", "KEY", Type: FieldType.Secret), new FieldEdit("b", "b", Type: FieldType.Text)] });
            vault.Save();
        }

        ForeignEdit.Apply(path, _master, "Stripe", new DateTime(2026, 7, 26, 14, 3, 11, DateTimeKind.Utc), entry =>
        {
            entry.Strings.Set("Region", new ProtectedString(false, "a secret now"));
            entry.Strings.Set("KEY", new ProtectedString(true, "sk-other"));
        });

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(
            [new EntryField("KEY", true, false) { Type = FieldType.Secret }, new EntryField("Region", false, false), new EntryField("b", false, false) { Type = FieldType.Text }],
            reopened.Fields(_stripe));
        Assert.Equal(FieldType.Secret, FieldTypes.ShownAs(reopened.Fields(_stripe)![1], ItemKind.None));
    }

    [Fact]
    public void A_plain_type_stays_when_keypaste_writes_the_value()
    {
        var path = SeededPath();
        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Text), new FieldEdit("b", "b", Type: FieldType.Note)] });
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Zone", "us")] });
            Assert.True(vault.SetFields(_stripe, [new FieldWrite("b", "line one\nline two")]));
            vault.Save();
        }

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(FieldType.Text, reopened.Fields(_stripe)!.Single(field => field.Name == "Zone").Type);
        Assert.Equal(FieldType.Note, reopened.Fields(_stripe)!.Single(field => field.Name == "b").Type);
    }

    [Fact]
    public void An_unrelated_write_prunes_a_field_another_program_removed_from_the_stored_layout()
    {
        var path = SeededPath();
        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("b", "b", Type: FieldType.Text), new FieldEdit("Region", "Region", Type: FieldType.Text)] });
            vault.Save();
        }

        ForeignEdit.Apply(path, _master, "Stripe", new DateTime(2026, 7, 26, 14, 3, 11, DateTimeKind.Utc), entry => entry.Strings.Remove("b"));

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.True(reopened.AddTag(_stripe, "work"));
        reopened.Save();

        Assert.DoesNotContain("\"b\"", LayoutIn(path), StringComparison.Ordinal);
        Assert.Equal(FieldType.Text, reopened.Fields(_stripe)!.Single(field => field.Name == "Region").Type);
    }

    [Fact]
    public void Every_restrictive_type_stays_when_another_program_changes_the_value()
    {
        var path = SeededPath();
        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Region", Type: FieldType.Note), new FieldEdit("KEY", "KEY", Type: FieldType.OneTimeCode), new FieldEdit("b", "b", Type: FieldType.Certificate)] });
            vault.Save();
        }

        Assert.DoesNotContain("fingerprint", LayoutIn(path), StringComparison.Ordinal);

        ForeignEdit.Apply(path, _master, "Stripe", new DateTime(2026, 7, 26, 14, 3, 11, DateTimeKind.Utc), entry =>
        {
            entry.Strings.Set("Region", new ProtectedString(false, "other lines"));
            entry.Strings.Set("KEY", new ProtectedString(true, "JBSWY3DPEHPK3PXP"));
            entry.Strings.Set("b", new ProtectedString(false, "another certificate"));
        });

        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(
            [new EntryField("KEY", true, false) { Type = FieldType.OneTimeCode }, new EntryField("Region", false, false) { Type = FieldType.Note }, new EntryField("b", false, false) { Type = FieldType.Certificate }],
            reopened.Fields(_stripe));
    }

    /// <summary>Each type is stored as its token and read back; a Reference holds only while its value is a whole reference, so it is given one.</summary>
    [Theory]
    [InlineData(FieldType.PrivateKey, "private-key", null)]
    [InlineData(FieldType.Reference, "reference", "{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData(FieldType.Secret, "secret", null)]
    [InlineData(FieldType.Note, "note", null)]
    public void A_type_is_stored_as_its_token_and_read_back(FieldType type, string token, string? value)
    {
        var path = SeededPath();
        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("KEY", "KEY", Value: value, Type: type)] });
            vault.Save();
        }

        Assert.Contains($"{{\"name\":\"KEY\",\"type\":\"{token}\"}}", LayoutIn(path), StringComparison.Ordinal);
        using var reopened = ClaimedVault.Open(path, _master);
        Assert.Equal(type, reopened.Fields(_stripe)!.Single(field => field.Name == "KEY").Type);
    }

    [Fact]
    public void A_guessed_type_stays_marked_until_an_edit_names_the_type()
    {
        var path = Path.Combine(_directory, "guessed.kdbx");
        using (var vault = ClaimedVault.Create(path, _master))
        {
            vault.CreateEntry(new VaultEntry { Title = "GitHub" }, [new FieldWrite("GITHUB_2FA", "JBSWY3DPEHPK3PXP", Type: FieldType.OneTimeCode, TypeGuessed: true), new FieldWrite("Zone", "eu", Protect: false, Type: FieldType.Text)], []);
            vault.Save();
        }

        Assert.Contains("{\"name\":\"GITHUB_2FA\",\"type\":\"otp\",\"guessed\":true}", LayoutIn(path, "GitHub"), StringComparison.Ordinal);

        using var reopened = ClaimedVault.Open(path, _master);
        var github = new EntryName(string.Empty, "GitHub");
        Assert.Equal(
            [new EntryField("GITHUB_2FA", true, false) { Type = FieldType.OneTimeCode, IsTypeGuessed = true }, new EntryField("Zone", false, false) { Type = FieldType.Text }],
            reopened.Fields(github));

        reopened.EditItem(github, new ItemEdit { Fields = [new FieldEdit("Zone", "Region")] });
        Assert.True(reopened.Fields(github)!.Single(field => field.Name == "GITHUB_2FA").IsTypeGuessed);

        reopened.EditItem(github, new ItemEdit { Fields = [new FieldEdit("GITHUB_2FA", "GITHUB_2FA", Type: FieldType.OneTimeCode)] });
        Assert.False(reopened.Fields(github)!.Single(field => field.Name == "GITHUB_2FA").IsTypeGuessed);
    }

    [Theory]
    [InlineData("colour")]
    [InlineData("TEXT")]
    [InlineData("passkey-v2")]
    public void A_token_keypaste_does_not_know_counts_as_a_guessed_secret(string token)
    {
        var path = SeededPath();
        ForeignEdit.InFile(path, _master, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "Stripe").CustomData.Set(_layoutKey, $"[{{\"name\":\"Region\",\"type\":\"{token}\"}}]"));

        using var vault = ClaimedVault.Open(path, _master);

        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Secret, IsTypeGuessed = true }, vault.Fields(_stripe)!.Single(field => field.Name == "Region"));
    }

    [Theory]
    [InlineData("hidden", FieldType.Secret)]
    [InlineData("multiline", FieldType.Note)]
    public void A_token_older_builds_wrote_counts_as_Secret_until_the_upgrade_writes_the_type_that_replaced_it(string token, FieldType type)
    {
        var path = SeededPath();
        ForeignEdit.InFile(path, _master, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "Stripe").CustomData.Set(_layoutKey, $"[{{\"name\":\"Region\",\"type\":\"{token}\",\"fingerprint\":\"stale\"}}]"));

        using var vault = ClaimedVault.Open(path, _master);
        Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Secret, IsTypeGuessed = true }, vault.Fields(_stripe)!.Single(field => field.Name == "Region"));

        // The build that wrote the token masked a value changed since, so a Note of one is hidden.
        Upgrades.VaultUpgrade.Run(vault);
        Assert.Equal(new EntryField("Region", false, false) { Type = type, IsMarkedHidden = type == FieldType.Note }, vault.Fields(_stripe)!.Single(field => field.Name == "Region"));
    }

    /// <summary>Only an attachment is a File, so a text field stored as one is a Secret; opening it or adding a tag leaves that type stored, and an edit of its fields writes the one it counts as.</summary>
    [Fact]
    public void A_text_field_stored_as_a_file_is_a_Secret_and_opening_writes_nothing()
    {
        var path = SeededPath();
        const string stored = "[{\"name\":\"Region\",\"type\":\"file\"}]";
        ForeignEdit.InFile(path, _master, database =>
            database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "Stripe").CustomData.Set(_layoutKey, stored));
        var before = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, _master))
        {
            Assert.Equal(new EntryField("Region", false, false) { Type = FieldType.Secret }, vault.Fields(_stripe)!.Single(field => field.Name == "Region"));
            Assert.Equal(FieldType.Secret, vault.TypeOfCustom(_stripe, "Region"));
            Assert.Equal("eu", vault.ReadField(_stripe, "Region"));
        }

        Assert.Equal(before, File.ReadAllBytes(path));

        using (var vault = ClaimedVault.Open(path, _master))
        {
            Assert.True(vault.AddTag(_stripe, "eu"));
            vault.Save();
        }

        Assert.Equal(stored, LayoutIn(path));

        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.EditItem(_stripe, new ItemEdit { Fields = [new FieldEdit("Region", "Place")] });
            vault.Save();
        }

        Assert.Contains("{\"name\":\"Place\",\"type\":\"secret\"}", LayoutIn(path), StringComparison.Ordinal);
    }

    private string SeededPath()
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");
        using var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { Title = _stripe.Title, GroupPath = _stripe.GroupPath, Password = "login-password" });
        vault.SetFields(_stripe, [new FieldWrite("KEY", "sk-1"), new FieldWrite("Region", "eu", Protect: false), new FieldWrite("b", "bee", Protect: false)]);
        vault.Save();
        return path;
    }

    // Read straight from the file, as another KeePass program sees it, without saving it back.
    private static string? LayoutIn(string path, string title = "Stripe")
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            return database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title).CustomData.Get(_layoutKey);
        }
        finally
        {
            database.Close();
        }
    }
}
