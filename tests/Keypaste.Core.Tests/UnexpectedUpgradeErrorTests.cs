using System.Reflection;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Import;
using Keypaste.Core.Internal;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An error nobody expected while a vault is upgraded, reloaded, merged or imported is a failure its caller already answers, and leaves the
/// open vault and every file as they were.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UnexpectedUpgradeErrorTests : IDisposable
{
    private const string _password = "pw";

    private static readonly EntryName _foo = new("env/shop", "FOO");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-error-").FullName;
    private readonly FailingClock _clock = new(new ManualClock(new DateTimeOffset(Day(4))));

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    /// <summary>The vault as a 1.0.2 left it.</summary>
    private string Old => Path.Combine(_directory, "old.kdbx");

    public UnexpectedUpgradeErrorTests()
    {
        using (var vault = ClaimedVault.Create(Old, _password, new ManualClock(new DateTimeOffset(Day(1)))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(Old, _password, database =>
        {
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var old = new PwEntry(true, true) { CreationTime = Day(1), LastModificationTime = Day(1), LastAccessTime = Day(1), LocationChanged = Day(1), Tags = ["env:shop"] };
            old.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            old.Strings.Set("FOO", new ProtectedString(true, "one"));
            database.RootGroup.FindCreateGroup("env", true).FindCreateGroup("shop", true).AddEntry(old, true);
        });
        File.Copy(Old, VaultPath);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Asking_whether_a_vault_needs_the_upgrade()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);

        // Asking reads no time and changes nothing, so only the vault it reads, here closed underneath it, can stop it.
        var interop = (KeePassInterop)Field(typeof(Vault), "_interop").GetValue(vault)!;
        ((PwDatabase)Field(typeof(KeePassInterop), "_database").GetValue(interop)!).Close();

        Assert.True(Assert.Throws<VaultUpgradeException>(() => VaultUpgrade.AsksFirst(vault)).IsFileUnchanged);
        Assert.True(Assert.Throws<VaultUpgradeException>(() => VaultUpgrade.MustConvert(vault)).IsFileUnchanged);

        static FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    }

    /// <summary>The file may have been written by then, so nothing says it was not.</summary>
    [Fact]
    public void Saving_the_upgrade()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);
        vault.WhileWriting = _ => throw new InvalidOperationException(FailingClock.Message);

        var failed = Assert.Throws<VaultUpgradeException>(() => VaultUpgrade.Run(vault));

        Assert.False(failed.IsFileUnchanged);
        Assert.DoesNotContain("wasn't changed", failed.Message, StringComparison.Ordinal);
    }

    /// <summary>Nothing may go on once memory runs out.</summary>
    [Fact]
    public void Running_out_of_memory_is_not_one()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password, _clock);
        _clock.Throws = () => new InsufficientMemoryException();
        Fail(after: 0);

        Assert.Throws<InsufficientMemoryException>(() => VaultUpgrade.Run(vault));
    }

    [Fact]
    public void Reloading_what_another_program_saved()
    {
        using var open = Upgraded();
        File.Copy(Old, VaultPath, overwrite: true);
        Fail(after: 0);

        Unchanged(open, () => Assert.True(Assert.Throws<VaultUpgradeException>(open.Reload).IsFileUnchanged));

        using var reloaded = open.Reload();
        Assert.Equal("one", reloaded.ReadField(_foo, "FOO"));
    }

    /// <summary>It fails as the file is opened, and again where what both copies hold is put together.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merging_what_another_program_saved(bool upgraded)
    {
        using var open = Upgraded();

        if (upgraded)
        {
            using var other = ClaimedVault.Open(Old, _password, new ManualClock(new DateTimeOffset(Day(5))));
            VaultUpgrade.Run(other);
        }

        File.Copy(Old, VaultPath, overwrite: true);

        // A file upgraded already has nothing to convert as it is opened, so only its upkeep asks for the time before the merge converts.
        Fail(after: upgraded ? 1 : 0);

        Unchanged(open, () => Refused(open.MergeAnotherSave()));

        using var merged = open.MergeAnotherSave().Copy;
        Assert.Equal("one", merged!.ReadField(_foo, "FOO"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Merging_a_conflicted_copy(bool save)
    {
        using var open = Upgraded();
        var copy = Path.Combine(_directory, "copy.kdbx");
        ForeignEdit.InFile(Old, _password, database =>
        {
            var old = database.RootGroup.GetEntries(true).Single();
            old.Strings.Set("BAR", new ProtectedString(true, "two"));
            old.LastModificationTime = Day(3);
        });
        File.Copy(Old, copy);
        var before = File.ReadAllBytes(copy);

        // The copy's and the file's upkeep each ask once as they are opened, before the copy is converted.
        Fail(after: 2);

        Unchanged(open, () => Refused(open.MergeConflictedCopy(copy, save)));
        Assert.Equal(before, File.ReadAllBytes(copy));

        Assert.NotNull(open.MergeConflictedCopy(copy, save).Report);
    }

    [Fact]
    public void Importing_a_file()
    {
        using FailingTouch touch = new();
        ForeignEdit.InFile(Old, _password, touch.Mark);
        var before = File.ReadAllBytes(Old);

        Assert.True(Assert.Throws<VaultUpgradeException>(() => KdbxImport.Open(Old, _password, null)).IsFileUnchanged);
        touch.Fails = false;

        Assert.Equal(before, File.ReadAllBytes(Old));
        using var source = KdbxImport.Open(Old, _password, null);
        Assert.Equal(1, source.ProjectCount);
    }

    private static DateTime Day(int day) => new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day - 1);

    private void Fail(int after) => (_clock.LetsThrough, _clock.Fails) = (after, true);

    /// <summary>The vault upgraded and open, with an edit no save wrote.</summary>
    private Vault Upgraded()
    {
        var vault = ClaimedVault.Open(VaultPath, _password, _clock);
        VaultUpgrade.Run(vault);
        vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "unsaved", Password = "mine" });
        return vault;
    }

    private static void Refused(VaultMergeSave merged)
    {
        Assert.Equal((VaultMergeSaveOutcome.NotConverted, (Vault?)null), (merged.Outcome, merged.Copy));
        Assert.StartsWith("keypaste couldn't upgrade this vault. The file wasn't changed. The error: InvalidOperationException at ", merged.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(FailingClock.Message, merged.Reason, StringComparison.Ordinal);
    }

    private void Unchanged(Vault open, Action fails)
    {
        var (file, held) = (File.ReadAllBytes(VaultPath), open.ReadEntries().Select(entry => $"{entry.GroupPath}/{entry.Title}").ToList());

        fails();
        _clock.Fails = false;

        Assert.Equal(file, File.ReadAllBytes(VaultPath));
        Assert.Equal(held, open.ReadEntries().Select(entry => $"{entry.GroupPath}/{entry.Title}").ToList());
        Assert.Equal("mine", open.Find(new EntryName("work", "unsaved"))!.Password);
        Assert.Equal("one", open.ReadField(_foo, "FOO"));
    }
}
