using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The web address of an old <c>.env</c> item is the item's own field, though its name, <c>URL</c>, is spelled like a variable's: it stays on
/// the item, is no variable of the project, and stops no vault from opening.
/// </summary>
[Trait("Level", "Integration")]
public sealed class OldEnvWebAddressTests : IDisposable
{
    private const string _password = UpgradeFixture.Password;
    private const string _address = "https://shop.example";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-address-").FullName;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("URL", false)]
    [InlineData("Url", false)]
    [InlineData("url", false)]
    [InlineData("Title", false)]
    [InlineData("UserName", false)]
    [InlineData("Password", false)]
    [InlineData("Notes", false)]
    [InlineData("TITLE", true)]
    [InlineData("USERNAME", true)]
    [InlineData("PASSWORD", true)]
    [InlineData("NOTES", true)]
    [InlineData("DATABASE_URL", true)]
    public void Only_a_field_that_is_not_the_items_own_is_a_variable_of_an_old_env_item(string name, bool isVariable) =>
        Assert.Equal(isVariable, HomeItems.IsVariable(name));

    /// <summary>Two copies 1.1.2 upgraded apart and KeePassXC merged, which 1.1.2 could not open again: it opens, says nothing of an address, holds every value and settles.</summary>
    [Fact]
    public void A_vault_a_released_keypaste_could_no_longer_open_opens_with_every_value()
    {
        var path = UpgradeFixture.CopyMerged(_directory);
        var before = Values(path);

        Convert(path, 10);

        Assert.Superset(before, Values(path));
        Assert.Equal(["API_KEY=key-1", "PASSWORD=own-1"], Live(path));
        Assert.Equal("https://new.example", OldItem(path, entry => entry.Strings.ReadSafe(PwDefs.UrlField)));
        Assert.Equal([_address], OldItem(path, entry => entry.History.Select(version => version.Strings.ReadSafe(PwDefs.UrlField)).Distinct().Where(url => url != "https://new.example").ToList()));
        using (var vault = Open(path, 11))
        {
            Assert.Empty(vault.EnvDifferences());
            Assert.Null(VaultUpgrade.Run(vault));
        }

        var settled = File.ReadAllBytes(path);
        Convert(path, 12);
        Assert.Equal(settled, File.ReadAllBytes(path));
    }

