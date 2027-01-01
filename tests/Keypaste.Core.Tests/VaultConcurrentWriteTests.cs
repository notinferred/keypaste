using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A save from a stale copy is refused rather than allowed to revert somebody else's write.
/// </summary>
/// <remarks>
/// <para>
/// A vault is held in memory and written back whole, so the loser of this race does not merely lose
/// a merge — the winner's entry vanishes with no history item, because it never existed in the
/// saving process's tree for KeePass to snapshot. It is not in KeePassXC's History tab. It is not
/// anywhere. That is why this is a guard rather than a paragraph in docs/security-model.md.
/// </para>
/// <para>
/// <b>Every test here asserts on the data, not only on the exception type.</b> An implementation
/// that throws and writes anyway satisfies <c>Assert.Throws</c> perfectly and loses the write
/// regardless, so the exception is checked and then the file is reopened and read.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultConcurrentWriteTests : IDisposable
{
    internal const string MasterPassword = "correct horse battery staple";

    private readonly string _directory;

    public VaultConcurrentWriteTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-concurrent-tests-").FullName;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_save_over_a_file_changed_since_it_was_opened_is_refused()
    {
        var path = NewVault();

        using var first = ClaimedVault.Open(path, MasterPassword);

        using (var second = ClaimedVault.Open(path, MasterPassword))
        {
            second.AddEntry(new VaultEntry { Title = "from-the-terminal", Password = "second" });
            second.Save();
        }

        first.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });

        Assert.Throws<VaultChangedOnDiskException>(first.Save);

        // The claim is about the data surviving, so read it.
        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(reopened.Find("from-the-terminal"));
        Assert.Null(reopened.Find("from-the-window"));
    }

    /// <summary>
    /// The positive control, and the mutation most likely to ship: a stamp taken once at open and
    /// never refreshed makes a user's <em>second</em> edit fail forever on a conflict that is not
    /// there.
    /// </summary>
    [Fact]
    public void A_second_save_in_the_same_session_still_succeeds()
    {
        var path = NewVault();

        using var vault = ClaimedVault.Open(path, MasterPassword);

        vault.AddEntry(new VaultEntry { Title = "first-edit", Password = "a" });
        vault.Save();

        vault.AddEntry(new VaultEntry { Title = "second-edit", Password = "b" });
        vault.Save();

        vault.AddEntry(new VaultEntry { Title = "third-edit", Password = "c" });
        vault.Save();

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(reopened.Find("first-edit"));
        Assert.NotNull(reopened.Find("second-edit"));
        Assert.NotNull(reopened.Find("third-edit"));
    }

    [Fact]
    public void A_vault_nobody_else_touched_saves_exactly_as_before()
    {
        var path = NewVault();

        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "quiet", Password = "p" });

        Assert.Null(Record.Exception(vault.Save));
        Assert.False(vault.HasFileChangedSinceOpen());
    }

    [Fact]
    public void A_change_is_visible_before_the_save_that_would_lose_it()
    {
        var path = NewVault();

        using var first = ClaimedVault.Open(path, MasterPassword);
        Assert.False(first.HasFileChangedSinceOpen());

        using (var second = ClaimedVault.Open(path, MasterPassword))
        {
            second.AddEntry(new VaultEntry { Title = "elsewhere", Password = "x" });
            second.Save();
        }

        Assert.True(first.HasFileChangedSinceOpen());
    }

    /// <summary>
    /// A vault rewritten with the same contents is still a change.
    /// </summary>
    /// <remarks>
    /// Every save regenerates the master seed and the nonces, so two saves of identical contents produce
    /// different bytes. A detector built on file length would miss this one entirely, and a
    /// second writer saving without changing a field is exactly what "I opened it in KeePassXC and
    /// pressed save" looks like.
    /// </remarks>
    [Fact]
    public void A_rewrite_with_the_same_contents_is_still_a_change()
    {
        var path = NewVault();

        using var first = ClaimedVault.Open(path, MasterPassword);

        using (var second = ClaimedVault.Open(path, MasterPassword))
        {
            second.Save();
        }

        Assert.True(first.HasFileChangedSinceOpen());
        Assert.Throws<VaultChangedOnDiskException>(first.Save);
    }

    [Fact]
    public void Overwriting_is_available_to_a_caller_that_asked_a_person_first()
    {
        var path = NewVault();

        using var first = ClaimedVault.Open(path, MasterPassword);

        using (var second = ClaimedVault.Open(path, MasterPassword))
        {
            second.AddEntry(new VaultEntry { Title = "from-the-terminal", Password = "second" });
            second.Save();
        }

        first.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        first.SaveOverwriting(SourceSnapshot.Digest(path));

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(reopened.Find("from-the-window"));

        // Named rather than implied: overwriting discards the other write, which is the whole
        // reason it is a second method with a second name instead of a flag on Save.
        Assert.Null(reopened.Find("from-the-terminal"));
    }

    /// <summary>
    /// An overwrite re-stamps, so the next ordinary save is not still in conflict.
    /// </summary>
    [Fact]
    public void A_save_after_an_overwrite_is_not_refused()
    {
        var path = NewVault();

        using var first = ClaimedVault.Open(path, MasterPassword);

        using (var second = ClaimedVault.Open(path, MasterPassword))
        {
            second.AddEntry(new VaultEntry { Title = "elsewhere", Password = "x" });
            second.Save();
        }

        first.SaveOverwriting(SourceSnapshot.Digest(path));
        first.AddEntry(new VaultEntry { Title = "afterwards", Password = "y" });

        Assert.Null(Record.Exception(first.Save));
    }

    /// <summary>
    /// A vault that has never been written has nothing to be in conflict with.
    /// </summary>
    /// <remarks>
    /// <c>Vault.Create</c> writes nothing until the first save, so a stamp taken in the constructor
    /// would be a stamp of a file that is not there — and every <c>keypaste init</c> would fail.
    /// </remarks>
    [Fact]
    public void A_freshly_created_vault_saves_without_a_conflict()
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, "fresh")).FullName, "vault.kdbx");

        using var vault = ClaimedVault.Create(path, MasterPassword);
        Assert.False(vault.HasFileChangedSinceOpen());

        vault.AddEntry(new VaultEntry { Title = "new", Password = "p" });
        Assert.Null(Record.Exception(vault.Save));

        vault.AddEntry(new VaultEntry { Title = "newer", Password = "p" });
        Assert.Null(Record.Exception(vault.Save));
    }

    /// <summary>
    /// A write landing straight after this vault's save is another program's, not this vault's own.
    /// </summary>
    /// <remarks>
    /// Stamped by reading the file back after the save, the vault took that write for its own state,
    /// and its next save reverted it. The stamp is the digest of the bytes the save wrote.
    /// </remarks>
    [Fact]
    public void A_write_landing_straight_after_a_save_is_not_taken_for_its_own()
    {
        var path = NewVault();

        using var first = ClaimedVault.Open(path, MasterPassword);
        using var second = ClaimedVault.Open(path, MasterPassword);

        first.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        first.SaveWaiting(null, afterReplacing: () =>
        {
            second.AddEntry(new VaultEntry { Title = "from-the-terminal", Password = "second" });
            second.SaveOverwriting(SourceSnapshot.Digest(path));
        });

        Assert.True(first.HasFileChangedSinceOpen());

        first.AddEntry(new VaultEntry { Title = "a-later-edit", Password = "third" });
        Assert.Throws<VaultChangedOnDiskException>(first.Save);

        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(reopened.Find("from-the-terminal"));
        Assert.Null(reopened.Find("a-later-edit"));
    }

    /// <summary>
    /// Another program's save landing while this vault derives its keys is refused at the attempt's re-read.
    /// </summary>
    [Fact]
    public void Another_programs_save_landing_while_keys_are_derived_is_refused()
    {
        var path = NewVault();
        var theirs = AnotherProgramsSave(path);

        using var first = ClaimedVault.Open(path, MasterPassword);
        first.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        LandWhileDeriving(first, path, theirs);

        Assert.Throws<VaultChangedOnDiskException>(first.Save);

        AssertTheirSaveKept(first, path);
    }

    /// <summary>
    /// Another program's save landing after the attempt's re-read is refused immediately before the rename.
    /// </summary>
    [Fact]
    public void Another_programs_save_landing_before_the_rename_is_refused()
    {
        var path = NewVault();
        var theirs = AnotherProgramsSave(path);

        using var first = ClaimedVault.Open(path, MasterPassword);
        first.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });

        Assert.Throws<VaultChangedOnDiskException>(() =>
            first.SaveWaiting(null, duringAttempt: _ => File.Copy(theirs, path, overwrite: true)));

        AssertTheirSaveKept(first, path);
    }

    /// <summary>Another program's file that arrives once the save has read the old one is seen by the last look, whichever one thing tells the two apart.</summary>
    [Theory]
    [InlineData(Differs.InIdentity)]
    [InlineData(Differs.InSize)]
    [InlineData(Differs.InTime)]
    public void A_file_put_there_after_the_save_read_the_old_one_is_kept(Differs differs)
    {
        var path = NewVaultOutsideTransactions();
        byte[]? theirs = null;
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.BeforeLastLook = () => theirs ??= ReplacedFile.Put(path, differs);

        Assert.Throws<VaultChangedOnDiskException>(vault.Save);

        Assert.Equal(theirs, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        Assert.True(vault.SaveState().Unwritten);
    }

    /// <summary>Where Windows makes the save a transaction, that holds the vault's name by its last look, so another program's file is refused rather than overwritten.</summary>
    [Fact]
    public void A_transacted_save_holds_the_vaults_name_from_its_last_look_on()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Transactional NTFS is a Windows file system feature.");
        }

        var path = NewVault();
        var theirs = AnotherProgramsSave(path);
        Exception? refused = null;
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.BeforeLastLook = () => refused = Record.Exception(() => File.Move(theirs, path, overwrite: true));

        vault.Save();

        Assert.True(refused is IOException or UnauthorizedAccessException, $"the other file was put there: {refused}");
        Assert.True(File.Exists(theirs));
        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(reopened.Find("from-the-window"));
    }

    /// <summary>A program can delete the vault and then move its own file there, as KeePass does without file transactions: the save that saw the vault gone doesn't replace that file.</summary>
    [Fact]
    public void A_file_that_arrives_after_the_save_saw_the_vault_deleted_is_kept()
    {
        var path = NewVaultOutsideTransactions();
        var theirs = AnotherProgramsSave(path);
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.WhileWriting = _ => File.Delete(path);
        vault.BeforeLastLook = () => MoveTheirs();

        Assert.Throws<VaultChangedOnDiskException>(() => vault.SaveWaiting(_ => MoveTheirs()));

        AssertTheirSaveKept(vault, path);

        void MoveTheirs()
        {
            if (File.Exists(theirs))
            {
                File.Move(theirs, path);
            }
        }
    }

    /// <summary>The file looked at is the file replaced, so a link pointed at another copy meanwhile leaves the newer version it named before alone.</summary>
    [Fact]
    public void A_link_pointed_elsewhere_during_a_save_is_a_change()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Making a link takes a privilege on Windows.");
        }

        var path = NewVault();
        var theirs = AnotherProgramsSave(path);
        var elsewhere = Path.Combine(_directory, "elsewhere.kdbx");
        File.Copy(path, elsewhere);
        var link = VaultSaveTests.Link(Path.Combine(_directory, "link.kdbx"), path);
        using var vault = ClaimedVault.Open(link, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.WhileWriting = _ =>
        {
            File.Copy(theirs, path, overwrite: true);
            File.Delete(link);
            File.CreateSymbolicLink(link, elsewhere);
        };

        Assert.Throws<VaultChangedOnDiskException>(vault.Save);

        Assert.Equal(File.ReadAllBytes(theirs), File.ReadAllBytes(path));
    }

    /// <summary>A rename that fails leaves nothing it wrote beside the vault, also when no later attempt can read the vault.</summary>
    [Fact]
    public void A_save_whose_rename_fails_leaves_no_temporary_file()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows refuses a rename onto a file another handle holds.");
        }

        var path = NewVaultOutsideTransactions();
        FileStream? held = null;
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.BeforeLastLook = () => held ??= new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);

        try
        {
            Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ =>
            {
                held?.Dispose();
                held = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            }));
        }
        finally
        {
            held?.Dispose();
        }

        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    /// <summary>The same bytes put there again are no other version, so the save goes ahead over them once it has read them, but not over a file that is put there after the last read.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void The_same_bytes_in_another_file_stop_the_save_only_when_unread(int times, bool saves)
    {
        var path = NewVaultOutsideTransactions();
        var again = 0;
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.BeforeLastLook = () =>
        {
            if (++again <= times)
            {
                File.Copy(path, path + ".same");
                File.Move(path + ".same", path, overwrite: true);
            }
        };

        Assert.Equal(saves, Record.Exception(vault.Save) is null);

        Assert.Equal(3, again);
        using var reopened = ClaimedVault.Open(path, MasterPassword);
        Assert.Equal(saves, reopened.Find("from-the-window") is not null);
    }

    /// <summary>A file system that tells nothing of a file's identity, or never says the same twice, still gets its save, and size and time alone show another file.</summary>
    [Fact]
    public void A_file_without_a_lasting_identity_is_told_by_its_size_and_time()
    {
        var path = NewVault();
        var digest = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        var number = 0UL;
        VaultFiles.Sighting? Without(string at) => VaultFiles.Sighting.Of(at) is { } seen ? seen with { Device = 0, Number = 0 } : null;
        VaultFiles.Sighting? Unsteady(string at) => VaultFiles.Sighting.Of(at) is { } seen ? seen with { Number = ++number } : null;

        Assert.True(VaultFiles.Sighting.Of(path) is { Number: not 0 });
        Assert.True(VaultFiles.StillHolds(path, digest, null, Without));
        Assert.True(VaultFiles.StillHolds(path, digest, null, Unsteady));
        Assert.True(VaultFiles.StillHolds(path, digest, null, _ => null));

        // Every read sees another number, so the last one rests on size and time, whichever read the other file arrives at.
        foreach (var at in new[] { 1, 2, 3 })
        {
            var copy = Path.Combine(_directory, $"copy-{at}.kdbx");
            File.Copy(path, copy);
            var read = 0;

            Assert.False(VaultFiles.StillHolds(
                copy,
                digest,
                () =>
                {
                    if (++read == at)
                    {
                        ReplacedFile.Put(copy, Differs.InTime);
                    }
                },
                Unsteady));
        }

        var gone = Path.Combine(_directory, "gone.kdbx");
        File.Copy(path, gone);
        Assert.Throws<FileNotFoundException>(() => VaultFiles.StillHolds(gone, digest, () => File.Delete(gone)));

        var put = false;
        Assert.False(VaultFiles.StillHolds(path, digest, () => put = put || ReplacedFile.Put(path, Differs.InTime).Length > 0, Without));
    }

    /// <summary>A vault's file that can't be read for a moment is waited for, and then saved over, or not if it is another version by then.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_that_cannot_be_read_for_a_moment_is_waited_for(bool another)
    {
        var path = NewVault();
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        var theirs = another ? ReplacedFile.Put(path, Differs.InIdentity) : [];
        using var closed = new Unreadable(path);
        var waits = 0;

        void Wait(int attempt)
        {
            waits++;
            closed.Dispose();
        }

        if (another)
        {
            Assert.Throws<VaultChangedOnDiskException>(() => vault.SaveWaiting(Wait));
            Assert.Equal(theirs, File.ReadAllBytes(path));
        }
        else
        {
            vault.SaveWaiting(Wait);
            using var reopened = ClaimedVault.Open(path, MasterPassword);
            Assert.NotNull(reopened.Find("from-the-window"));
        }

        Assert.Equal(1, waits);
    }

    /// <summary>One that stays unreadable is left alone: the edits stay pending, the save says why, and overwriting it stays the person's to choose.</summary>
    [Fact]
    public void A_file_that_stays_unreadable_is_left_alone_and_the_save_says_so()
    {
        var path = NewVault();
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        var theirs = ReplacedFile.Put(path, Differs.InIdentity);

        using (new Unreadable(path))
        {
            var refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => { }));
            Assert.Equal("Couldn't save: the vault's file can't be read, so keypaste can't tell whether another program changed it.", refused.Message);
        }

        Assert.Equal(theirs, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        Assert.NotNull(vault.Find("from-the-window"));
        Assert.True(vault.SaveState().Unwritten);

        vault.SaveOverwriting(SourceSnapshot.Digest(path));
        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
    }

    /// <summary>A sync program can take the vault's file away for a moment: the save writes the vault, and what was taken away is still whole.</summary>
    [Fact]
    public void A_vault_taken_away_while_a_save_writes_is_saved_and_the_taken_file_is_whole()
    {
        var path = Path.Combine(_directory, "taken.kdbx");
        var taken = Path.Combine(_directory, "taken-away.kdbx");
        using var vault = ClaimedVault.Create(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "before", Password = "p" });
        vault.Save();
        vault.AddEntry(new VaultEntry { Title = "after", Password = "p" });
        vault.WhileWriting = _ =>
        {
            if (!File.Exists(taken))
            {
                File.Move(path, taken);
            }
        };

        vault.Save();

        using var saved = ClaimedVault.Open(path, MasterPassword);
        using var away = ClaimedVault.Open(taken, MasterPassword);
        Assert.NotNull(saved.Find(new EntryName(string.Empty, "after")));
        Assert.NotNull(away.Find(new EntryName(string.Empty, "before")));
    }

    /// <summary>A save refused at its last look leaves the vault's file with its bytes and its attributes, and nothing it wrote.</summary>
    [Fact]
    public void A_save_refused_at_its_last_look_leaves_a_hidden_vault_hidden()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows keeps a hidden mark that a save takes off and puts back.");
        }

        var path = NewVault();
        var before = File.ReadAllBytes(path);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        string? written = null;
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "after", Password = "p" });
        vault.WhileWriting = file => written = file;
        vault.BeforeLastLook = () => throw new VaultException("refused");

        Assert.Throws<VaultException>(vault.Save);

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
        Assert.False(File.Exists(written));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));

        vault.BeforeLastLook = null;
        vault.Save();

        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
    }

    /// <summary>A program that takes the file a save just put there gets it, and the save writes the vault again, twice at most, before it says saved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_saved_file_another_program_takes_at_once_is_written_again(bool firstSave)
    {
        var path = Path.Combine(_directory, "taken-after.kdbx");
        using var vault = ClaimedVault.Create(path, MasterPassword);

        if (!firstSave)
        {
            vault.Save();
        }

        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        var taken = 0;
        vault.AfterReplacing = () =>
        {
            if (++taken <= 2)
            {
                File.Move(path, Path.Combine(_directory, $"taken-{taken}.kdbx"));
            }
        };

        vault.SaveWaiting(_ => { });

        Assert.Equal(3, taken);
        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        using var saved = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(saved.Find("mine"));
    }

    /// <summary>A file taken each time is never told as saved: the save says so, and what was not saved stays in the open vault for the next.</summary>
    [Fact]
    public void A_saved_file_another_program_takes_every_time_is_not_told_saved()
    {
        var path = NewVault();
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        vault.AfterReplacing = () => File.Delete(path);

        var refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => { }));

        Assert.True(refused.IsFileGone);
        Assert.Equal("another program moved or deleted the vault's file as keypaste saved it", refused.Why);
        Assert.NotNull(vault.Find("mine"));
        Assert.Equal(VaultSaveStatus.Unreadable, vault.SaveState().Status);

        vault.AfterReplacing = null;
        vault.Save();
        using var saved = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(saved.Find("mine"));
    }

    /// <summary>Another program's version that is there as a save looks for its own is a change to merge, not a save.</summary>
    [Fact]
    public void Another_version_there_after_the_rename_is_a_change()
    {
        var path = NewVault();
        var theirs = AnotherProgramsSave(path);
        using var vault = ClaimedVault.Open(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        vault.AfterReplacing = () => File.Move(theirs, path, overwrite: true);

        Assert.Throws<VaultChangedOnDiskException>(vault.Save);

        vault.AfterReplacing = null;
        using var merged = vault.MergeAnotherSave().Copy!;
        using var saved = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(saved.Find("from-the-window"));
        Assert.NotNull(saved.Find("from-the-terminal"));
    }

    /// <summary>A sync program can take the save's temporary file: the next attempt writes it again.</summary>
    [Fact]
    public void A_save_whose_temporary_file_is_taken_writes_it_again()
    {
        var path = Path.Combine(_directory, "temporary.kdbx");
        using var vault = ClaimedVault.Create(path, MasterPassword);
        vault.Save();
        vault.AddEntry(new VaultEntry { Title = "after", Password = "p" });
        string? written = null;
        var attempts = 0;
        vault.WhileWriting = file => (written, attempts) = (file, attempts + 1);
        vault.BeforeLastLook = () =>
        {
            if (attempts == 1)
            {
                File.Delete(written!);
            }
        };

        vault.Save();

        Assert.Equal(2, attempts);
        using var saved = ClaimedVault.Open(path, MasterPassword);
        Assert.NotNull(saved.Find(new EntryName(string.Empty, "after")));
        Assert.False(File.Exists(written));
    }

    /// <summary>A file nobody may read until this is disposed, though it can still be replaced.</summary>
    private sealed class Unreadable : IDisposable
    {
        private readonly string _path;
        private readonly FileStream? _held;
        private readonly UnixFileMode _mode;

        internal Unreadable(string path)
        {
            _path = path;

            if (OperatingSystem.IsWindows())
            {
                // Shares deletion and nothing else, so another reader is refused.
                _held = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Delete);
                return;
            }

            if (Environment.IsPrivilegedProcess)
            {
                Assert.Skip("This account can read every file.");
            }

            _mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.UserWrite);
        }

        public void Dispose()
        {
            _held?.Dispose();

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_path, _mode);
            }
        }
    }

    [Fact]
    public void Overwriting_leaves_a_save_that_landed_while_keys_were_derived()
    {
        var path = NewVault();
        var theirs = AnotherProgramsSave(path);
        var asked = SourceSnapshot.Digest(path);

        using var first = ClaimedVault.Open(path, MasterPassword);
        first.AddEntry(new VaultEntry { Title = "from-the-window", Password = "first" });
        LandWhileDeriving(first, path, theirs);

        Assert.Throws<VaultChangedOnDiskException>(() => first.SaveOverwriting(asked));

        AssertTheirSaveKept(first, path);
    }

    /// <summary>A copy of the vault at <paramref name="path"/> that another program saved with one more item, in a folder of its own.</summary>
    /// <remarks>The folder's name is short, since its backups' paths must stay within Windows' path limit.</remarks>
    private string AnotherProgramsSave(string path)
    {
        var theirs = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, Path.GetRandomFileName())).FullName, "vault.kdbx");
        File.Copy(path, theirs);

        using var other = ClaimedVault.Open(theirs, MasterPassword);
        other.AddEntry(new VaultEntry { Title = "from-the-terminal", Password = "second" });
        other.Save();

        return theirs;
    }

    /// <summary>Has another program's save land once the vault's next save derived a key, which its own read-back then derives again.</summary>
    private static void LandWhileDeriving(Vault vault, string path, string theirs)
    {
        Assert.True(vault.StrengthenKeyDerivation(new(new(KeyDerivationFunction.Argon2d, 2, CheapKeyDerivation.Memory, KdbxFormat.Argon2Parallelism))));
        var salt = KeptKeyTests.Header(File.ReadAllBytes(path), out _)[11];
        vault.AfterSerializing = bytes =>
        {
            Assert.NotEqual(salt, KeptKeyTests.Header(bytes, out _)[11]);
            File.Copy(theirs, path, overwrite: true);
            return bytes;
        };
    }

    private static void AssertTheirSaveKept(Vault refused, string path)
    {
        using (var reopened = ClaimedVault.Open(path, MasterPassword))
        {
            Assert.NotNull(reopened.Find("from-the-terminal"));
            Assert.Null(reopened.Find("from-the-window"));
        }

        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        Assert.NotNull(refused.Find("from-the-window"));
        Assert.True(refused.SaveState().Unwritten);
    }

    /// <summary>A vault a save replaces with a plain rename on every system: on Windows its path is too long for a transaction.</summary>
    private string NewVaultOutsideTransactions([System.Runtime.CompilerServices.CallerMemberName] string name = "") =>
        NewVault(OperatingSystem.IsWindows() ? Path.Combine(name, new string('a', 100), new string('b', 100), new string('c', 60)) : name);

    private string NewVault([System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        var home = Directory.CreateDirectory(Path.Combine(_directory, name)).FullName;
        var path = Path.Combine(home, "vault.kdbx");

        using var vault = ClaimedVault.Create(path, MasterPassword);
        vault.AddEntry(new VaultEntry { Title = "seed", Password = "seed" });
        vault.Save();

        return path;
    }
}
