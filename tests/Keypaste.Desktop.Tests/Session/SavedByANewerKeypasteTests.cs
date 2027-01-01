using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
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
    private const string _lost = " Your unsaved edit is lost when the vault locks.";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly TempVault _fixture = new();
    private readonly ManualClock _time = new(AppClock.Start);
    private readonly FailingClock _clock;
    private readonly AppAuthority _authority;

    public SavedByANewerKeypasteTests()
    {
        _clock = new FailingClock(_time) { Within = ["ConvertShapes"] };
#pragma warning disable CA2000 // The authority owns the session it serves and disposes it.
        _authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(_fixture.Path_, TempVault.Password));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private AppVaultSession Session => _authority.Session;

    private string File_ => _fixture.Path_;

    public void Dispose()
    {
        _authority.Dispose();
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

    /// <summary>A sync program can hold a whole file for a moment, which reads as one nobody can read until it is read again.</summary>
    [Fact]
    public async Task Save_whats_open_here_takes_in_a_file_that_can_be_read_after_all()
    {
        using var shell = Shell();
        var held = true;
        Session.MergeThrough(Session.CurrentUnlock!.Value.Lifetime, (open, swap) =>
        {
            var merged = held ? new VaultMergeSave(VaultMergeSaveOutcome.Unreadable, "held") : open.MergeAnotherSave();
            Assert.True(merged.Copy is null || swap(merged.Copy));
            return merged;
        });
        SaveElsewhere();
        await Until(shell, () => shell.OffersSaveOverFile);
        held = false;

        shell.SaveOverFileCommand.Press();

        Assert.NotNull(Session.Unlocked!.Find("env/app/THEIRS"));
        Assert.Equal("keypaste can read the file now, so it didn’t save over it.", shell.Notice);
        using var file = ClaimedVault.Open(File_, TempVault.Password);
        Assert.NotNull(file.Find("env/app/THEIRS"));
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
            // An item an earlier keypaste wrote, which opening the file converts.
            ForeignEdit.InFile(File_, TempVault.Password, database =>
            {
                var old = new PwEntry(true, true) { Tags = ["env:shop"] };
                old.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
                old.Strings.Set("FOO", new ProtectedString(true, "secret-theirs"));
                database.RootGroup.FindCreateGroup("env", true).FindCreateGroup("shop", true).AddEntry(old, true);
            });
            _clock.Fails = true;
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

    private static bool Add(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "env/app", Title = "MINE", Password = "secret-mine" });
        return true;
    }

    private ShellViewModel Shell() => new(Session, _fixture.Home, _authority, clock: _clock);

    private byte[] SaveNewer()
    {
        SaveElsewhere();
        UpgradeFixture.WriteFormat(File_, "2", TempVault.Password);
        return File.ReadAllBytes(File_);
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

    private async Task Until(ShellViewModel shell, Func<bool> done)
    {
        for (var tick = 0; tick < 20 && !done(); tick++)
        {
            Tick(1);
            await shell.Merging.WaitAsync(_wait, Token);
        }

        Assert.True(done());
    }
}
