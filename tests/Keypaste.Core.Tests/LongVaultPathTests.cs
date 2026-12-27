using System.Security.AccessControl;
using System.Security.Principal;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A vault is created, upgraded, saved and restored wherever its folder can hold it, on Windows also past the 260 characters a direct
/// call reads without the long form, and a name no system takes is refused as too long with the vault as it was.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LongVaultPathTests : IDisposable
{
    private const string _tooLong = "the vault's path is too long for this system; give the file a shorter name or move it to a folder with a shorter path.";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-long-path-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A short path, one whose backup alone is long, one whose name with .tmp just passes 260 characters, and one long itself.</summary>
    [Theory]
    [InlineData(170)]
    [InlineData(230)]
    [InlineData(256)]
    [InlineData(259)]
    [InlineData(260)]
    [InlineData(400)]
    public void A_vault_is_created_upgraded_saved_and_restored_at_any_length(int length) => Works(Placed(_directory, length));

    [Theory]
    [InlineData(170)]
    [InlineData(400)]
    public void A_vault_named_in_the_long_form_is_saved_and_restored(int length)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), @"only Windows has the \\?\ form");

        Works(@"\\?\" + Placed(_directory, length));
    }

    [Theory]
    [InlineData(170)]
    [InlineData(259)]
    [InlineData(400)]
    public void A_vault_in_a_network_folder_is_saved_and_restored(int length)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the computer's own disk is a network folder only on Windows");
        var share = $@"\\localhost\{_directory[0]}$\{_directory[3..]}";
        Assert.SkipUnless(Directory.Exists(share), "this computer doesn't share its disk");

        Works(Placed(share, length));
    }

    [Theory]
    [InlineData(170)]
    [InlineData(400)]
    public void A_save_keeps_the_vaults_own_access_rules(int length)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows files have access rules of their own.");
            return;
        }

        var path = Placed(_directory, length);
        File.Move(UpgradeFixture.Copy(_directory), path);
        var file = new FileInfo(path);
        var rules = file.GetAccessControl();
        rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null), FileSystemRights.Read, AccessControlType.Deny));
        file.SetAccessControl(rules);
        var before = Access(path);

        Upgrade(path);

        Assert.Contains(";;;BG)", before, StringComparison.Ordinal);
        Assert.Equal(before, Access(path));

        static string Access(string file) => new FileInfo(file).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
    }

    [Fact]
    public void A_name_too_long_for_its_backup_is_refused_as_too_long_and_the_vault_stays_as_it_was()
    {
        var path = Path.Combine(_directory, new string('n', 235) + ".kdbx");
        File.Move(UpgradeFixture.Copy(_directory), path);
        var before = File.ReadAllBytes(path);

        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            var refusal = Assert.ThrowsAny<VaultException>(() => VaultUpgrade.Run(vault));

            Assert.EndsWith(_tooLong, refusal.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_new_vault_whose_name_is_too_long_is_refused_as_too_long_and_leaves_nothing()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, new string('n', 260) + ".kdbx"), UpgradeFixture.Password);

        var refusal = Assert.Throws<VaultNotSavedException>(vault.Save);

        Assert.Equal("Couldn't save: " + _tooLong, refusal.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory));
    }

    private static void Works(string path)
    {
        File.Move(UpgradeFixture.Copy(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path)!, "from")).FullName), path);
        var original = File.ReadAllBytes(path);
        Upgrade(path);
        var upgraded = File.ReadAllBytes(path);
        Assert.NotEqual(original, upgraded);

        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "added", Title = "Later", Password = "made-up" });
            vault.Save();
        }

        var folder = Path.GetDirectoryName(path)!;
        Assert.DoesNotContain(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories), file => file.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.True(Holds(path, "Later"));

        var backup = VaultBackups.List(path).Single(each => File.ReadAllBytes(each.Path).AsSpan().SequenceEqual(original));
        ClaimedVault.Restore(VaultBackups.Inspect(path, backup, UpgradeFixture.Password));
        Assert.Equal(original, File.ReadAllBytes(path));

        var created = Path.Combine(folder, "c" + Path.GetFileName(path)[1..]);
        using (var vault = ClaimedVault.Create(created, UpgradeFixture.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "added", Title = "First", Password = "made-up" });
            vault.Save();
        }

        Assert.True(Holds(created, "First"));
    }

    private static void Upgrade(string path)
    {
        using var vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        Assert.NotNull(VaultUpgrade.Run(vault));
    }

    private static bool Holds(string path, string title)
    {
        using var vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        return vault.Find(new EntryName("added", title)) is not null;
    }

    /// <summary>A vault's path of exactly this many characters under a folder, its folders made.</summary>
    private static string Placed(string under, int length)
    {
        var folder = under;

        while (length - folder.Length > 120)
        {
            folder = Path.Combine(folder, new string('f', Math.Min(100, length - folder.Length - 21)));
        }

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, new string('n', length - folder.Length - 6) + ".kdbx");
        Assert.Equal(length, path.Length);
        return path;
    }
}
