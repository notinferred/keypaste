using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

// Folders linked with or without a file, one that moved, and the file an import read.
public sealed partial class KeptEnvFilesTests
{
    [Fact]
    public void A_folder_is_linked_without_a_file_and_unlinked_again()
    {
        Assert.True(_files.Link(_folder.Path_, "app", "prod").Done);

        var linked = Assert.Single(_files.Folders);
        Assert.Equal(("app", "prod", true, null), (linked.Project, linked.Stage, linked.IsThere, linked.File));
        Assert.False(File.Exists(EnvPath));

        var after = Files();
        Assert.Empty(after.Refresh());
        Assert.Single(after.Folders);

        Assert.True(_files.Unlink(_folder.Path_).Done);
        Assert.Empty(_files.Folders);
    }

    [Fact]
    public void Linking_an_environment_the_project_lacks_or_a_folder_another_project_has_is_refused()
    {
        Save("dev", "other", ("MINE", "made-up-1"));

        Assert.False(_files.Link(_folder.Path_, "app", "nowhere").Done);
        Assert.True(_files.Link(_folder.Path_, "app", "dev").Done);
        Assert.Equal("this folder is already linked to app", _files.Link(_folder.Path_, "other", "dev").Reason);
        Assert.Equal("this folder is already linked to app", _files.Preview(_folder.Path_, ".env", "other", "dev").Refusal);

        Delete(_vault, stage: null);
        _vault.Save();
        Assert.True(_files.Link(_folder.Path_, "other", "dev").Done);
        Assert.Equal("other", Assert.Single(_files.Folders).Project);
    }

