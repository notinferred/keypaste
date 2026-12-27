using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a save, an access change and a restore make of the vault's path once their file may be there: another program can take that file, keep
/// it from being read, touch it or put its own there, at any moment of any attempt.
/// </summary>
/// <remarks>Each test forces one order through the save's hooks and its wait, and reads the disk after, not only the outcome.</remarks>
[Trait("Level", "Integration")]
public sealed class VaultPlacementTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _next = "another long password";
    private const string _taken = "another program moved or deleted the vault's file";

    // Stated rather than read from the product, so a number changed there is seen here.
    private const int _timesWritten = 3;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-placement-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_file_away_for_a_moment_is_saved_once_it_is_back()
    {
        var path = Made();
        using var vault = Edited(path);
        var writes = 0;
        vault.WhileWriting = _ => writes++;
        vault.AfterReplacing = () => File.Move(path, path + ".away");

        vault.SaveWaiting(_ => File.Move(path + ".away", path));

        Assert.Equal(1, writes);
        AssertSaved(vault, path);
    }

    [Fact]
    public void A_file_that_comes_back_after_the_next_attempt_looked_for_it_is_saved()
    {
        var path = Made();
        using var vault = Edited(path);
        var puts = 0;
        vault.AfterReplacing = () =>
        {
            puts++;
            File.Move(path, path + ".away");
        };

        // The second attempt finds nothing there, writes the vault again and meets the first one's file.
        vault.SaveWaiting(_ => vault.WhileWriting = _ => File.Move(path + ".away", path));

        Assert.Equal(1, puts);
        AssertSaved(vault, path);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_file_unreadable_for_a_moment_is_saved_once_it_can_be_read()
    {
        var path = Made();
        using var vault = Edited(path);
        IDisposable? held = null;
        vault.AfterReplacing = () => held ??= Unreadable(path);

        vault.SaveWaiting(_ => held!.Dispose());

        Assert.NotNull(held);
        AssertSaved(vault, path);
    }

    [Fact]
    public void A_file_that_stays_unreadable_is_neither_told_saved_nor_unchanged()
    {
        var path = Made();
        using var vault = Edited(path);
        IDisposable? held = null;
        vault.AfterReplacing = () => held ??= Unreadable(path);

        var refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => { }));
        held!.Dispose();

        Assert.Equal("Couldn't save: the vault's file can't be read, so keypaste can't tell whether it was saved.", refused.Message);
        Assert.Equal("before+mine", Titles(path));
        Assert.True(vault.SaveState().Unwritten);
    }

    /// <summary>A scanner or a sync program can date the file anew: its bytes are the save's, so it is saved.</summary>
    [Fact]
    public void A_file_whose_date_alone_changed_is_saved()
    {
        var path = Made();
        using var vault = Edited(path);
        var puts = 0;
        vault.AfterReplacing = () =>
        {
            puts++;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        };

        vault.SaveWaiting(_ => { });

        Assert.Equal(1, puts);
        AssertSaved(vault, path);
    }

    /// <summary>Other bytes of the same length in the same file are another program's, and are told so.</summary>
    [Fact]
    public void Other_bytes_written_into_the_saved_file_are_not_told_saved()
    {
        var path = Made();
        using var vault = Edited(path);
        byte[]? theirs = null;
        vault.AfterReplacing = () => theirs = ReplacedFile.Put(path, Differs.InTime);

        Assert.Throws<VaultChangedOnDiskException>(() => vault.SaveWaiting(_ => { }));

        Assert.Equal(theirs, File.ReadAllBytes(path));
        Assert.True(vault.SaveState().Unwritten);
    }

    [Fact]
    public void A_first_save_asked_again_after_it_could_not_be_read()
    {
        if (!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess)
        {
            Assert.Skip("This account can read every file.");
        }

        var path = Path.Combine(_directory, "new.kdbx");
        using var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { Title = "before", Password = "p" });
        IDisposable? held = null;
        vault.AfterReplacing = () => held ??= Unreadable(path);

        VaultNotSavedException refused;
        try
        {
            refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => { }));
        }
        finally
        {
            held?.Dispose();
            vault.AfterReplacing = null;
        }

        Assert.Equal("Couldn't save: the vault's file can't be read, so keypaste can't tell whether it was saved.", refused.Message);
        Assert.Equal(VaultSaveStatus.Unsaved, vault.SaveState().Status);
        Assert.Equal("before", Titles(path));

        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        vault.Save();

        AssertSaved(vault, path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_first_save_replaces_no_file_it_did_not_write(bool whileItWaits)
    {
        var theirs = File.ReadAllBytes(Made("theirs.kdbx", "theirs"));
        var path = Path.Combine(_directory, "new.kdbx");
        using var vault = ClaimedVault.Create(path, _master);
        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });

        if (whileItWaits)
        {
            vault.AfterReplacing = () => File.Delete(path);
        }
        else
        {
            File.WriteAllBytes(path, theirs);
        }

        Assert.Throws<VaultChangedOnDiskException>(() => vault.SaveWaiting(_ => File.WriteAllBytes(path, theirs)));

        Assert.Equal(theirs, File.ReadAllBytes(path));
    }

    /// <summary>A save told to replace whatever is there keeps a copy of a version that arrives before it writes again, or between its copy and its rename.</summary>
    [Theory]
    [InlineData(Arrival.WhileItWaits)]
    [InlineData(Arrival.WhileItWaitsForAVaultThatWasGone)]
    [InlineData(Arrival.AtTheLastLook)]
    [InlineData(Arrival.WhileAFirstFileIsWritten)]
    public void A_version_that_arrives_before_an_overwrite_is_kept(Arrival arrival)
    {
        var path = Made();
        var theirs = Made("theirs.kdbx", "theirs");
        var bytes = File.ReadAllBytes(theirs);
        WaitsActing clock = new(Arrive);
        using var vault = Edited(path, clock);
        var gone = arrival is Arrival.WhileItWaitsForAVaultThatWasGone or Arrival.WhileAFirstFileIsWritten;

        if (gone)
        {
            File.Delete(path);
        }

        if (arrival is Arrival.WhileItWaits or Arrival.WhileItWaitsForAVaultThatWasGone)
        {
            var taken = false;
            vault.AfterReplacing = () =>
            {
                if (!taken)
                {
                    taken = true;
                    File.Delete(path);
                    clock.On = true;
                }
            };
        }
        else if (arrival == Arrival.AtTheLastLook)
        {
            // Beside the vault, since a transaction would hold its name by then and refuse the other version.
            vault.WhenWritten = Arrive;
        }
        else
        {
            vault.WhileWriting = _ => Arrive();
        }

        vault.SaveOverwriting();

        Assert.False(File.Exists(theirs), "the other version never arrived");
        Assert.Equal("before+mine", Titles(path));
        Assert.Contains(VaultBackups.List(path), copy => File.ReadAllBytes(copy.Path).SequenceEqual(bytes));

        void Arrive()
        {
            if (File.Exists(theirs))
            {
                File.Move(theirs, path, overwrite: true);
            }
        }
    }

    /// <summary>A checked save leaves a version that arrives while it waits to write again.</summary>
    [Fact]
    public void A_version_that_arrives_before_a_checked_save_writes_again_stays()
    {
        var path = Made();
        var theirs = Made("theirs.kdbx", "theirs");
        using var vault = Edited(path);
        vault.AfterReplacing = () => File.Delete(path);

        Assert.Throws<VaultChangedOnDiskException>(() => vault.SaveWaiting(_ => File.Move(theirs, path)));

        Assert.Equal("theirs", Titles(path));
    }

    /// <summary>The file written again has what the vault had: its mode, or on Windows its access rules, hidden mark, encryption and creation date.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_written_again_has_what_the_vault_had(bool longPath)
    {
        var home = longPath ? Path.Combine(_directory, new string('a', 100), new string('b', 100), new string('c', 60)) : _directory;
        Directory.CreateDirectory(home);
        var path = Made(Path.Combine(home, "vault.kdbx"));
        SetApart(path);
        var had = Properties(path);
        using var vault = Edited(path);
        var puts = 0;
        vault.AfterReplacing = () =>
        {
            if (++puts == 1)
            {
                Assert.Equal(had, Properties(path));
                File.Delete(path);
            }
        };

        vault.SaveWaiting(_ => { });

        Assert.Equal(2, puts);
        Assert.Equal(had, Properties(path));
        AssertSaved(vault, path);
    }

    [Fact]
    public void A_mode_changed_while_the_save_waits_is_not_undone()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Unix files have a mode.");
            return;
        }

        var path = Made();
        SetApart(path);
        using var vault = Edited(path);
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.NotEqual(ownerOnly, File.GetUnixFileMode(path));

        vault.WhenWritten = () =>
        {
            vault.WhenWritten = null;
            throw new IOException("refused");
        };

        vault.SaveWaiting(_ =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, ownerOnly);
            }
        });

        Assert.Equal(ownerOnly, File.GetUnixFileMode(path));
        AssertSaved(vault, path);
    }

    /// <summary>On Linux a save dates its file as any write does, since the date a file was made can't be kept apart there.</summary>
    [Fact]
    public void A_saved_file_is_dated_when_it_was_written()
    {
        var path = Made();
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        using var vault = Edited(path);

        vault.Save();

        Assert.True(File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddMinutes(-2), $"dated {File.GetLastWriteTimeUtc(path):s}");
    }

    /// <summary>However a save ends, a vault another program took from its path is told, with the folder of its earlier versions.</summary>
    [Theory]
    [InlineData(Ending.TakenEachTime, _taken + " as keypaste saved it")]
    [InlineData(Ending.TakenAtTheLastAttempt, _taken + " as keypaste saved it")]
    [InlineData(Ending.TakenBeforeTheDiskIsFull, "the disk is full, and " + _taken)]
    [InlineData(Ending.TakenBeforeTheVaultLocks, "the vault was locked, and " + _taken)]
    public void A_vault_taken_from_its_path_is_told_whatever_the_save_failed_on(Ending end, string why)
    {
        var path = Made();
        using var vault = Edited(path);
        var puts = 0;
        vault.AfterReplacing = () =>
        {
            puts++;
            File.Delete(path);

            if (end == Ending.TakenBeforeTheDiskIsFull)
            {
                vault.WhileWriting = _ => throw new IOException("full", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
            }
            else if (end == Ending.TakenBeforeTheVaultLocks)
            {
                vault.WhenWritten = vault.Dispose;
                vault.WhileWriting = _ => vault.Dispose();
            }
        };

        var refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => { }, attempts: end == Ending.TakenAtTheLastAttempt ? 1 : 8));

        Assert.Equal(end == Ending.TakenEachTime ? _timesWritten : 1, puts);
        Assert.True(refused.IsFileGone);
        Assert.Equal(why, refused.Why);
        Assert.Equal($"Couldn't save: {why}. Earlier versions of the vault are in '{VaultBackups.DirectoryFor(path)}'.", refused.Message);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>A vault's first file that could not be written was never taken.</summary>
    [Fact]
    public void A_first_save_that_fails_says_no_file_was_taken()
    {
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "new.kdbx"), _master);
        vault.WhileWriting = _ => throw new IOException("full", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);

        var refused = Assert.Throws<VaultNotSavedException>(vault.Save);

        Assert.False(refused.IsFileGone);
        Assert.Equal("Couldn't save: the disk is full.", refused.Message);
    }

    /// <summary>The temporary name is any program's to use: what another put there is neither deleted by a save that fails nor written into.</summary>
    [Fact]
    public void A_failed_save_leaves_a_temporary_file_it_did_not_make()
    {
        var path = Made();
        var theirs = Made("theirs.kdbx", "theirs");
        var bytes = File.ReadAllBytes(theirs);
        using var vault = Edited(path);
        vault.BeforeLastLook = () =>
        {
            File.Move(theirs, path + ".tmp", overwrite: true);
            throw new VaultException("refused");
        };

        Assert.Equal("refused", Assert.Throws<VaultException>(vault.Save).Message);

        Assert.Equal(bytes, File.ReadAllBytes(path + ".tmp"));
        Assert.Equal("before", Titles(path));
    }

    /// <summary>One another program has open at the temporary name is told as that, not as an error by number.</summary>
    [Fact]
    public void A_temporary_file_another_program_holds_is_told_as_in_use()
    {
        // Too long for a transaction, so the save writes beside the vault.
        var home = Directory.CreateDirectory(Path.Combine(_directory, new string('a', 100), new string('b', 100), new string('c', 60))).FullName;
        var path = Made(Path.Combine(home, "vault.kdbx"));
        using var vault = Edited(path);
        FileStream? theirs = null;

        VaultNotSavedException refused;
        try
        {
            refused = Assert.Throws<VaultNotSavedException>(() => vault.SaveWaiting(_ => { }, duringAttempt: _ => theirs ??= new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.Read), attempts: 1));
        }
        finally
        {
            theirs?.Dispose();
        }

        Assert.Equal("Couldn't save: another program is using the vault file.", refused.Message);
        Assert.True(File.Exists(path + ".tmp"));
        Assert.Equal("before", Titles(path));
    }

    /// <summary>A password change whose file is away or unreadable for a moment is made, and the vault opens with the new password.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_password_change_whose_file_is_disturbed_for_a_moment_is_told_changed(bool away)
    {
        var path = Made();
        IDisposable? held = null;
        WaitsActing clock = new(() =>
        {
            if (away)
            {
                File.Move(path + ".away", path);
            }
            else
            {
                held!.Dispose();
            }
        })
        { On = true };
        using var vault = ClaimedVault.Open(path, _master, clock);
        var puts = 0;
        vault.AfterReplacing = () =>
        {
            puts++;

            if (away)
            {
                File.Move(path, path + ".away");
            }
            else
            {
                held = Unreadable(path);
            }
        };

        Assert.Equal(VaultAccessOutcome.Changed, Change(vault).Outcome);

        Assert.Equal(1, puts);
        Assert.Equal("before", Titles(path, _next));
    }

    /// <summary>A password change that fails says which password opens what is on disk, by what is there.</summary>
    [Theory]
    [InlineData(Left.Nothing)]
    [InlineData(Left.TheOldVault)]
    [InlineData(Left.TheNewOneAltered)]
    [InlineData(Left.TheNewOneUnreadable)]
    [InlineData(Left.AnotherVersion)]
    public void A_password_change_that_fails_says_which_password_opens_the_vault(Left left)
    {
        var path = Made();
        var old = File.ReadAllBytes(path);
        var theirs = Made("theirs.kdbx", "theirs");
        IDisposable? held = null;
        using var vault = ClaimedVault.Open(path, _master, new WaitsActing(() => { }) { On = true });
        vault.AfterReplacing = () =>
        {
            switch (left)
            {
                case Left.Nothing:
                    File.Delete(path);
                    break;
                case Left.TheOldVault:
                    File.WriteAllBytes(path, old);
                    vault.BeforeLastLook = () => throw new VaultException("refused.");
                    break;
                case Left.TheNewOneAltered:
                    using (var file = new FileStream(path, FileMode.Append))
                    {
                        file.WriteByte(0);
                    }

                    break;
                case Left.TheNewOneUnreadable:
                    held ??= Unreadable(path);
                    break;
                default:
                    File.Move(theirs, path, overwrite: true);
                    break;
            }
        };

        var refused = Assert.ThrowsAny<VaultException>(() => Change(vault));
        held?.Dispose();
        var copy = VaultBackups.List(path)[0].Path;

        switch (left)
        {
            case Left.Nothing:
                Assert.False(File.Exists(path));
                Assert.EndsWith($"The copy at '{copy}' opens with the old credentials, and the file that program took with the new ones.", refused.Message, StringComparison.Ordinal);
                break;
            case Left.TheOldVault:
                Assert.IsType<VaultChangedOnDiskException>(refused);
                Assert.Equal("before", Titles(path));
                break;
            case Left.TheNewOneAltered:
                Assert.Equal("before", Titles(path, _next));
                Assert.EndsWith($"The vault's file opens with the new credentials. Its previous version is kept at '{copy}' and opens with the old ones.", refused.Message, StringComparison.Ordinal);
                break;
            case Left.TheNewOneUnreadable:
                Assert.Equal("before", Titles(path, _next));
                Assert.EndsWith($"so try the new ones, then the old ones. The copy at '{copy}' opens with the old ones.", refused.Message, StringComparison.Ordinal);
                break;
            default:
                Assert.IsType<VaultChangedOnDiskException>(refused);
                Assert.Equal("theirs", Titles(path));
                break;
        }

        Assert.Equal("before", Titles(copy));
        Assert.DoesNotContain("unchanged", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_restored_file_disturbed_for_a_moment_is_restored(bool away)
    {
        var (path, backup) = Restorable();
        var chosen = File.ReadAllBytes(backup.Path);
        IDisposable? held = null;
        var puts = 0;

        ClaimedVault.Restore(
            VaultBackups.Inspect(path, backup, _master),
            beforeReplacing: null,
            waitBetweenAttempts: _ =>
            {
                if (away)
                {
                    File.Move(path + ".away", path);
                }
                else
                {
                    held!.Dispose();
                }
            },
            afterReplacing: () =>
            {
                puts++;

                if (away)
                {
                    File.Move(path, path + ".away");
                }
                else
                {
                    held = Unreadable(path);
                }
            });

        Assert.Equal(1, puts);
        Assert.Equal(chosen, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_directory, ".*.tmp"));
    }

    /// <summary>A restore whose file another program takes or replaces says so with where the backups are, and never that the vault is as it was.</summary>
    [Theory]
    [InlineData(Left.Nothing, "another program moved or deleted the vault's file.")]
    [InlineData(Left.AnotherVersion, "another program saved the vault meanwhile, so that program's version is there now.")]
    [InlineData(Left.TheNewOneUnreadable, "the vault's file can't be read, so keypaste can't tell whether the backup is there.")]
    public void A_restore_that_fails_after_its_rename_says_what_is_there(Left left, string why)
    {
        var (path, backup) = Restorable();
        var before = File.ReadAllBytes(path);
        var theirs = Made("theirs.kdbx", "theirs");
        IDisposable? held = null;
        var puts = 0;

        var refused = Assert.Throws<VaultRestoreException>(() => ClaimedVault.Restore(
            VaultBackups.Inspect(path, backup, _master),
            beforeReplacing: null,
            waitBetweenAttempts: _ => { },
            afterReplacing: () =>
            {
                puts++;

                if (left == Left.Nothing)
                {
                    File.Delete(path);
                }
                else if (left == Left.AnotherVersion)
                {
                    File.Move(theirs, path, overwrite: true);
                }
                else
                {
                    held = Unreadable(path);
                }
            }));
        held?.Dispose();

        Assert.False(refused.IsVaultLeft);
        Assert.Equal($"Couldn't restore: {why} The backups are in '{VaultBackups.DirectoryFor(path)}'.", refused.Message);
        Assert.Equal(left == Left.Nothing ? _timesWritten : 1, puts);
        Assert.Contains(VaultBackups.List(path), copy => File.ReadAllBytes(copy.Path).SequenceEqual(before));
        Assert.Empty(Directory.GetFiles(_directory, ".*.tmp"));
    }

    [Fact]
    public void A_restore_whose_rename_is_refused_leaves_the_vault_and_says_so()
    {
        var (path, backup) = Restorable();
        var before = File.ReadAllBytes(path);
        using var held = OperatingSystem.IsWindows() ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;

        if (held is null)
        {
            Assert.Skip("Only Windows refuses a rename onto a file another handle holds.");
        }

        var refused = Assert.Throws<VaultRestoreException>(() => ClaimedVault.Restore(
            VaultBackups.Inspect(path, backup, _master), beforeReplacing: null, waitBetweenAttempts: _ => { }));

        Assert.True(refused.IsVaultLeft);
        Assert.Equal(before, VaultFiles.ReadAllBytes(path));
    }

    /// <summary>A rename can be made and told as refused, so with the file unreadable nobody can say the vault was left as it was.</summary>
    [Fact]
    public void A_restore_that_cant_read_the_file_after_a_refused_rename_doesnt_say_it_was_left()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows refuses a rename onto a file another handle holds.");
        }

        var (path, backup) = Restorable();
        FileStream? held = null;

        var refused = Assert.Throws<VaultRestoreException>(() => ClaimedVault.Restore(
            VaultBackups.Inspect(path, backup, _master),
            beforeReplacing: null,
            waitBetweenAttempts: _ => { },
            beforeLastLook: () => held ??= new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)));
        held?.Dispose();

        Assert.False(refused.IsVaultLeft);
        Assert.Contains("can't be read", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>When the other version arrives.</summary>
    public enum Arrival
    {
        /// <summary>After the save's file was taken, before it is written again.</summary>
        WhileItWaits,

        /// <summary>The same, where no vault was there as the save began.</summary>
        WhileItWaitsForAVaultThatWasGone,

        /// <summary>After the version there was copied and the save's file written.</summary>
        AtTheLastLook,

        /// <summary>As the save writes a file where there is none.</summary>
        WhileAFirstFileIsWritten,
    }

    /// <summary>How a save whose file was taken ends.</summary>
    public enum Ending
    {
        /// <summary>It is taken as often as it is written.</summary>
        TakenEachTime,

        /// <summary>No attempt is left.</summary>
        TakenAtTheLastAttempt,

        /// <summary>The next attempt finds no space.</summary>
        TakenBeforeTheDiskIsFull,

        /// <summary>The vault locks before the next attempt ends.</summary>
        TakenBeforeTheVaultLocks,
    }

    /// <summary>What another program leaves at the path after the rename.</summary>
    public enum Left
    {
        /// <summary>No file.</summary>
        Nothing,

        /// <summary>The version that was replaced.</summary>
        TheOldVault,

        /// <summary>The written file with a byte more, which still opens.</summary>
        TheNewOneAltered,

        /// <summary>The written file, which nobody can read.</summary>
        TheNewOneUnreadable,

        /// <summary>A vault of its own.</summary>
        AnotherVersion,
    }

    /// <summary>Acts in place of each wait between two attempts, once <see cref="On"/>.</summary>
    private sealed class WaitsActing(Action act) : TimeProvider
    {
        internal bool On { get; set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (On)
            {
                act();
            }

            return System.CreateTimer(callback, state, TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        }
    }

    private static VaultAccessResult Change(Vault vault) =>
        vault.ChangeAccess(new VaultAccessChange(SetPassword: true, AccessKeyfileChange.Keep), _next, _next);

    private string Made(string name = "vault.kdbx", string title = "before")
    {
        var path = Path.Combine(_directory, name);
        using var made = ClaimedVault.Create(path, _master);
        made.AddEntry(new VaultEntry { Title = title, Password = "p" });
        made.Save();
        return path;
    }

    private (string Path, VaultBackup Backup) Restorable()
    {
        var path = Made();
        using var vault = Edited(path);
        vault.Save();
        return (path, VaultBackups.List(path)[0]);
    }

    private static Vault Edited(string path, TimeProvider? clock = null)
    {
        var vault = ClaimedVault.Open(path, _master, clock ?? TimeProvider.System);
        vault.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        return vault;
    }

    private static string Titles(string path, string master = _master)
    {
        using var read = Vault.OpenReadOnly(path, master);
        return string.Join('+', new[] { "before", "mine", "theirs" }.Where(title => read.Find(title) is not null));
    }

    private static void AssertSaved(Vault vault, string path)
    {
        Assert.Equal(VaultSaveStatus.Saved, vault.SaveState().Status);
        Assert.Equal("before+mine", Titles(path));
    }

    /// <summary>Puts the same bytes there in another file, which nobody can read until this is disposed.</summary>
    private static IDisposable Unreadable(string path)
    {
        var bytes = File.ReadAllBytes(path);
        File.Move(path, path + ".aside");
        File.WriteAllBytes(path, bytes);

        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        if (Environment.IsPrivilegedProcess)
        {
            Assert.Skip("This account can read every file.");
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Closed(path);
    }

    private sealed class Closed(string path) : IDisposable
    {
        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
    }

    /// <summary>Gives a file what a new one in its folder would not have.</summary>
    private static void SetApart(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            return;
        }

        var file = new FileInfo(path);
        var rules = file.GetAccessControl();
        rules.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
            System.Security.AccessControl.FileSystemRights.Read,
            System.Security.AccessControl.AccessControlType.Allow));
        file.SetAccessControl(rules);
        File.SetCreationTimeUtc(path, new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc));

        try
        {
            File.Encrypt(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TestContext.Current.AddWarning("This Windows encrypts no files, so the encryption mark was not tested.");
        }

        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
    }

    private static string Properties(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return File.GetUnixFileMode(path).ToString();
        }

        // Each rule once, inherited or not: a save gives the inherited ones as the file's own too, as KeePassLib does.
        SortedSet<string> rules = new(StringComparer.Ordinal);

        foreach (System.Security.AccessControl.FileSystemAccessRule rule in new FileInfo(path).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(System.Security.Principal.SecurityIdentifier)))
        {
            rules.Add($"{rule.AccessControlType} {rule.IdentityReference} {rule.FileSystemRights}");
        }

        var marks = File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.Encrypted);
        return $"{marks}; {File.GetCreationTimeUtc(path):s}; {string.Join(", ", rules)}";
    }
}
