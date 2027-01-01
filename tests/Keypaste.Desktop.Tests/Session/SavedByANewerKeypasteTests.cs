using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A newer keypaste saves the open vault in a format this one can't read: the app says so and to update, and no save, lock, quit or button
/// writes over that file. Save what's open here looks at the file again, and leaves any but the one it was offered for.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SavedByANewerKeypasteTests : IDisposable
{
    private const string _said = "A newer keypaste saved this vault, and this version can’t take that in. The file wasn’t changed, and what’s open here stays open. Update keypaste.";
    private const string _damaged = "Another program saved this vault with a damaged format mark, so keypaste can’t read it. What’s open here stays open.";
    private const string _keeps = " “Save what’s open here” replaces that file and keeps a copy of it with the backups.";
    private const string _unknown = "Another program saved this vault with settings keypaste doesn’t know, or the file is damaged, so it was left alone. See whether KeePassXC opens it. If you move the file away, you can save what’s open here back to its place.";
    private const string _memory = "Opening what another program saved takes more memory than keypaste can use on this computer, so the file was left alone. If you move the file away, you can save what’s open here back to its place.";
    private const string _settling = "Another program may still be writing this vault. keypaste is waiting for the file to settle.";
    private const string _lost = " Your unsaved edit is lost when the vault locks.";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly TempVault _fixture = new();
    private readonly ManualClock _time = new(AppClock.Start);
    private readonly FailingTouch _touch = new();
    private readonly AppAuthority _authority;

    public SavedByANewerKeypasteTests()
    {
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
        _authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, _time, home: _fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(_fixture.Path_, TempVault.Password));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private AppVaultSession Session => _authority.Session;

    private string File_ => _fixture.Path_;

    public void Dispose()
    {
        _authority.Dispose();
        _touch.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task It_is_said_with_no_offer_to_overwrite_and_the_next_save_says_what_it_did_not_save()
    {
        using var shell = Shell();
        var theirs = SaveNewer();

        await Until(shell, () => shell.HasVaultChanged);

        Assert.Equal(_said, shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);
        Assert.False(shell.OffersReload);
        Assert.True(Session.IsUnlocked);

        var write = Session.Write(Add, added => added);
        await shell.Merging.WaitAsync(_wait, Token);

        Assert.Equal($"Not saved. {_said}", write.Problem("add this again"));
        Assert.Null(Session.Unlocked!.Find("env/app/MINE"));
        Assert.Equal(_said, shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);
        Assert.Equal(theirs, File.ReadAllBytes(File_));
    }

    [Fact]
    public async Task A_change_that_saves_for_itself_says_so_too()
    {
        var theirs = SaveNewer();

        var write = await Session.WriteWholeAsync((vault, save) =>
        {
            save(vault);
            return true;
        });

        Assert.Equal($"Not saved. {_said}", write.Problem("import again"));
        Assert.Equal(theirs, File.ReadAllBytes(File_));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lock_or_a_quit_writes_nothing_over_it_and_names_what_was_not_saved(bool quits)
    {
        List<DroppedEdit> lost = [];
        Session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        using var held = new ManualResetEventSlim();
        var before = Session.WritingAsync(() => held.Wait(_wait, Token));
        var owed = Session.WriteThroughLockAsync(Add, added => added, _ => DroppedEdit.Of(Session.Identity, "MINE") ?? new DroppedEdit("MINE", null, string.Empty));
        var theirs = SaveNewer();

        if (quits)
        {
            _authority.Dispose();
        }
        else
        {
            Session.Lock(VaultLockReason.Manual);
        }

        held.Set();
        await before.WaitAsync(_wait, Token);
        var written = await owed.WaitAsync(_wait, Token);

        Assert.Equal(WriteOutcome.Locked, written.Outcome);
        Assert.Equal("MINE", Assert.Single(lost).Item);
        Assert.Equal(theirs, File.ReadAllBytes(File_));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_conflicted_copy_says_so_and_changes_no_file(bool copyIsNewer)
    {
        var copy = Path.Combine(Path.GetDirectoryName(File_)!, $"{Path.GetFileNameWithoutExtension(File_)} (conflicted copy).kdbx");
        File.Copy(File_, copy);
        UpgradeFixture.WriteFormat(copyIsNewer ? copy : File_, "2", TempVault.Password);
        var (vaultBytes, copyBytes) = (File.ReadAllBytes(File_), File.ReadAllBytes(copy));
        using var recommendations = new RecommendationsViewModel(Session, _fixture.Home);
        var row = new ConflictedCopyRow(recommendations, copy);

        foreach (var ask in (Func<ConflictedCopyRow, Task>[])[recommendations.ReviewAsync, recommendations.MergeAsync])
        {
            await ask(row);

            Assert.Equal("This copy can't be merged: a newer keypaste saved it or your vault, and this version can't take that in. No file was changed. Update keypaste, then merge it.", row.Message);
        }

        Assert.Equal(vaultBytes, File.ReadAllBytes(File_));
        Assert.Equal(copyBytes, File.ReadAllBytes(copy));
    }

    [Theory]
    [InlineData("too much memory", "opening the file takes more memory than keypaste can use on this computer, so it was left alone")]
    [InlineData("an unknown cipher", "another program saved the file with settings keypaste doesn't know, or it is damaged, so it was left alone; see whether KeePassXC opens it")]
    public async Task A_conflicted_copy_this_keypaste_cant_open_says_why(string kind, string said)
    {
        var copy = Path.Combine(Path.GetDirectoryName(File_)!, $"{Path.GetFileNameWithoutExtension(File_)} (conflicted copy).kdbx");
        File.Copy(File_, copy);
        UnopenedFiles.Make(copy, TempVault.Password, kind);
        using var recommendations = new RecommendationsViewModel(Session, _fixture.Home);
        var row = new ConflictedCopyRow(recommendations, copy);

        await recommendations.MergeAsync(row);

        Assert.Equal($"This copy can't be merged: {said}.", row.Message);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void A_reload_keeps_what_is_open_and_says_to_update()
    {
        var theirs = SaveNewer();

        var result = Session.Reload();

        Assert.Equal((ReloadOutcome.Failed, _said), (result.Outcome, result.Reason));
        Assert.True(Session.IsUnlocked);
        Assert.Equal(theirs, File.ReadAllBytes(File_));
    }

    /// <summary>The offer was made for a file keypaste could not read, or for none, and another is there by the time it is taken.</summary>
    [Theory]
    [InlineData(true, "readable")]
    [InlineData(true, "newer")]
    [InlineData(true, "another unreadable")]
    [InlineData(false, "readable")]
    [InlineData(false, "newer")]
    [InlineData(false, "another unreadable")]
    public async Task Save_whats_open_here_leaves_a_file_it_was_not_offered_for(bool wasUnreadable, string now)
    {
        using var shell = Shell();
        var whole = File.ReadAllBytes(File_);

        if (wasUnreadable)
        {
            File.WriteAllBytes(File_, whole[..(whole.Length / 2)]);
        }
        else
        {
            File.Delete(File_);
        }

        await Until(shell, () => shell.OffersSaveOverFile);
        File.WriteAllBytes(File_, now == "another unreadable" ? whole[..(whole.Length / 3)] : whole);

        if (now == "newer")
        {
            SaveNewer();
        }
        else if (now == "readable")
        {
            SaveElsewhere();
        }

        var theirs = File.ReadAllBytes(File_);
        shell.SaveOverFileCommand.Press();

        Assert.Equal(theirs, File.ReadAllBytes(File_));
        Assert.Equal("The file changed after keypaste offered to save over it, so keypaste left it alone.", shell.Notice);
    }

    /// <summary>What ran out of memory once, or was held as the merge read it, can open the second time.</summary>
    [Fact]
    public async Task Save_whats_open_here_takes_in_a_file_that_can_be_read_after_all()
    {
        using var shell = Shell();
        var fails = true;
        MergeThrough(open => fails ? new VaultMergeSave(VaultMergeSaveOutcome.Unreadable, "held") { FileDigest = SourceSnapshot.Digest(File_), CanBeSavedOver = true } : open.MergeAnotherSave());
        SaveElsewhere();
        await Until(shell, () => shell.OffersSaveOverFile);
        fails = false;

        shell.SaveOverFileCommand.Press();

        Assert.NotNull(Session.Unlocked!.Find("env/app/THEIRS"));
        Assert.Equal("keypaste can read the file now, so it didn’t save over it.", shell.Notice);
        using var file = ClaimedVault.Open(File_, TempVault.Password);
        Assert.NotNull(file.Find("env/app/THEIRS"));
    }

    /// <summary>A sync program holding the file as it is read says nothing of what it holds, which here is a newer keypaste's save. It is read again by itself, and not at every poll.</summary>
    [Fact]
    public async Task A_file_that_could_not_be_read_is_waited_for_and_never_offered()
    {
        using var shell = Shell();
        var tries = 0;
        MergeThrough(open => ++tries == 1 ? new VaultMergeSave(VaultMergeSaveOutcome.Unreadable, "held") : open.MergeAnotherSave());
        var theirs = SaveNewer();
        await Until(shell, () => tries > 0);

        await TickAsync(shell, 20);
        Assert.Equal(1, tries);
        Assert.Equal("keypaste couldn’t read what another program saved. It tries again by itself.", shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);
        Assert.True(shell.OffersReload);
        shell.SaveOverFileCommand.Press();
        Assert.Equal(theirs, File.ReadAllBytes(File_));

        await TickAsync(shell, 20);
        Assert.Equal(2, tries);
        Assert.Equal(_said, shell.VaultChanged);
    }

    /// <summary>A file held when a merge is asked for has nothing to merge, so nothing agents wait for is withdrawn.</summary>
    [Fact]
    public async Task A_file_held_when_it_would_be_merged_is_not_merged_until_it_is_let_go()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("This account reads a file whatever its permissions.");
            return;
        }

        using var shell = Shell();
        var tries = 0;
        MergeThrough(open =>
        {
            tries++;
            return open.MergeAnotherSave();
        });
        SaveElsewhere();
        var mode = File.GetUnixFileMode(File_);
        File.SetUnixFileMode(File_, UnixFileMode.None);

        Session.Merge();
        Assert.Equal(0, tries);

        File.SetUnixFileMode(File_, mode);
        await TickAsync(shell, 10);
        Assert.Equal(1, tries);
        Assert.NotNull(Session.Unlocked!.Find("env/app/THEIRS"));
    }

    /// <summary>The refusals that say nothing against the file stand until it changes: one merge, and no offer to save over it. Reload is offered, and named, only where it can help.</summary>
    [Theory]
    [InlineData("too much memory", _memory)]
    [InlineData("an unknown cipher", _unknown)]
    [InlineData("a wrong hash inside", _unknown)]
    [InlineData(null, "Couldn’t merge: the file kept changing while keypaste merged it; keypaste tries again when it changes.")]
    public async Task A_refusal_that_says_nothing_against_the_file_stands_and_offers_no_overwrite(string? kind, string said)
    {
        using var shell = Shell();
        var tries = 0;
        MergeThrough(open =>
        {
            tries++;
            return kind is not null ? open.MergeAnotherSave() : new VaultMergeSave(VaultMergeSaveOutcome.ChangedAgain, "changing");
        });
        SaveElsewhere();

        if (kind is not null)
        {
            UnopenedFiles.Make(File_, TempVault.Password, kind);
        }

        var theirs = File.ReadAllBytes(File_);
        await TickAsync(shell, 90);

        Assert.Equal(1, tries);
        Assert.Equal(said, shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);
        Assert.Equal(kind is null, shell.OffersReload);

        var write = Session.Write(Add, added => added);
        Assert.Equal(kind is null ? "Something else changed this vault since you opened it. Reload to see it, then add this again." : $"Not saved. {said}", write.Problem("add this again"));
        Assert.Equal(kind is null, SessionHost.Saved(write).Reason.Contains("reload", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(theirs, File.ReadAllBytes(File_));
    }

    /// <summary>The way out the notice names: with the file moved away, what is open goes back to its place and the moved file is as it was.</summary>
    [Theory]
    [InlineData("too much memory")]
    [InlineData("an unknown cipher")]
    public async Task Moving_a_file_keypaste_cant_open_away_lets_what_is_open_be_saved_in_its_place(string kind)
    {
        using var shell = Shell();
        UnopenedFiles.Make(File_, TempVault.Password, kind);
        var theirs = File.ReadAllBytes(File_);
        await Until(shell, () => shell.HasVaultChanged);
        Assert.Contains("If you move the file away, you can save what’s open here back to its place.", shell.VaultChanged, StringComparison.Ordinal);
        var away = Path.Combine(_fixture.Home, "away.kdbx");
        File.Move(File_, away);

        await Until(shell, () => shell.OffersSaveOverFile);
        shell.SaveOverFileCommand.Press();

        Assert.False(shell.HasVaultChanged);
        using var file = ClaimedVault.Open(File_, TempVault.Password);
        Assert.NotNull(file.Find("example"));
        Assert.Equal(theirs, File.ReadAllBytes(away));
        Assert.Equal(WriteOutcome.Saved, Session.Write(Add, added => added).Outcome);
    }

    /// <summary>A notice that stands while a form holds an edit says a lock loses it, whatever the notice is for.</summary>
    [Theory]
    [InlineData("too much memory")]
    [InlineData("an unknown cipher")]
    [InlineData("a damaged mark")]
    [InlineData("cut in a block")]
    [InlineData("gone")]
    public async Task Every_notice_says_an_unsaved_edit_goes_with_a_lock(string kind)
    {
        using var shell = Shell();
        NewItemForm.Open(Assert.IsType<EntriesViewModel>(shell.Content), "HALF_TYPED");

        if (kind == "gone")
        {
            File.Delete(File_);
        }
        else if (kind == "a damaged mark")
        {
            UpgradeFixture.WriteFormat(File_, "abc", TempVault.Password);
        }
        else
        {
            UnopenedFiles.Make(File_, TempVault.Password, kind);
        }

        await Until(shell, () => shell.HasVaultChanged);

        Assert.Contains(_lost, shell.VaultChanged, StringComparison.Ordinal);
    }

    /// <summary>A file seen to change and then held for good is said to be unread, and is merged once it is let go.</summary>
    [Fact]
    public async Task A_file_held_for_good_is_said_to_be_unread()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("This account reads a file whatever its permissions.");
            return;
        }

        using var shell = Shell();
        var tries = 0;
        var mode = File.GetUnixFileMode(File_);
        MergeThrough(open =>
        {
            if (++tries > 1)
            {
                return open.MergeAnotherSave();
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(File_, UnixFileMode.None);
            }

            return new VaultMergeSave(VaultMergeSaveOutcome.Unreadable, "held");
        });
        SaveElsewhere();

        await TickAsync(shell, 50);

        Assert.Equal(1, tries);
        Assert.Equal("keypaste couldn’t read what another program saved. It tries again by itself.", shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);

        File.SetUnixFileMode(File_, mode);
        await TickAsync(shell, 10);

        Assert.Equal(2, tries);
        Assert.False(shell.HasVaultChanged);
        Assert.NotNull(Session.Unlocked!.Find("env/app/THEIRS"));
    }

    /// <summary>A file still being written looks cut short or holds zeros, so it is offered only once the same bytes have stood for half a minute, after one merge.</summary>
    [Theory]
    [InlineData("cut")]
    [InlineData("zeros")]
    public async Task A_file_that_may_still_be_written_is_offered_only_once_it_settles(string kind)
    {
        using var shell = Shell();
        var tries = 0;
        MergeThrough(open =>
        {
            tries++;
            return open.MergeAnotherSave();
        });
        var whole = File.ReadAllBytes(File_);
        Write(whole.Length / 2);

        await TickAsync(shell, 25);
        Assert.Equal((1, _settling, false), (tries, shell.VaultChanged, shell.OffersSaveOverFile));
        _ = Session.Write(Add, added => added);

        // More of it arrives, and the wait begins again.
        Write(whole.Length / 2 + 200);
        await TickAsync(shell, 25);
        Assert.Equal((3, _settling, false), (tries, shell.VaultChanged, shell.OffersSaveOverFile));

        // A change refused meanwhile doesn't begin it again.
        _ = Session.Write(Add, added => added);
        await TickAsync(shell, 15);
        Assert.Equal(4, tries);
        Assert.True(shell.OffersSaveOverFile);

        void Write(int length) => File.WriteAllBytes(File_, kind == "zeros" ? new byte[length] : whole[..length]);
    }

    /// <summary>A file that changed once more since its merge was refused has no notice, so no words name its Reload.</summary>
    [Fact]
    public async Task Reload_is_not_named_while_the_window_does_not_offer_it()
    {
        using var shell = Shell();
        SaveElsewhere();
        MergeThrough(_ =>
        {
            var merged = new VaultMergeSave(VaultMergeSaveOutcome.ChangedAgain, "changing") { FileDigest = SourceSnapshot.Digest(File_) };
            UpgradeFixture.WriteFormat(File_, "1", TempVault.Password);
            return merged;
        });

        var write = Session.Write(Add, added => added);

        Assert.Equal("Another program saved this vault, and keypaste hasn't taken that in yet. It tries again by itself. Then add this again.", write.Problem("add this again"));
        Assert.Equal("another program changed the vault, and the app hasn't taken that in yet; try again in a moment", SessionHost.Saved(Session.Write(Add, added => added)).Reason);

        List<string> said = [];
        var picker = new FakeVaultFilePicker { ExportPath = Path.Combine(_fixture.Home, "copy.kdbx") };
        using var settings = new SettingsViewModel(Session, _fixture.Home, new DesktopPreferences(_fixture.Home), picker) { Toast = (words, _) => said.Add(words) };
        await settings.ExportAsync();

        Assert.Equal(["Another program saved this vault, and keypaste hasn't taken that in yet. It tries again by itself. Then export again."], said);
        Assert.False(File.Exists(picker.ExportPath));
    }

    [Theory]
    [InlineData(VaultMergeSaveOutcome.FormatTooNew, "keypaste looked at the file again and left it alone.")]
    [InlineData(VaultMergeSaveOutcome.Unreadable, "keypaste couldn’t read the file just now, so it left it alone. Try again in a moment.")]
    [InlineData(VaultMergeSaveOutcome.ChangedAgain, "The file changed after keypaste offered to save over it, so keypaste left it alone.")]
    [InlineData(VaultMergeSaveOutcome.Locked, "The vault is locked.")]
    public async Task A_second_look_that_finds_more_leaves_the_file_and_says_what_it_found(VaultMergeSaveOutcome found, string said)
    {
        using var shell = Shell();
        var whole = File.ReadAllBytes(File_);
        var half = whole[..(whole.Length / 2)];
        File.WriteAllBytes(File_, half);
        await Until(shell, () => shell.OffersSaveOverFile);
        MergeThrough(_ => new VaultMergeSave(found, "found"));

        shell.SaveOverFileCommand.Press();

        Assert.Equal(said, shell.Notice);
        Assert.Equal(half, File.ReadAllBytes(File_));
    }

    [Fact]
    public async Task A_file_held_at_the_press_is_not_said_to_have_changed_however_often_it_is_pressed()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("This account reads a file whatever its permissions.");
            return;
        }

        using var shell = Shell();
        var half = File.ReadAllBytes(File_)[..^40];
        File.WriteAllBytes(File_, half);
        await Until(shell, () => shell.OffersSaveOverFile);
        var mode = File.GetUnixFileMode(File_);

        for (var press = 0; press < 2; press++)
        {
            await Until(shell, () => shell.OffersSaveOverFile);
            File.SetUnixFileMode(File_, UnixFileMode.None);
            shell.SaveOverFileCommand.Press();
            File.SetUnixFileMode(File_, mode);
        }

        Assert.Equal("keypaste couldn’t read the file just now, so it left it alone. Try again in a moment.", shell.Notice);
        Assert.Equal(half, File.ReadAllBytes(File_));
    }

    /// <summary>A mark no keypaste writes is damage and not a newer keypaste's, so what is open can go over that very file, which is kept.</summary>
    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    public async Task A_damaged_format_mark_says_so_and_leaves_a_way_to_save(string mark)
    {
        using var shell = Shell();
        SaveElsewhere();
        UpgradeFixture.WriteFormat(File_, mark, TempVault.Password);
        var theirs = File.ReadAllBytes(File_);

        await Until(shell, () => shell.HasVaultChanged);

        Assert.Equal(_damaged, shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);
        Assert.False(shell.OffersReload);

        await Until(shell, () => shell.OffersSaveOverFile);

        Assert.Equal(_damaged + _keeps, shell.VaultChanged);
        Assert.False(shell.OffersReload);
        Assert.Equal($"Not saved. {_damaged}{_keeps}", Session.Write(Add, added => added).Problem("add this again"));
        Assert.Equal(theirs, File.ReadAllBytes(File_));

        shell.SaveOverFileCommand.Press();

        Assert.False(shell.HasVaultChanged);
        ClaimedVault.Open(File_, TempVault.Password).Dispose();
        Assert.Contains(VaultBackups.List(File_), copy => File.ReadAllBytes(copy.Path).AsSpan().SequenceEqual(theirs));
    }

    /// <summary>A later keypaste could write more than a whole number, which is no damage.</summary>
    [Theory]
    [InlineData("2.1")]
    [InlineData("99999999999")]
    public async Task A_mark_that_starts_as_a_number_is_a_newer_keypastes(string mark)
    {
        using var shell = Shell();
        UpgradeFixture.WriteFormat(File_, mark, TempVault.Password);

        await Until(shell, () => shell.HasVaultChanged);

        Assert.Equal(_said, shell.VaultChanged);
        Assert.False(shell.OffersSaveOverFile);
    }

    [Theory]
    [InlineData("2", "The file now holds another vault, saved by a newer keypaste. What’s open here stays open. Update keypaste to open that one.")]
    [InlineData("abc", "The file now holds another vault, with a damaged format mark. What’s open here stays open.")]
    public void A_reload_of_another_vault_says_it_is_another(string mark, string said)
    {
        var path = Path.Combine(_fixture.Home, "another.kdbx");

        using (var another = ClaimedVault.Create(path, TempVault.Password))
        {
            another.Save();
        }

        UpgradeFixture.WriteFormat(path, mark, TempVault.Password);
        File.Copy(path, File_, overwrite: true);

        Assert.Equal((ReloadOutcome.Failed, said), (Session.Reload() is var result ? result.Outcome : default, result.Reason));
    }

    [Fact]
    public async Task Save_whats_open_here_still_replaces_the_unreadable_file_it_was_offered_for_and_keeps_it()
    {
        using var shell = Shell();
        var half = File.ReadAllBytes(File_)[..^40];
        File.WriteAllBytes(File_, half);
        await Until(shell, () => shell.OffersSaveOverFile);

        shell.SaveOverFileCommand.Press();

        Assert.False(shell.HasVaultChanged);
        ClaimedVault.Open(File_, TempVault.Password).Dispose();
        Assert.Contains(VaultBackups.List(File_), copy => File.ReadAllBytes(copy.Path).AsSpan().SequenceEqual(half));
    }

    /// <summary>A save that is refused is taken back out of the vault, so what is left unsaved is what a form still holds.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_notice_says_an_unsaved_edit_goes_with_a_lock_only_while_there_is_one(bool newer)
    {
        using var shell = Shell();
        var said = newer ? _said : "keypaste couldn’t take in what another program saved. The file wasn’t changed, and what’s open here stays open.";

        if (newer)
        {
            SaveNewer();
        }
        else
        {
            SaveOld();
        }

        await Until(shell, () => shell.HasVaultChanged);
        Assert.Equal(said, shell.VaultChanged);

        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.Single(row => row.Title == "example");
        entries.Detail!.BeginAddFieldCommand.Press();
        entries.Detail.EditedFields[^1].Name = "HALF_TYPED";
        Tick(5);
        Assert.Equal(said + _lost, shell.VaultChanged);

        entries.Detail.CancelCommand.Press();
        Tick(5);
        Assert.Equal(said, shell.VaultChanged);
    }

    /// <summary>A reload is offered here, so an edit the vault itself holds is said to go with it too.</summary>
    [Fact]
    public async Task An_edit_in_the_vault_is_said_to_go_with_a_reload_and_a_lock_after_an_unexpected_error()
    {
        using var shell = Shell();
        SaveOld();
        await Until(shell, () => shell.HasVaultChanged);

        Add(Session.Unlocked!);
        Tick(5);

        Assert.True(shell.OffersReload);
        Assert.EndsWith(_lost + " Your change to env/app/MINE was not saved, and reloading discards it.", shell.VaultChanged, StringComparison.Ordinal);
    }

    /// <summary>A generated value is no draft to ask about, and a lock loses it all the same.</summary>
    [Theory]
    [InlineData("new item")]
    [InlineData("edit")]
    public async Task A_form_holding_only_a_generated_value_counts_as_an_unsaved_edit(string form)
    {
        using var shell = Shell();
        SaveNewer();
        await Until(shell, () => shell.HasVaultChanged);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        if (form == "edit")
        {
            entries.Selected = entries.Rows.Single(row => row.Title == "example");
            entries.Detail!.BeginAddFieldCommand.Press();
            entries.Detail.EditedFields[^1].Value.Generate(SecretRecipe.Default);
        }
        else
        {
            NewItemForm.Open(entries).Password.Generate(SecretRecipe.Default);
        }

        Assert.Null(entries.UnsavedDraft);
        Tick(5);

        Assert.Equal(_said + _lost, shell.VaultChanged);
    }

    /// <summary>A form left while it saved, whose save this file refused, waits off the screen while a question covers the window.</summary>
    [Fact]
    public async Task A_form_whose_save_failed_after_it_was_left_counts_as_an_unsaved_edit()
    {
        using var shell = Shell();
        SaveNewer();
        await Until(shell, () => shell.HasVaultChanged);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        NewItemForm.Open(entries, "gitlab");
        using var held = new ManualResetEventSlim();
        var before = Session.WritingAsync(() => held.Wait(_wait, Token));
        var saving = entries.ConfirmAddCommand.ExecuteAsync(null);
        shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.True(shell.AsksBeforeDroppingForm(() => { }, saving: true));

        held.Set();
        await before.WaitAsync(_wait, Token);
        await saving.WaitAsync(_wait, Token);
        Tick(5);

        Assert.Equal(_said + _lost, shell.VaultChanged);
    }

    private void MergeThrough(Func<Vault, VaultMergeSave> merge) => Session.MergeThrough(Session.CurrentUnlock!.Value.Lifetime, (open, swap) =>
    {
        var merged = merge(open);
        Assert.True(merged.Copy is null || swap(merged.Copy));
        return merged;
    });

    private static bool Add(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
        return true;
    }

    private ShellViewModel Shell() => new(Session, _fixture.Home, _authority, clock: _time);

    private byte[] SaveNewer()
    {
        SaveElsewhere();
        UpgradeFixture.WriteFormat(File_, "2", TempVault.Password);
        return File.ReadAllBytes(File_);
    }

    /// <summary>Another program saves an item an earlier keypaste wrote, which opening the file converts.</summary>
    private void SaveOld()
    {
        ForeignEdit.InFile(File_, TempVault.Password, database =>
        {
            _touch.Mark(database);
            database.RootGroup.CustomData.Remove(Core.Upgrades.VaultFormat.Key);
            var old = new PwEntry(true, true) { Tags = ["env:shop"] };
            old.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
            old.Strings.Set("FOO", new ProtectedString(true, "secret-theirs"));
            database.RootGroup.FindCreateGroup("env", true).FindCreateGroup("shop", true).AddEntry(old, true);
        });
    }

    private void SaveElsewhere()
    {
        using var other = ClaimedVault.Open(File_, TempVault.Password);
        other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "THEIRS", Password = "secret-theirs" });
        other.Save();
    }

    private void Tick(int seconds)
    {
        for (var tick = 0; tick < seconds; tick++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
        }
    }

    private async Task TickAsync(ShellViewModel shell, int seconds)
    {
        for (var tick = 0; tick < seconds; tick++)
        {
            Tick(1);
            await shell.Merging.WaitAsync(_wait, Token);
        }
    }

    private async Task Until(ShellViewModel shell, Func<bool> done)
    {
        for (var tick = 0; tick < 60 && !done(); tick++)
        {
            Tick(1);
            await shell.Merging.WaitAsync(_wait, Token);
        }

        Assert.True(done());
    }
}