    [Fact]
    public void Keeping_a_file_and_stopping_leave_the_folder_linked_where_it_was_in_the_list()
    {
        using var second = new GitFolder();
        Assert.True(_files.Link(_folder.Path_, "app", "prod").Done);
        Assert.True(_files.Link(second.Path_, "app", "dev").Done);
        string[] order = [.. _files.Folders.Select(folder => folder.Path)];

        TurnOn();
        Assert.Equal(order, _files.Folders.Select(folder => folder.Path));
        Assert.Equal("dev", _files.Folders[0].File?.Stage);

        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);
        Assert.Equal(order, _files.Folders.Select(folder => folder.Path));
        Assert.Null(_files.Folders[0].File);
        Assert.Equal("dev", _files.Folders[0].Stage);
    }

    [Fact]
    public void Unlinking_a_folder_stops_its_file_and_leaves_it()
    {
        TurnOn();
        var before = File.ReadAllText(EnvPath);

        Assert.True(_files.Unlink(_folder.Path_).Done);

        Save("dev", ("PORT", "9090"));
        Assert.Empty(_files.Refresh());
        Assert.Empty(_files.Folders);
        Assert.Equal(before, File.ReadAllText(EnvPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_folder_that_moved_is_followed_with_a_change_made_by_hand_still_one(bool edited)
    {
        TurnOn();
        var place = Directory.CreateTempSubdirectory("keypaste-moved-env-").FullName;
        var moved = Path.Combine(place, "app");

        try
        {
            Assert.Equal("the folder is still where it was", _files.Move(_folder.Path_, place).Reason);

            Directory.CreateDirectory(moved);
            File.Move(EnvPath, Path.Combine(moved, ".env"));
            Directory.Move(_folder.Path_, Path.Combine(place, "was"));

            if (edited)
            {
                File.AppendAllText(Path.Combine(moved, ".env"), "MINE=made-up\n");
            }

            Save("dev", ("PORT", "9090"));
            Assert.Equal(KeptEnvDiskProblem.FolderGone, Assert.Single(_files.Refresh()).Problem);
            Assert.False(Assert.Single(_files.Folders).IsThere);

            var done = _files.Move(_folder.Path_, moved);

            Assert.True(done.Done, done.Reason);
            Assert.Equal(edited ? KeptEnvStatus.ChangedByHand : KeptEnvStatus.UpToDate, Assert.Single(_files.Folders).File?.Status);
            Assert.Equal(!edited, File.ReadAllText(Path.Combine(moved, ".env")).Contains("PORT=9090", StringComparison.Ordinal));

            if (edited)
            {
                Assert.Equal(["MINE"], _files.Difference(moved, ".env")!.Rows.Select(row => row.Name));
            }
        }
        finally
        {
            Directory.Move(Path.Combine(place, "was"), _folder.Path_);
            Directory.Delete(place, recursive: true);
        }
    }

    [Fact]
    public void The_file_an_import_read_goes_only_while_it_is_that_file_and_the_environment_has_all_of_it()
    {
        var read = Written($"API_KEY={_devKey}\nPORT=8080\nNEW=made-up\n");
        Assert.Contains("NEW in the file isn't in app/dev", _files.RemoveImported(_folder.Path_, "app", "dev", read).Reason, StringComparison.Ordinal);
        Assert.True(File.Exists(EnvPath));

        Save("dev", ("NEW", "made-up"));
        File.AppendAllText(EnvPath, "SINCE=made-up\n");
        Assert.Equal(KeptEnvFiles.ChangedSinceRead, _files.RemoveImported(_folder.Path_, "app", "dev", read).Reason);
        Assert.True(File.Exists(EnvPath));

        Written($"API_KEY={_devKey}\nPORT=8080\nNEW=made-up\n");
        Assert.True(_files.RemoveImported(_folder.Path_, "app", "dev", read).Done);
        Assert.False(File.Exists(EnvPath));
        Assert.Null(Assert.Single(_files.Folders).File);
    }

    /// <summary>The disk is asked nothing until the vault has agreed, whether its file is marked read-only or the save fails some other way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_stays_as_it_is_when_the_vault_refuses_to_stop_keeping_it(bool marked)
    {
        TurnOn();
        var before = File.ReadAllBytes(EnvPath);

        var off = Refused(marked, () => _files.TurnOff(_folder.Path_, ".env", removeFile: true));

        Assert.False(off.Done);
        Assert.Equal(before, File.ReadAllBytes(EnvPath));
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.DoesNotContain(_log, line => line.Args.Field == "remove");

        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        Assert.False(File.Exists(EnvPath));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void The_file_an_import_read_stays_as_it_is_when_the_vault_refuses(bool marked, bool kept)
    {
        if (kept)
        {
            TurnOn();
        }

        var read = Written($"API_KEY={_devKey}\nPORT=8080\n");

        var removed = Refused(marked, () => _files.RemoveImported(_folder.Path_, "app", "dev", read));

        Assert.False(removed.Done);
        Assert.Equal($"API_KEY={_devKey}\nPORT=8080\n", File.ReadAllText(EnvPath));
        Assert.Equal(kept ? 1 : 0, _files.Folders.Count);
        Assert.True(_files.RemoveImported(_folder.Path_, "app", "dev", read).Done);
        Assert.False(File.Exists(EnvPath));
    }

    [Fact]
    public void A_file_that_could_not_be_removed_is_kept_as_before()
    {
        TurnOn();
        _whileRemoving = () => File.AppendAllText(EnvPath, "MINE=made-up\n");

        Assert.False(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);

        Assert.Contains("MINE=made-up", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.Equal(KeptEnvStatus.ChangedByHand, Assert.Single(_files.Refresh()).Status);
    }

    [Fact]
    public void A_folder_whose_imported_file_could_not_be_removed_is_not_linked_by_it()
    {
        var read = Written($"API_KEY={_devKey}\nPORT=8080\n");
        _whileRemoving = () => File.AppendAllText(EnvPath, "MINE=made-up\n");

        Assert.False(_files.RemoveImported(_folder.Path_, "app", "dev", read).Done);

        Assert.True(File.Exists(EnvPath));
        _files.Refresh();
        Assert.Empty(_files.Folders);
    }

    [Fact]
    public void A_vault_that_cannot_be_written_says_why_before_anything_is_changed()
    {
        Assert.Null(_files.Unsaveable);

        using (ReadOnlyMark.Put(ReadOnlyMark.File, _vault.Path))
        {
            Assert.Equal(ReadOnlyMark.Why(ReadOnlyMark.File), _files.Unsaveable);
        }

        Assert.Null(_files.Unsaveable);
    }

    [Fact]
    public void A_file_that_could_not_be_deleted_is_back_in_its_place_and_kept()
    {
        TurnOn();
        var before = File.ReadAllBytes(EnvPath);
        _delete = _ => throw new IOException("in use");

        var stopped = _files.TurnOff(_folder.Path_, ".env", removeFile: true);

        Assert.Equal((false, "it could not be removed", true, false), (stopped.Done, stopped.Reason, stopped.IsStillThere, stopped.StoppedUpdating));
        Assert.Equal(before, File.ReadAllBytes(EnvPath));
        Assert.Empty(Asides());
        Save("dev", ("PORT", "9090"));
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Contains("PORT=9090", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    /// <summary>What an import read goes the same way, and a file that was kept is known as before it, somebody's late save beside it included.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_imported_file_that_could_not_be_deleted_is_back_and_its_record_is_as_it_was(bool kept)
    {
        var theirs = string.Empty;

        if (kept)
        {
            TurnOn();
            theirs = PathIdentity.Canonical(Leftover("8899aabbccddeeff", ("next", "A=mine\n")));
            Assert.Equal([theirs], Assert.Single(_files.Refresh()).EditedCopies);
        }
        else
        {
            Written($"API_KEY={_devKey}\nPORT=8080\n");
        }

        var before = File.ReadAllBytes(EnvPath);
        _delete = _ => throw new IOException("in use");

        var removed = _files.RemoveImported(_folder.Path_, "app", "dev", SHA256.HashData(before));

        Assert.Equal((false, "it could not be removed", true, false), (removed.Done, removed.Reason, removed.IsStillThere, removed.StoppedUpdating));
        Assert.Equal(before, File.ReadAllBytes(EnvPath));

        if (!kept)
        {
            Assert.Empty(_files.Folders);
            Assert.Empty(Asides());
            return;
        }

        Save("dev", ("PORT", "9090"));
        var state = Assert.Single(_files.Refresh());
        Assert.Equal(KeptEnvStatus.UpToDate, state.Status);
        Assert.Equal([theirs], state.EditedCopies);
        Assert.Contains("PORT=9090", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_the_vault_could_not_go_on_keeping_is_said_to_be_updated_no_more(bool imported)
    {
        TurnOn();
        var before = File.ReadAllBytes(EnvPath);
        _delete = _ =>
        {
            _saves = false;
            throw new IOException("in use");
        };

        var done = imported ? _files.RemoveImported(_folder.Path_, "app", "dev", SHA256.HashData(before)) : _files.TurnOff(_folder.Path_, ".env", removeFile: true);

        Assert.Equal((false, true, true), (done.Done, done.IsStillThere, done.StoppedUpdating));
        Assert.Equal(before, File.ReadAllBytes(EnvPath));
        Assert.Equal(KeptEnvStatus.NotKept, Assert.Single(_files.Folders).File?.Status);
        Assert.DoesNotContain(_log, line => line.Args.Field == "off" && line.Decision == AuditDecision.Denied);
        _saves = true;
        Assert.Equal(KeptEnvStatus.NotKept, Assert.Single(_files.Refresh()).Status);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void A_file_set_aside_as_keypaste_closed_is_back_at_the_next_start(bool imported, bool kept)
    {
        var before = CloseHalfway(imported, kept);

        _files = Files();
        _files.Refresh();

        Assert.Equal(before, File.ReadAllBytes(EnvPath));
        Assert.Empty(Asides());
        var folder = Assert.Single(_files.Folders);
        Assert.True(folder.IsBack);
        Assert.Equal(kept ? KeptEnvStatus.NotKept : null, folder.File?.Status);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_file_made_since_keypaste_closed_stays_and_the_one_set_aside_is_named(bool imported, bool kept)
    {
        var before = CloseHalfway(imported, kept);
        File.WriteAllText(EnvPath, "MINE=made-up\n");

        _files = Files();
        _files.Refresh();

        Assert.Equal("MINE=made-up\n", File.ReadAllText(EnvPath));
        var aside = Assert.Single(Asides());
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(aside, "before")));
        var folder = Assert.Single(_files.Folders);
        Assert.False(folder.IsBack);
        Assert.Equal([aside], folder.File?.EditedCopies ?? folder.Copies);
    }

    /// <summary>A program that holds the set-aside file on Windows lets it neither go nor come back; a folder in the file's place does the same anywhere.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void A_file_that_can_neither_go_nor_come_back_is_named_and_is_back_once_it_can(bool held, bool imported, bool kept)
    {
        Assert.SkipUnless(!held || OperatingSystem.IsWindows(), "an open file can be deleted here");

        if (kept)
        {
            TurnOn();
        }
        else
        {
            Written($"API_KEY={_devKey}\nPORT=8080\n");
        }

        var before = File.ReadAllBytes(EnvPath);
        FileStream? hold = null;
        _delete = path =>
        {
            if (!held)
            {
                Directory.CreateDirectory(EnvPath);
                throw new IOException("in use");
            }

            hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            File.Delete(path);
        };

        KeptEnvResult done;

        try
        {
            done = imported ? _files.RemoveImported(_folder.Path_, "app", "dev", SHA256.HashData(before)) : _files.TurnOff(_folder.Path_, ".env", removeFile: true);
            Assert.False(File.Exists(EnvPath));
        }
        finally
        {
            hold?.Dispose();
        }

        Assert.Equal((false, false, false), (done.Done, done.IsStillThere, done.StoppedUpdating));
        Assert.Equal($"'{Path.Combine(Assert.Single(Asides()), "before")}' could not be removed", done.Reason);
        Assert.Equal(PathIdentity.Canonical(_folder.Path_), Assert.Single(_files.Folders).Path);

        if (!held)
        {
            Directory.Delete(EnvPath);
        }

        SomeSecondsLater();
        _files.Refresh();

        Assert.Equal(before, File.ReadAllBytes(EnvPath));
        Assert.Empty(Asides());
        var folder = Assert.Single(_files.Folders);
        Assert.Equal(kept ? KeptEnvStatus.UpToDate : null, folder.File?.Status);
        Assert.Equal(!kept, folder.IsBack);
    }

    [Fact]
    public void The_only_copy_stays_when_it_cannot_go_back()
    {
        var before = CloseHalfway(imported: false, kept: true);
        Directory.CreateDirectory(EnvPath);
        _files = Files();
        _files.Refresh();

        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);

        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Assert.Single(Asides()), "before")));
    }

    [Fact]
    public void A_file_reached_through_a_link_goes_back_where_it_was()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows lets few accounts make a link");
        var real = Path.Combine(_folder.Path_, "real.env");
        File.WriteAllText(real, $"API_KEY={_devKey}\nPORT=8080\n");
        File.CreateSymbolicLink(EnvPath, real);
        TurnOn();
        var before = File.ReadAllBytes(real);
        _delete = _ => throw new OperationCanceledException();
        Assert.Throws<OperationCanceledException>(() => _files.TurnOff(_folder.Path_, ".env", removeFile: true));
        Assert.False(File.Exists(real));

        _files = Files();
        _files.Refresh();

        Assert.Equal(before, File.ReadAllBytes(real));
        Assert.True(Assert.Single(_files.Folders).IsBack);
    }

    /// <summary>Leaves the disk and the vault as they are when keypaste closes between setting the file aside and deleting it.</summary>
    /// <returns>What the file held.</returns>
    private byte[] CloseHalfway(bool imported, bool kept)
    {
        if (kept)
        {
            TurnOn();
        }
        else
        {
            Written($"API_KEY={_devKey}\nPORT=8080\n");
        }

        var before = File.ReadAllBytes(EnvPath);
        _delete = _ => throw new OperationCanceledException();
        Assert.Throws<OperationCanceledException>(() => imported ? _files.RemoveImported(_folder.Path_, "app", "dev", SHA256.HashData(before)) : _files.TurnOff(_folder.Path_, ".env", removeFile: true));
        _delete = File.Delete;
        Assert.False(File.Exists(EnvPath));
        return before;
    }

    private string[] Asides() => Directory.GetDirectories(PathIdentity.Canonical(_folder.Path_), "*.keypaste-*");

    // The app's own save says a refusal as a result, where the vault throws it.
    private KeptEnvResult Refused(bool marked, Func<KeptEnvResult> act)
    {
        using var mark = marked ? ReadOnlyMark.Put(ReadOnlyMark.File, _vault.Path) : null;
        _saves = marked;
        var done = act();
        _saves = true;
        return done;
    }

    [Fact]
    public void A_file_with_a_line_that_was_not_taken_is_never_removed()
    {
        var read = Written("PORT=8080\nBROKEN=\"made-up\n");

        Assert.False(_files.RemoveImported(_folder.Path_, "app", "dev", read).Done);
        Assert.True(File.Exists(EnvPath));
    }

    [Fact]
    public void A_value_an_import_took_whole_is_written_whole()
    {
        var read = Written("PORT=8080 # and more\n");
        Save("dev", ("PORT", "8080 # and more"));
        Assert.Equal(["PORT"], Preview().NeedsImport);

        Assert.True(_files.TurnOn(Preview(), imported: SHA256.HashData("another"u8)) is { Done: false });
        var on = _files.TurnOn(Preview(), imported: read);

        Assert.True(on.Done, on.Reason);
        Assert.Equal(KeptEnvStatus.UpToDate, on.State!.Status);
        Assert.Equal("8080 # and more", Values()["PORT"]);
    }

    [Fact]
    public void Each_line_that_cannot_be_taken_says_so_before_anything_is_taken()
    {
        TurnOn();
        File.WriteAllText(EnvPath, File.ReadAllText(EnvPath).Replace("PORT=8080", "PORT=9090", StringComparison.Ordinal) + "LINKED={PASSWORD}\n");
        _files.Refresh();

        var shown = _files.Difference(_folder.Path_, ".env")!;

        Assert.Equal([("LINKED", true), ("PORT", false)], shown.Rows.OrderBy(row => row.Name, StringComparer.Ordinal).Select(row => (row.Name, row.Refusal.Length > 0)));
        Assert.Equal(shown.Rows.Single(row => row.Name == "LINKED").Refusal, shown.Refusal);
        Assert.False(_files.Take(shown).Done);

        File.WriteAllText(EnvPath, File.ReadAllText(EnvPath).Replace("LINKED={PASSWORD}\n", string.Empty, StringComparison.Ordinal));
        var corrected = _files.Difference(_folder.Path_, ".env")!;
        Assert.Empty(corrected.Refusal);
        Assert.True(_files.Take(corrected).Done);
    }

    [Fact]
    public void A_kept_file_names_the_values_that_use_another()
    {
        Save("dev", ("PORT", "8080"), ("ADDRESS", "http://localhost:${PORT}"));
        TurnOn();

        Assert.Equal(["ADDRESS"], Assert.Single(_files.States).UsingOthers);
    }

    private byte[] Written(string text)
    {
        File.WriteAllText(EnvPath, text);
        return SHA256.HashData(Encoding.UTF8.GetBytes(text));
    }
}
