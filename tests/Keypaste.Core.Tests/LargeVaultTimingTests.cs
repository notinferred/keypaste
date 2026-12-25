using System.Diagnostics;
using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>How long a vault of 5,000 items and one project of 200 variables takes; it fails to show the figures.</summary>
[Trait("Level", "Integration")]
public sealed class LargeVaultTimingTests : IDisposable
{
    private const string _password = "pw";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-large-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Times()
    {
        var path = Path.Combine(_directory, "a.kdbx");
        var copy = Path.Combine(_directory, "b.kdbx");
        List<string> times = [];

        using (var vault = ClaimedVault.Create(path, _password))
        {
            vault.Save();
        }

        ForeignEdit.InFile(path, _password, Fill);
        File.Copy(path, copy);

        T Timed<T>(string what, Func<T> work)
        {
            var watch = Stopwatch.StartNew();
            var result = work();
            times.Add(string.Create(CultureInfo.InvariantCulture, $"{what} {watch.ElapsedMilliseconds}"));
            return result;
        }

        using (var vault = Timed("open old", () => ClaimedVault.Open(path, _password)))
        {
            Timed("upgrade+save", () => VaultUpgrade.Run(vault));
        }

        for (var again = 0; again < 2; again++)
        {
            using var vault = Timed("open", () => ClaimedVault.Open(path, _password));
            Timed("check", () => VaultUpgrade.Run(vault));
            Timed("resolve", () => EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System).Variables.Count);
        }

        using (var vault = ClaimedVault.Open(path, _password))
        {
            VaultUpgrade.Run(vault);
            Timed("tag 20", () => Enumerable.Range(0, 20).Count(item => vault.AddTag(new EntryName("logins", string.Create(CultureInfo.InvariantCulture, $"item-{item}")), "env:shop")));
            Timed("save", () =>
            {
                vault.Save();
                return true;
            });
            Timed("rename", () => ProjectRename.Preview(vault, "shop", "store").TryApply(vault, out _));
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(path, _password))
        {
            Timed("merge old copy", () => vault.MergeConflictedCopy(copy, save: true).Outcome);
        }

        Assert.Fail(string.Join("; ", times));
    }

    private static void Fill(PwDatabase database)
    {
        database.RootGroup.CustomData.Remove(VaultFormat.Key);
        var at = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        var logins = new PwGroup(true, true, "logins", PwIcon.Folder);
        var env = new PwGroup(true, true, "env", PwIcon.Folder);
        var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
        database.RootGroup.AddGroup(logins, true);
        database.RootGroup.AddGroup(env, true);
        env.AddGroup(shop, true);

        for (var item = 0; item < 5000; item++)
        {
            var entry = Entry(at, string.Create(CultureInfo.InvariantCulture, $"item-{item}"));
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "password"));

            if (item % 5 == 0)
            {
                entry.AddTag(string.Create(CultureInfo.InvariantCulture, $"env:project-{item % 50}"));
            }

            logins.AddEntry(entry, true);
            Revise(entry, 3, at);
        }

        var home = Entry(at, ".env");
        home.AddTag("env:shop");

        for (var variable = 0; variable < 200; variable++)
        {
            home.Strings.Set(string.Create(CultureInfo.InvariantCulture, $"VARIABLE_{variable}"), new ProtectedString(true, string.Create(CultureInfo.InvariantCulture, $"value-{variable}")));
        }

        shop.AddEntry(home, true);
        Revise(home, 10, at);
    }

    private static PwEntry Entry(DateTime at, string title)
    {
        var entry = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LocationChanged = at };
        entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title));
        return entry;
    }

    private static void Revise(PwEntry entry, int times, DateTime at)
    {
        for (var revision = 1; revision <= times; revision++)
        {
            entry.CreateBackup(null);
            entry.Strings.Set("VARIABLE_0", new ProtectedString(true, string.Create(CultureInfo.InvariantCulture, $"revised-{revision}")));
            entry.LastModificationTime = at.AddDays(revision);
        }
    }
}
