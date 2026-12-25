using System.Text.Json.Nodes;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a field somebody hid counts as after a new value, a merge and an edit in another program.</summary>
[Trait("Level", "Integration")]
public sealed class TypeDecisionProbeTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _layoutKey = "keypaste.fields";
    private const string _hook = "https://hooks.example/services/T0EXAMPLE/B0EXAMPLE/one";
    private const string _nextHook = "https://hooks.example/services/T0EXAMPLE/B0EXAMPLE/two";

    private static readonly EntryName _item = new("work", "Acme");
    private static readonly DateTime _later = new(2036, 7, 26, 14, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-type-probe-").FullName;
    private readonly ManualClock _clock = new();

    private string A => Path.Combine(_directory, "vault.kdbx");

    private string B => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void A_shown_guess_protected_in_another_app_stays_hidden_at_later_values(bool byEdit, bool switchOn)
    {
        Create(switchOn, new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true));
        ForeignEdit.Apply(A, _master, _item.Title, _later, entry => entry.Strings.Set("Contact", new ProtectedString(true, "sam@example.com")));

        using var vault = Open(A, switchOn);
        Assert.False(IsShown(vault, "Contact"), "shown at the unlock");
        Write(vault, "Contact", "kim@example.com", byEdit);
        Assert.False(IsShown(vault, "Contact"), "shown at the first value");
        Write(vault, "Contact", "ann@example.com", byEdit);
        Assert.False(IsShown(vault, "Contact"), "shown at the second value");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_field_added_protected_in_another_app_stays_hidden_at_a_new_value(bool byEdit)
    {
        Create(true, new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text));
        ForeignEdit.Apply(A, _master, _item.Title, _later, entry => entry.Strings.Set("Deploy hook", new ProtectedString(true, _hook)));

        using var vault = Open(A, true);
        Assert.False(IsShown(vault, "Deploy hook"), "shown at the unlock");
        Write(vault, "Deploy hook", _nextHook, byEdit);
        Assert.False(IsShown(vault, "Deploy hook"), "shown at the new value");
    }

    [Fact]
    public void A_picked_secret_stays_picked_after_1_0_2_filled_the_history()
    {
        Create(true, new FieldWrite("Deploy hook", _hook, Protect: true, Type: FieldType.Secret));

        for (var edit = 0; edit < 11; edit++)
        {
            var user = $"kim{edit}";
            ValueTypeVaultTests.EditIn102(A, _master, _item.Title, _later.AddMinutes(edit), entry =>
            {
                entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, user));

                while (entry.History.UCount > 10)
                {
                    entry.History.RemoveAt(0);
                }
            });
        }

        using var vault = Open(A, true);
        Write(vault, "Deploy hook", _nextHook, byEdit: false);
        Assert.False(IsShown(vault, "Deploy hook"));
    }

    /// <summary>The copy's person confirmed the guess, and the vault's hid the field in another app afterwards.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_field_protected_later_stays_hidden_through_a_merge(bool switchOn)
    {
        Create(switchOn, new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true));
        File.Copy(A, B);
        _clock.Advance(TimeSpan.FromMinutes(1));

        using (var copy = Open(B, switchOn))
        {
            copy.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Contact", "Contact", Type: FieldType.Email)] });
            copy.Save();
        }

        ForeignEdit.Apply(A, _master, _item.Title, _later, entry => entry.Strings.Set("Contact", new ProtectedString(true, "sam@example.com")));

        using (var vault = Open(A, switchOn, upgrade: false))
        {
            Assert.Equal(VaultMergeSaveOutcome.Saved, vault.MergeConflictedCopy(B, save: true).Outcome);
        }

        using var merged = Open(A, switchOn);
        Assert.False(IsShown(merged, "Contact"));
    }

    /// <summary>One copy hid a field; the other changed only the username, later. Another app merges them.</summary>
    [Fact]
    public void A_field_hidden_in_one_copy_stays_hidden_through_another_apps_merge()
    {
        Create(true, new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true));
        File.Copy(A, B);
        _clock.Advance(TimeSpan.FromMinutes(1));

        using (var vault = Open(A, true))
        {
            vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Contact", "Contact", Protect: true, Type: FieldType.Secret)] });
            vault.Save();
        }

        _clock.Advance(TimeSpan.FromMinutes(1));

        using (var copy = Open(B, true))
        {
            copy.EditItem(_item, new ItemEdit { Username = "kim" });
            copy.Save();
        }

        KeePassXcModel.Merge(A, B, _master);

        using var merged = Open(A, true);
        Assert.False(IsShown(merged, "Contact"));
    }

    /// <summary>keypaste 1.0.2 has a type menu too, so a type picked there after the update is a person's.</summary>
    [Fact]
    public void A_type_picked_in_1_0_2_after_the_update_stands()
    {
        Create(true, new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Secret, TypeGuessed: true));
        ForeignEdit.Apply(A, _master, _item.Title, _later, entry =>
        {
            var field = JsonNode.Parse(entry.CustomData.Get(_layoutKey))!.AsArray()[0]!.AsObject();
            entry.CustomData.Set(_layoutKey, new JsonArray(new JsonObject
            {
                ["name"] = (string)field["name"]!,
                ["type"] = "text",
                ["fingerprint"] = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("eu"u8.ToArray())[..16]),
            }).ToJsonString());
        });

        using var vault = Open(A, true);
        Assert.Equal(FieldType.Text, vault.Fields(_item)!.Single().Type);
    }

    [Theory]
    [InlineData("https://example.com/login?user_password=hunter2")]
    [InlineData("https://example.com/login?dbPassword=hunter2")]
    [InlineData("https://example.com/login?pw=hunter2")]
    [InlineData("https://example.com/login?user[password]=hunter2")]
    [InlineData("https://sam:2024/hunter@example.com/")]
    public void An_address_that_holds_a_password_is_hidden(string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("BASE_URL", value, isProtected: false, showsKnownValues: true));

    [Theory]
    [InlineData("CLIENT_SECRET")]
    [InlineData("WEBHOOK_SECRET_URL")]
    [InlineData("db_password")]
    public void An_address_under_a_name_that_says_secret_is_hidden(string name) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, _hook, isProtected: false, showsKnownValues: true));

    /// <summary>A Block on a plain field, whose type agents get unasked, after the field is renamed.</summary>
    [Fact]
    public void A_block_on_a_field_follows_its_rename()
    {
        Create(true, new FieldWrite("Region", "eu", Protect: false, Type: FieldType.Text));
        using var vault = Open(A, true);
        var id = vault.EntryUuid(_item)!;
        var rules = AgentRules.Defaults.Remembering(new RememberedAnswer("claude-code", id, RequestSubject.OfField("Region"), AccessRule.Block), confirmed: true);
        vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("Region", "Zone")] });

        Assert.Equal(AccessRule.Block, rules.Decide("claude-code", id, RequestSubject.OfField("Region"), vault.TypeOfCustom(_item, "Zone"), []).Rule);
        Assert.Equal(AccessRule.Block, rules.Decide("claude-code", id, RequestSubject.OfField("Zone"), vault.TypeOfCustom(_item, "Zone"), []).Rule);
    }

    private void Create(bool switchOn, params FieldWrite[] fields)
    {
        using var vault = ClaimedVault.Create(A, _master, _clock);
        vault.ShowsKnownValues = switchOn;
        vault.CreateGroup(string.Empty, _item.GroupPath, out _);
        vault.CreateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title }, fields, []);
        vault.Save();
    }

    private Vault Open(string path, bool switchOn, bool upgrade = true)
    {
        var vault = ClaimedVault.Open(path, _master, _clock);
        vault.ShowsKnownValues = switchOn;

        if (upgrade)
        {
            VaultUpgrade.Run(vault);
        }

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

    private static bool IsShown(Vault vault, string field) => FieldTypes.Of(vault.TypeOfCustom(_item, field)).Group == FieldMenuGroup.CanBeShown;
}
