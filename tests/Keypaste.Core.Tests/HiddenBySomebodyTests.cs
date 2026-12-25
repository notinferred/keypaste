using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A field somebody hid, in keypaste or another program, stays so after a new value and a merge.</summary>
[Trait("Level", "Integration")]
public sealed class HiddenBySomebodyTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _hook = "https://hooks.example/services/T0EXAMPLE/B0EXAMPLE/one";
    private const string _nextHook = "https://hooks.example/services/T0EXAMPLE/B0EXAMPLE/two";

    private static readonly EntryName _item = new("work", "Acme");
    private static readonly DateTime _later = new(2036, 7, 26, 14, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-hidden-by-").FullName;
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

    /// <summary>A copy that protected a field before the other's later, unrelated edit keeps it hidden.</summary>
    [Fact]
    public void A_field_protected_earlier_stays_hidden_through_a_merge()
    {
        Create(true, new FieldWrite("Contact", "sam@example.com", Protect: false, Type: FieldType.Email, TypeGuessed: true));
        File.Copy(A, B);
        _clock.Advance(TimeSpan.FromMinutes(1));
        ForeignEdit.Apply(B, _master, _item.Title, _clock.GetUtcNow().UtcDateTime, entry => entry.Strings.Set("Contact", new ProtectedString(true, "sam@example.com")));
        _clock.Advance(TimeSpan.FromMinutes(1));

        using (var vault = Open(A, true))
        {
            vault.EditItem(_item, new ItemEdit { Username = "kim" });
            vault.Save();
            Assert.Equal(VaultMergeSaveOutcome.Saved, vault.MergeConflictedCopy(B, save: true).Outcome);
        }

        using var merged = Open(A, true);
        Assert.Equal("kim", merged.Find(_item)!.Username);
        Assert.False(IsShown(merged, "Contact"));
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