    /// <summary>A <c>.env</c> item in the Trash before the upgrade, with a web address or the empty field every item has, in two copies upgraded apart.</summary>
    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, false, false)]
    public void Two_copies_upgraded_apart_merge_and_open_again(bool inKeePassXc, bool intoA, bool hasAddress, bool inTrash)
    {
        Make(hasAddress ? _address : string.Empty, inTrash);
        Convert(A, 2);
        Convert(B, 3);
        var (into, from) = intoA ? (A, B) : (B, A);
        var before = Values(into);

        for (var day = 5; day < 11; day += 3)
        {
            Merge(into, from, day, inKeePassXc);
            Convert(into, day + 1);
            Merge(from, into, day + 2, inKeePassXc);
            Convert(from, day + 2);
        }

        foreach (var path in (string[])[into, from])
        {
            Assert.Superset(before, Values(path));
            Assert.Equal(inTrash ? [] : ["FOO=foo-1"], Live(path));
            using var vault = Open(path, 20);
            Assert.Empty(vault.EnvDifferences());
        }
    }

    /// <summary>Another program changed the variable and the web address of the old item: the variable is listed and can be answered, and the address stays on that item and reaches no other.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void A_change_of_the_address_beside_a_variables_is_not_one_of_the_project(bool? take)
    {
        Make(_address, inTrash: false);
        Convert(A, 2);
        ForeignEdit.InFile(A, _password, database =>
        {
            var old = Old(database);
            old.CreateBackup(null);
            old.Strings.Set("FOO", new ProtectedString(true, "foo-2"));
            old.Strings.Set(PwDefs.UrlField, new ProtectedString(false, "https://new.example"));
            old.LastModificationTime = Day(3);
        });
        Convert(A, 4);

        using (var vault = Open(A, 5))
        {
            var listed = Assert.Single(vault.EnvDifferences());
            Assert.Equal(("FOO", "foo-2"), (listed.Key, listed.EnvValue));

            if (take is { } answer)
            {
                Assert.True(answer ? vault.TakeEnvDifference(listed) : vault.LeaveEnvDifference(listed));
                Assert.Empty(vault.EnvDifferences());
            }
            else
            {
                var home = Path.Combine(_directory, "home");
                Assert.True(DismissedEnvChanges.Dismiss([.. listed.Records], home));
                Assert.Empty(DismissedEnvChanges.Without(vault.EnvDifferences(), home));
            }

            vault.Save();
        }

        Convert(A, 6);
        Assert.Equal([take == true ? "FOO=foo-2" : "FOO=foo-1"], Live(A));
        Assert.Equal("https://new.example", OldItem(A, entry => entry.Strings.ReadSafe(PwDefs.UrlField)));
        Assert.Equal([string.Empty], ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => entry.Strings.Exists("FOO") && !entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal))
            .Select(entry => entry.Strings.ReadSafe(PwDefs.UrlField)).ToList()));
    }

    /// <summary>keypaste 1.1.0 to 1.1.2 lists a web address as a change of the project unless a record says it was read, so the upgrade says it was, as they do.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_records_of_the_upgrade_say_the_address_was_read(bool inTrash)
    {
        Make(_address, inTrash);
        Convert(A, 2);

        var lines = ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true).SelectMany(entry => entry.Strings.ReadSafe("keypaste.env-read").Split('\n')).ToList());

        Assert.Contains(lines, line => line.StartsWith("read URL ", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.StartsWith("took URL", StringComparison.Ordinal));
    }

    /// <summary>What an upgrade throws unexpectedly reaches the caller as a failed upgrade, naming no value, with the file as it was.</summary>
    [Fact]
    public void An_unexpected_error_in_an_upgrade_is_a_failed_upgrade_and_leaves_the_file()
    {
        Make(_address, inTrash: false);
        var before = File.ReadAllBytes(A);
        var clock = new FailingClock(new ManualClock(new DateTimeOffset(Day(2))));
        using var vault = ClaimedVault.Open(A, _password, clock);
        clock.Fails = true;

        var failed = Assert.Throws<VaultUpgradeException>(() => VaultUpgrade.Run(vault));

        Assert.IsType<InvalidOperationException>(failed.InnerException);
        Assert.Contains("The file wasn't changed.", failed.Message, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException at ", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FailingClock.Message, failed.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(A));
    }

    private void Make(string address, bool inTrash)
    {
        using (var vault = ClaimedVault.Create(A, _password, new ManualClock(new DateTimeOffset(Day(1)))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(A, _password, database =>
        {
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var shop = database.RootGroup.FindCreateGroup("env", true).FindCreateGroup("shop", true);
            var bin = database.RootGroup.FindCreateGroup("Recycle Bin", true);
            database.RecycleBinUuid = bin.Uuid;
            var old = new PwEntry(true, true) { CreationTime = Day(1), LastModificationTime = Day(1), LastAccessTime = Day(1), LocationChanged = Day(1), Tags = ["env:shop"] };
            old.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            old.Strings.Set(PwDefs.UrlField, new ProtectedString(false, address));
            old.Strings.Set("FOO", new ProtectedString(true, "foo-1"));
            (inTrash ? bin : shop).AddEntry(old, true);
        });
        File.Copy(A, B);
    }

    private static DateTime Day(int day) => new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day - 1);

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(new DateTimeOffset(Day(day))));

    private static void Convert(string path, int day)
    {
        using var vault = Open(path, day);
        VaultUpgrade.Run(vault);
    }

    private static void Merge(string into, string from, int day, bool inKeePassXc)
    {
        if (inKeePassXc)
        {
            KeePassXcModel.Merge(into, from, _password);
            return;
        }

        using var opened = Open(from, day);
        using var file = Open(into, day);
        Assert.Equal(VaultMergeOutcome.Merged, opened.MergeInto(file, out _));
        file.Save();
    }

    private static PwEntry Old(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) is var title && title.StartsWith(".env", StringComparison.Ordinal) && !title.StartsWith(".env.", StringComparison.Ordinal));

    private static T OldItem<T>(string path, Func<PwEntry, T> read) => ForeignEdit.Read(path, _password, database => read(Old(database)));

    /// <summary>Each variable a run of the project's first stage would get, one row for each item holding one.</summary>
    private static List<string> Live(string path)
    {
        using var vault = Vault.OpenReadOnly(path, _password);
        return [.. vault.ReadEnvSnapshot().Entries.Where(entry => entry.IsTaggedInto("shop", "dev")).SelectMany(entry => entry.VariableFields("shop")).Select(field => $"{field.Key}={field.Value.Text()}").Order(StringComparer.Ordinal)];
    }

    /// <summary>Every value in the file but keypaste's own records', each version's and the Trash's included, by field.</summary>
    private static HashSet<string> Values(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => !entry.ParentGroup.GetFullPath("/", false).StartsWith(".keypaste", StringComparison.Ordinal))
            .SelectMany(entry => entry.History.Append(entry)).SelectMany(version => version.Strings)
            .Where(field => field.Key != PwDefs.TitleField).Select(field => $"{field.Key}={field.Value.ReadString()}").ToHashSet(StringComparer.Ordinal));
}
