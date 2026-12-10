using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A person's own copy counted as use (GL-098): KeePass's last access time and usage count move, the modification time and
/// history never do, nothing is saved until a save is made, and an edit is not a use.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultUseTests : IDisposable
{
    private const string _password = "correct horse battery staple";

    private static readonly EntryName _stripe = new("work", "stripe");

    // What the vault stamps from; it never moves, so each edit takes the second after the version it keeps.
    private readonly ManualClock _clock = new();

    // After the seeded item's creation, as a copy is.
    private DateTimeOffset CopiedAt => _clock.GetUtcNow().AddHours(1);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-use-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ACopy_MovesTheAccessTimeAndCount_ButNotTheModificationTimeOrHistory_AndIsNotAnEdit()
    {
        using var vault = Seeded();
        var modified = vault.ReadModifiedTimes()[vault.EntryUuid(_stripe)!];
        var versions = vault.ReadHistory(_stripe)!.Count;
        var bytes = File.ReadAllBytes(VaultPath);
        var edits = 0;
        vault.Edited += (_, _) => edits++;

        Assert.True(vault.CountUse(_stripe, CopiedAt));
        Assert.True(vault.CountUse(_stripe, CopiedAt.AddMinutes(1)));

        Assert.Equal(new PersonUse(CopiedAt.AddMinutes(1), 2), vault.ReadUses()[vault.EntryUuid(_stripe)!]);
        Assert.Equal(modified, vault.ReadModifiedTimes()[vault.EntryUuid(_stripe)!]);
        Assert.Equal(versions, vault.ReadHistory(_stripe)!.Count);
        Assert.Equal(0, edits);
        Assert.True(vault.UsesPending);

        // Not saved per copy, and still what agents are served from.
        Assert.Equal(bytes, File.ReadAllBytes(VaultPath));
        Assert.Equal(SavedRead.Current, vault.ReadSaved(out _));

        Assert.True(vault.SaveUses(TestContext.Current.CancellationToken));
        Assert.False(vault.UsesPending);
        Read(entry => Assert.Equal((CopiedAt.AddMinutes(1).UtcDateTime, 2UL, 0u), (entry.LastAccessTime, entry.UsageCount, entry.History.UCount)));
    }

    [Fact]
    public void NothingUsed_SavesNothing_AndAPendingEditIsLeftToItsOwnSave()
    {
        using var vault = Seeded();
        var bytes = File.ReadAllBytes(VaultPath);

        Assert.False(vault.UsesPending);
        Assert.False(vault.SaveUses(TestContext.Current.CancellationToken));
        Assert.Equal(bytes, File.ReadAllBytes(VaultPath));

        Assert.True(vault.UpdateEntry(new VaultEntry { Title = "stripe", GroupPath = "work", Password = "edited" }));
        Assert.True(vault.CountUse(_stripe, CopiedAt));
        Assert.False(vault.SaveUses(TestContext.Current.CancellationToken));
        Assert.Equal(bytes, File.ReadAllBytes(VaultPath));
    }

    /// <summary>An item is used only by a copy after its last change: an edit moves neither the access time nor the count, and a later edit ends the use.</summary>
    [Fact]
    public void AnEdit_IsNotAUse_AndOnlyACopyAfterTheLastEditCounts()
    {
        using var vault = Seeded();
        Assert.True(vault.UpdateEntry(new VaultEntry { Title = "stripe", GroupPath = "work", Password = "edited" }));
        Assert.Empty(vault.ReadUses());

        // A clock behind the last change still stamps the copy after it, and the next edit, after that copy, ends the use.
        Assert.True(vault.CountUse(_stripe, CopiedAt.AddYears(-1)));
        Assert.Single(vault.ReadUses());
        Assert.True(vault.UpdateEntry(new VaultEntry { Title = "stripe", GroupPath = "work", Password = "edited again" }));
        Assert.Empty(vault.ReadUses());

        Assert.True(vault.CountUse(_stripe, CopiedAt.AddYears(-1)));
        var use = vault.ReadUses()[vault.EntryUuid(_stripe)!];
        Assert.Equal(new PersonUse(_clock.GetUtcNow().AddSeconds(3), 2), use);
        Assert.Equal(_clock.GetUtcNow().AddSeconds(2), vault.ReadModifiedTimes()[vault.EntryUuid(_stripe)!]);

        // An edit's save writes the uses with it.
        vault.Save();
        Assert.False(vault.UsesPending);
        Read(entry => Assert.Equal(2UL, entry.UsageCount));
    }

    /// <summary>
    /// KeePass 2 and keypaste 1.0.0 counted each edit and set the access time to it, and importers set the access time to the last change,
    /// so neither a count nor an access time at the last change is a use.
    /// </summary>
    [Theory]
    [InlineData(0UL)]
    [InlineData(4UL)]
    public void AnAccessAtTheLastChange_IsNoUse_WhateverTheCount(ulong count)
    {
        using (Seeded())
        {
        }

        InFile(entry =>
        {
            entry.LastAccessTime = entry.LastModificationTime;
            entry.UsageCount = count;
        });

        using var vault = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Empty(vault.ReadUses());
    }

    /// <summary>A use is never worth converting an older file, leaving out another program's data, or writing a file that has gone.</summary>
    [Fact]
    public void UsesOfAnOldFormatOrMissingFile_AreNotSaved()
    {
        using (Seeded())
        {
        }

        Kdbx31.SaveAs(VaultPath, _password);
        var old = File.ReadAllBytes(VaultPath);

        using (var vault = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Assert.True(vault.CountUse(_stripe, CopiedAt));
            Assert.False(vault.SaveUses(TestContext.Current.CancellationToken));
            Assert.Equal(old, File.ReadAllBytes(VaultPath));
            Assert.Equal(3, KdbxHeader.Read(VaultPath).FormatMajorVersion);
        }

        File.Delete(VaultPath);
        using var moved = Seeded();
        File.Move(VaultPath, VaultPath + ".moved");
        Assert.True(moved.CountUse(_stripe, CopiedAt));

        Assert.False(moved.SaveUses(TestContext.Current.CancellationToken));
        Assert.False(File.Exists(VaultPath));
    }

    [Fact]
    public void UsesPendingWhenAnotherProgramSaved_AreNotSavedOverIt()
    {
        using var vault = Seeded();
        Assert.True(vault.CountUse(_stripe, CopiedAt));
        InFile(entry => entry.Strings.Set(PwDefs.NotesField, new KeePassLib.Security.ProtectedString(false, "theirs")));

        Assert.Throws<VaultChangedOnDiskException>(() => vault.SaveUses(TestContext.Current.CancellationToken));
        Read(entry => Assert.Equal(("theirs", 0UL), (entry.Strings.ReadSafe(PwDefs.NotesField), entry.UsageCount)));
    }

    private Vault Seeded()
    {
        var vault = ClaimedVault.Create(VaultPath, _password, _clock);
        vault.AddEntry(new VaultEntry { Title = "stripe", GroupPath = "work", Username = "user", Password = "sk-1" });
        vault.Save();
        return vault;
    }

    private void InFile(Action<PwEntry> work) => Open(database =>
    {
        work(Stripe(database));
        database.Save(null);
    });

    private void Read(Action<PwEntry> check) => Open(database => check(Stripe(database)));

    private static PwEntry Stripe(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "stripe");

    private void Open(Action<PwDatabase> use)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_password), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(VaultPath), key, null);
            use(database);
        }
        finally
        {
            database.Close();
        }
    }
}
