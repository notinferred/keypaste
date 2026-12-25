using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What is told of another copy's changes across merges, renames and dismissals.</summary>
[Trait("Level", "Integration")]
public sealed class EnvChangeNoticeTests : IDisposable
{
    private const string _password = "pw";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-answer-").FullName;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    /// <summary>One vault of keypaste 1.0.2 on two computers, with FOO and BAR in shop, in dev and staging.</summary>
    public EnvChangeNoticeTests()
    {
        using (var vault = ClaimedVault.Create(A, _password, new ManualClock(Day(1))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(A, _password, database =>
        {
            database.RecycleBinEnabled = true;
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            AddHome(shop, "env:shop", ("FOO", "foo-1"), ("BAR", "bar-1"));
            AddHome(shop, "env:shop:staging", ("FOO", "foo-s"), ("BAR", "bar-s"));
        });
        File.Copy(A, B);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_line_names_each_key_once_by_its_project_and_no_value()
    {
        Upgrade();
        OldEdit("env:shop:staging", 5, ("FOO", "foo-made-up"));
        OldCopyArrives("env:shop", ("FOO", "foo-5"), ("BAR", null));
        using var vault = Open(6);

        Assert.Equal(3, vault.EnvDifferences().Count);
        Assert.Equal(Line("2 keys", "BAR, FOO in shop"), Told(vault));
    }

    [Fact]
    public void A_renamed_and_a_deleted_project_are_told_of_until_dismissed_and_the_vault_stays_as_it_was()
    {
        Upgrade();
        OldCopyArrives("env:shop", ("FOO", "foo-5"), ("BAR", null));

        using (var vault = Open(6))
        {
            Rename(vault, "shop", "store");
            vault.Save();
            Assert.Equal(Line("2 keys", "BAR, FOO in shop"), Told(vault));
            Assert.True(ProjectDeletion.Preview(vault, "store").TryApply(vault, out var problem), problem);
            vault.Save();
            Assert.Contains("FOO", Told(vault), StringComparison.Ordinal);
            Assert.DoesNotContain("foo-", Told(vault), StringComparison.Ordinal);
        }

        var before = File.ReadAllBytes(A);

        using (var vault = Open(7))
        {
            var listed = vault.EnvDifferences();
            var checkpoint = vault.Checkpoint();
            Dismiss(vault);
            Assert.Null(Told(vault));
            Assert.Equal(listed.Select(change => (change.Key, change.EnvValue)), vault.EnvDifferences().Select(change => (change.Key, change.EnvValue)));
            Assert.False(vault.HasChangedSince(checkpoint));
        }

        Assert.Equal(before, File.ReadAllBytes(A));
    }

    [Theory]
    [InlineData("foo-5", "foo-6")]
    [InlineData(null, "foo-6")]
    [InlineData("foo-5", null)]
    public void A_later_value_or_removal_is_told_after_a_dismissal(string? first, string? later)
    {
        Upgrade();
        OldCopyArrives("env:shop", ("FOO", first));

        using (var vault = Open(6))
        {
            Dismiss(vault);
            Assert.Null(Told(vault));
        }

        OldEdit("env:shop", 7, ("FOO", later));
        MergeOldCopy(7);

        using var after = Open(8);
        Assert.Equal(Line("1 key", "FOO in shop"), Told(after));
    }

    [Fact]
    public void A_damaged_file_hides_nothing_and_still_takes_a_dismissal()
    {
        Upgrade();
        OldCopyArrives("env:shop", ("FOO", "foo-5"));
        var junk = new byte[8 * 1024 * 1024];
        new Random(5).NextBytes(junk);
        File.WriteAllBytes(KeypasteHome.DismissedEnvChangesPath(_directory), junk);
        using var vault = Open(6);

        Assert.Equal(Line("1 key", "FOO in shop"), Told(vault));
        Dismiss(vault);
        Assert.Null(Told(vault));
    }

    [Fact]
    public void A_folder_in_the_files_place_hides_nothing_and_stops_nothing()
    {
        Upgrade();
        OldCopyArrives("env:shop", ("FOO", "foo-5"));
        Directory.CreateDirectory(KeypasteHome.DismissedEnvChangesPath(_directory));
        using var vault = Open(6);

        Assert.False(DismissedEnvChanges.Dismiss(vault.EnvDifferences()[0].Records, _directory));
        Assert.Equal(Line("1 key", "FOO in shop"), Told(vault));
    }

    private static string Line(string count, string names) =>
        $"another copy of this vault changed {count} here: {names}. keypaste keeps its own values. Update keypaste on your other computers.";

    private string? Told(Vault vault) => DismissedEnvChanges.Without(vault.EnvDifferences(), _directory) is { Count: > 0 } waiting ? UpgradeNotice.Waiting(waiting) : null;

    private void Dismiss(Vault vault) => Assert.True(DismissedEnvChanges.Dismiss([.. vault.EnvDifferences().SelectMany(change => change.Records)], _directory));

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private Vault Open(int day) => ClaimedVault.Open(A, _password, new ManualClock(Day(day)));

    private void Upgrade()
    {
        using var vault = Open(2);
        VaultUpgrade.Run(vault);
    }

    private void OldCopyArrives(string tag, params (string Name, string? Value)[] changes)
    {
        OldEdit(tag, 5, changes);
        MergeOldCopy(5);
    }

    private void MergeOldCopy(int day)
    {
        var copy = Path.Combine(_directory, "arrives.kdbx");
        File.Copy(B, copy, overwrite: true);
        using var vault = Open(day);
        var merged = vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
    }

    private void OldEdit(string tag, int day, params (string Name, string? Value)[] changes) =>
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env" && entry.HasTag(tag));
            home.CreateBackup(database);

            foreach (var (name, value) in changes)
            {
                if (value is null)
                {
                    home.Strings.Remove(name);
                }
                else
                {
                    home.Strings.Set(name, new ProtectedString(true, value));
                }
            }

            home.LastModificationTime = Day(day).UtcDateTime;
        });

    private static void AddHome(PwGroup shop, string tag, params (string Name, string Value)[] variables)
    {
        var at = Day(1).UtcDateTime;
        var home = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LastAccessTime = at, LocationChanged = at, ExpiryTime = at };
        home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
        home.AddTag(tag);

        foreach (var (name, value) in variables)
        {
            home.Strings.Set(name, new ProtectedString(true, value));
        }

        shop.AddEntry(home, true);
    }

    private static void Rename(Vault vault, string project, string renamed)
    {
        var rename = ProjectRename.Preview(vault, project, renamed);
        Assert.True(rename.TryApply(vault, out var problem), problem);
    }
}
