using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>The installed KeePassXC merges two copies of a vault with a <c>.env</c> item, and a command then gets the value set last.</summary>
[Trait("Level", "Process")]
public sealed class UpgradedCopiesMergeTests
{
    /// <summary>With a note the .env item stays in its folder without its variables, and the old copy later changes BAR on it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_of_an_old_copys_later_edit_keeps_a_value_set_after_the_upgrade(bool intoUpgraded)
    {
        using KeePassXcVault file = new();
        var old = Seed(file, note: true);
        Upgrade(file.Path_, 2);
        Set(file.Path_, 3, "foo-3");
        ForeignEdit.Apply(old, KeePassXcCli.Password, ".env", Day(5).UtcDateTime, entry => entry.Strings.Set("BAR", new ProtectedString(true, "bar-5")));

        Assert.Equal("BAR=bar-1 FOO=foo-3, listed BAR=bar-5", Merged(file.Path_, old, intoUpgraded));
    }

    /// <summary>Neither copy had a Trash before its upgrade.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeePassXCs_merge_of_two_upgraded_copies_gives_a_command_the_later_value(bool intoFirst)
    {
        using KeePassXcVault file = new();
        var other = Seed(file, note: false);
        Upgrade(file.Path_, 2);
        Upgrade(other, 3);
        Set(file.Path_, 4, "foo-4");

        Assert.Equal("BAR=bar-1 FOO=foo-4", Merged(file.Path_, other, intoFirst));
    }

    [Fact]
    public void KeePassXCs_merge_into_a_copy_not_upgraded_gives_a_command_the_later_value()
    {
        using KeePassXcVault file = new();
        var old = Seed(file, note: false);
        Upgrade(file.Path_, 2);
        Set(file.Path_, 4, "foo-4");

        Assert.Equal("BAR=bar-1 FOO=foo-4", Merged(file.Path_, old, intoFirst: false));
    }

    private static string Merged(string first, string second, bool intoFirst)
    {
        var (target, source) = intoFirst ? (first, second) : (second, first);
        var (exit, _, error) = KeePassXcCli.Try(KeePassXcCli.Password, ["merge", "-q", "-s", target, source]);
        Assert.True(exit == 0, $"keepassxc-cli merge exited {exit}: {error}");
        Upgrade(target, 6);
        using var vault = ClaimedVault.Open(target, KeePassXcCli.Password, new ManualClock(Day(7)));
        var resolved = EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System);
        var listed = string.Concat(vault.EnvDifferences().Select(difference => $", listed {difference.Key}={vault.ReadEnvDifferenceValue(difference) ?? "(removed)"}"));
        return resolved.Outcome == EnvOutcome.Resolved
            ? string.Join(' ', resolved.Variables.Select(variable => $"{variable.Key}={variable.Value}").Order(StringComparer.Ordinal)) + listed
            : $"{resolved.Outcome}: {string.Join(' ', resolved.Problems)}";
    }

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private static void Upgrade(string path, int day)
    {
        using var vault = ClaimedVault.Open(path, KeePassXcCli.Password, new ManualClock(Day(day)));
        VaultUpgrade.Run(vault);
    }

    private static void Set(string path, int day, string value)
    {
        using var vault = ClaimedVault.Open(path, KeePassXcCli.Password, new ManualClock(Day(day)));
        Assert.True(vault.SetFields(new EntryName("env/shop", "FOO"), [new FieldWrite("FOO", value)]));
        vault.Save();
    }

    private static string Seed(KeePassXcVault file, bool note)
    {
        using (var vault = file.Create(new ManualClock(Day(1))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(file.Path_, KeePassXcCli.Password, database =>
        {
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            var at = Day(1).UtcDateTime;
            var home = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LocationChanged = at };
            home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            home.Strings.Set("FOO", new ProtectedString(true, "foo-1"));
            home.Strings.Set("BAR", new ProtectedString(true, "bar-1"));
            home.AddTag("env:shop");

            if (note)
            {
                home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "ask Sam before a change"));
            }

            shop.AddEntry(home, true);
        });
        var copy = Path.Combine(file.Directory_, "other.kdbx");
        File.Copy(file.Path_, copy);
        return copy;
    }
}
