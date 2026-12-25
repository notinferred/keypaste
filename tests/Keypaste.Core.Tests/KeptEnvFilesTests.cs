using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The project folders whose <c>.env</c> keypaste keeps up to date: written from the open vault alone, never over a change by hand, never
/// where Git would commit it untold, with nothing of a stage left after a switch and no trace of a value outside the folder.
/// </summary>
[Trait("Level", "Integration")]
public sealed class KeptEnvFilesTests : IDisposable
{
    private const string _devKey = "sk-made-up-dev-4Hq7";
    private const string _prodKey = "sk-made-up-prod-9Zt2";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-kept-env-").FullName;
    private readonly GitFolder _folder = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
    private readonly List<AuditRecord> _log = [];
    private readonly KeptEnvFiles _files;
    private Vault _vault;
    private bool _isLocked;
    private bool _logs = true;
    private bool _saves = true;

    // Runs once, just before a file is replaced, where another program could still save it.
    private Action? _meanwhile;

    public KeptEnvFilesTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword, _clock);
        Put("dev", ("API_KEY", _devKey), ("PORT", "8080"));
        Put("prod", ("API_KEY", _prodKey), ("SENTRY", "made-up-sentry-1"));
        _vault.Save();
        _files = Files();
    }

    private string EnvPath => _folder.File_(".env");

    private string MarksPath => KeypasteHome.EnvFilesPath(_directory, Identity);

    private VaultIdentity Identity => VaultIdentity.Of(_directory, _vault.Path);

    public void Dispose()
    {
        _vault.Dispose();
        _folder.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Turning_it_on_writes_the_stage_and_each_saved_change_follows()
    {
        TurnOn();
        Assert.Equal(new Dictionary<string, string> { ["API_KEY"] = _devKey, ["PORT"] = "8080" }, Values());

        Put("dev", ("API_KEY", "changed-1"));
        var unsaved = Assert.Single(_files.Refresh());
        Assert.Equal(KeptEnvStatus.Waiting, unsaved.Status);
        Assert.Equal(_devKey, Values()["API_KEY"]);

        _vault.Save();
        var state = Assert.Single(_files.Refresh());
        Assert.Equal((KeptEnvStatus.UpToDate, 2), (state.Status, state.Count));
        Assert.Equal("changed-1", Values()["API_KEY"]);
    }

    [Fact]
    public void Nothing_is_written_while_locked_and_the_next_unlock_brings_it_up_to_date()
    {
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _isLocked = true;

        _files.Refresh();
        Assert.Equal("8080", Values()["PORT"]);

        _isLocked = false;
        Files().Refresh();
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Fact]
    public void A_switch_leaves_nothing_of_the_last_stage_and_names_what_is_missing_and_back_restores_the_file()
    {
        File.WriteAllText(EnvPath, $"# old key {_devKey}\n# settings\nexport API_KEY=\"{_devKey}\" # dashboard\nPORT=8080\n");
        TurnOn();
        var before = File.ReadAllText(EnvPath);

        var switched = _files.Switch(_folder.Path_, ".env", "prod");

        Assert.True(switched.Done, switched.Reason);
        Assert.Equal(["PORT"], switched.State!.Missing);
        Assert.Equal(1, switched.State.CommentsRemoved);
        Assert.Equal(new Dictionary<string, string> { ["API_KEY"] = _prodKey, ["SENTRY"] = "made-up-sentry-1" }, Values());
        Assert.DoesNotContain(_devKey, File.ReadAllText(EnvPath), StringComparison.Ordinal);

        Assert.True(_files.Switch(_folder.Path_, ".env", "dev").Done);
        Assert.Equal(
            before.Replace($"# old key {_devKey}\n", string.Empty, StringComparison.Ordinal) + "# SENTRY has no value here (keypaste)\n",
            File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_name_without_a_value_is_missing_and_never_written_as_an_empty_one()
    {
        Save("dev", ("PORT", ""), ("TOKEN", ""));

        Assert.Equal(["PORT", "SENTRY", "TOKEN"], Preview().Missing);
        TurnOn();
        Assert.Equal($"{KeptEnvText.Header}API_KEY={_devKey}\n", File.ReadAllText(EnvPath));
        var state = Assert.Single(_files.States);
        Assert.Equal(["PORT", "SENTRY", "TOKEN"], state.Missing);
        Assert.Empty(state.LeftOut);

        Save("dev", ("PORT", "8080"));
        _files.Refresh();
        Assert.Equal("8080", Values()["PORT"]);

        Save("dev", ("PORT", ""));
        _files.Refresh();
        Assert.Equal($"{KeptEnvText.Header}API_KEY={_devKey}\n# PORT has no value here (keypaste)\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_persons_own_empty_line_stays_and_comes_back_after_a_switch()
    {
        Save("dev", ("PORT", ""));
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\nPORT=\n");
        TurnOn();
        Assert.Equal($"API_KEY={_devKey}\nPORT=\n", File.ReadAllText(EnvPath));

        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        Assert.DoesNotContain("PORT=", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.True(_files.Switch(_folder.Path_, ".env", "dev").Done);
        Assert.StartsWith($"API_KEY={_devKey}\nPORT=\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_private_key_on_the_persons_own_line_stays_until_the_stage_changes()
    {
        Special("SIGNING", FieldType.PrivateKey, "made-up-private-1");
        _vault.Save();
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\nPORT=8080\nSIGNING=made-up-private-1\n");
        TurnOn();
        Assert.Equal("made-up-private-1", Values()["SIGNING"]);

        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        Assert.DoesNotContain("made-up-private-1", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        Assert.True(_files.Switch(_folder.Path_, ".env", "dev").Done);
        Assert.DoesNotContain("made-up-private-1", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_by_hand_is_shown_and_never_written_over()
    {
        TurnOn();
        File.WriteAllText(EnvPath, "API_KEY=mine\nNEW=1\n");
        Save("dev", ("API_KEY", "changed-1"));

        Assert.Equal(KeptEnvStatus.ChangedByHand, Assert.Single(_files.Refresh()).Status);
        Assert.Equal("API_KEY=mine\nNEW=1\n", File.ReadAllText(EnvPath));
        Assert.False(_files.Switch(_folder.Path_, ".env", "prod").Done);
        Assert.False(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        Assert.True(File.Exists(EnvPath));

        var rows = _files.Difference(_folder.Path_, ".env")!.Rows;
        Assert.Equal(
            [("API_KEY", KeptEnvChange.Changed, true), ("NEW", KeptEnvChange.Added, false), ("PORT", KeptEnvChange.Removed, false)],
            rows.Select(row => (row.Name, row.Change, row.ChangedInVaultToo)));
        Assert.Equal(("mine", "changed-1"), (rows[0].InFile, rows[0].InVault));
    }

    [Fact]
    public void Only_the_order_and_the_comments_changed_by_hand_are_kept()
    {
        TurnOn();
        var mine = $"# mine\nPORT='8080'\nAPI_KEY={_devKey}\n";
        File.WriteAllText(EnvPath, mine);

        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Equal(mine, File.ReadAllText(EnvPath));

        Save("dev", ("API_KEY", "changed-1"));
        _files.Refresh();
        Assert.Equal("# mine\nPORT='8080'\nAPI_KEY=changed-1\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void Taking_the_changes_saves_them_and_a_line_removed_leaves_the_stage()
    {
        TurnOn();
        File.WriteAllText(EnvPath, "API_KEY=mine\nNEW=1\n");

        var taken = _files.Take(_files.Difference(_folder.Path_, ".env")!);

        Assert.True(taken.Done, taken.Reason);
        Assert.Equal(KeptEnvStatus.UpToDate, taken.State!.Status);
        Assert.Equal([("API_KEY", "mine"), ("NEW", "1")], EnvResolution.Resolve(_vault, "app", "dev", _clock).Variables.Select(each => (each.Key, each.Value)));
        Assert.Equal(["API_KEY", "NEW"], Values().Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Putting_keypastes_back_keeps_the_persons_comments()
    {
        TurnOn();
        File.WriteAllText(EnvPath, "# mine\nAPI_KEY=mine\nNEW=1\n");

        var put = _files.PutBack(_files.Difference(_folder.Path_, ".env")!);

        Assert.True(put.Done, put.Reason);
        Assert.Equal($"# mine\nAPI_KEY={_devKey}\nPORT=8080\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void An_edit_after_the_difference_was_shown_is_asked_about_again()
    {
        TurnOn();
        File.WriteAllText(EnvPath, "API_KEY=mine\n");
        var shown = _files.Difference(_folder.Path_, ".env")!;
        File.WriteAllText(EnvPath, "API_KEY=mine-again\n");

        Assert.False(_files.Take(shown).Done);
        Assert.False(_files.PutBack(shown).Done);
        Assert.Equal("API_KEY=mine-again\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_save_at_the_very_moment_of_the_write_is_kept()
    {
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _meanwhile = () => File.WriteAllText(EnvPath, "API_KEY=mine\n");

        Assert.Equal(KeptEnvStatus.ChangedByHand, Assert.Single(_files.Refresh()).Status);
        Assert.Equal("API_KEY=mine\n", File.ReadAllText(EnvPath));
        Assert.Equal([EnvPath], Directory.GetFiles(_folder.Path_));
    }

    [Fact]
    public void A_file_made_at_the_very_moment_of_the_first_write_is_kept()
    {
        _meanwhile = () => File.WriteAllText(EnvPath, "API_KEY=mine\n");

        // The line that it was turned on comes first, so the file is there before the write.
        TurnOn(expected: KeptEnvStatus.ChangedByHand);
        Assert.Equal("API_KEY=mine\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_file_that_cannot_be_read_waits_for_the_person()
    {
        TurnOn();
        File.WriteAllText(EnvPath, "API_KEY='open\n");
        Save("dev", ("PORT", "9090"));

        Assert.Equal(KeptEnvStatus.Unreadable, Assert.Single(_files.Refresh()).Status);
        var shown = _files.Difference(_folder.Path_, ".env")!;
        Assert.NotEmpty(shown.Why);
        Assert.True(_files.PutBack(shown).Done);
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Fact]
    public void A_removed_file_stays_removed_until_asked_and_its_marks_go()
    {
        TurnOn();
        Assert.Contains("\"values\":{\"API_KEY\"", File.ReadAllText(MarksPath), StringComparison.Ordinal);
        File.Delete(EnvPath);
        Save("dev", ("PORT", "9090"));

        Assert.Equal(KeptEnvStatus.Removed, Assert.Single(_files.Refresh()).Status);
        Assert.False(File.Exists(EnvPath));
        Assert.DoesNotContain("API_KEY", File.ReadAllText(MarksPath), StringComparison.Ordinal);

        Assert.True(_files.PutBack(_files.Difference(_folder.Path_, ".env")!).Done);
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Fact]
    public void A_folder_that_is_gone_is_named_and_written_once_it_is_back()
    {
        TurnOn();
        var away = _folder.Path_ + "-away";
        Directory.Move(_folder.Path_, away);
        Save("dev", ("PORT", "9090"));

        try
        {
            var gone = Assert.Single(_files.Refresh());
            Assert.Equal((KeptEnvStatus.CannotWrite, KeptEnvDiskProblem.FolderGone), (gone.Status, gone.Problem));
            Assert.False(Directory.Exists(_folder.Path_));
        }
        finally
        {
            Directory.Move(away, _folder.Path_);
        }

        Assert.True(_files.LooksChanged());
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Fact]
    public void A_read_only_file_stays_as_it_is()
    {
        TurnOn();
        File.SetAttributes(EnvPath, FileAttributes.ReadOnly);
        Save("dev", ("PORT", "9090"));

        Assert.Equal(KeptEnvDiskProblem.ReadOnly, Assert.Single(_files.Refresh()).Problem);
        Assert.Equal("8080", Values()["PORT"]);
        Assert.Equal([EnvPath], Directory.GetFiles(_folder.Path_));

        File.SetAttributes(EnvPath, FileAttributes.Normal);
        _files.Refresh();
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    public void A_folder_nobody_may_write_in_leaves_the_file_whole()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a folder's own rights are Unix ones");
        Assert.SkipWhen(Environment.UserName == "root", "nothing is refused to root");
        TurnOn();
        Save("dev", ("PORT", "9090"));
        var mode = File.GetUnixFileMode(_folder.Path_);
        File.SetUnixFileMode(_folder.Path_, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            Assert.Equal(KeptEnvDiskProblem.Denied, Assert.Single(_files.Refresh()).Problem);
            Assert.Equal("8080", Values()["PORT"]);
        }
        finally
        {
            File.SetUnixFileMode(_folder.Path_, mode);
        }
    }

    [Fact]
    public void Only_the_person_can_read_it_even_where_the_file_was_open_to_others()
    {
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(EnvPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        TurnOn();

        if (OperatingSystem.IsWindows())
        {
            AssertOwnerOnly(EnvPath);
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(EnvPath));
        }
    }

    [Fact]
    public void A_link_that_stays_in_the_folder_is_followed_and_one_that_leaves_it_is_not()
    {
        var outside = Path.Combine(_directory, "outside.env");
        File.WriteAllText(outside, $"API_KEY={_devKey}\n");
        File.WriteAllText(_folder.File_("real.env"), $"API_KEY={_devKey}\n");
        Link(".env", "real.env");
        Link(".env.local", outside);

        TurnOn();
        Assert.Equal("8080", Values()["PORT"]);
        Assert.Equal("real.env", new FileInfo(EnvPath).LinkTarget);

        Assert.NotEmpty(_files.Preview(_folder.Path_, ".env.local", "app", "dev").Refusal);
        Assert.Equal($"API_KEY={_devKey}\n", File.ReadAllText(outside));
    }

    [Fact]
    public void What_is_kept_to_compare_holds_no_value_and_no_plain_hash_of_one()
    {
        TurnOn();

        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".kdbx", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(_devKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain("8080", text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(SHA256.HashData("8080"u8)), text, StringComparison.Ordinal);
        }

        var key = KeptEnvChoices.Key(_vault, AgentRulesFile.For(_directory, Identity).HomeId()!)!;
        Assert.NotEqual(
            KeptEnvMarks.OfValue(key, "/a", ".env", "s", "A", "8080"),
            KeptEnvMarks.OfValue(key, "/a", ".env", "s", "B", "8080"));
    }

    [Fact]
    public void Lost_marks_lose_no_edit()
    {
        TurnOn();
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\nPORT=1\n");
        File.Delete(MarksPath);

        Assert.Equal(KeptEnvStatus.ChangedByHand, Assert.Single(_files.Refresh()).Status);
        Assert.Equal("1", Values()["PORT"]);
    }

    [Fact]
    public void Git_is_told_of_first_and_nothing_is_written_once_it_would_commit_the_file()
    {
        _folder.Init();
        Assert.Equal(KeptEnvGit.NotIgnored, Preview().Git);
        Assert.Equal(GitIgnoreOutcome.Added, _files.IgnoreInGit(_folder.Path_, ".env", out var error));
        Assert.Empty(error);
        var shown = Preview();
        Assert.Equal((KeptEnvGit.Ignored, (bool?)false), (shown.Git, shown.InGitHistory));

        // The rule goes between the page and the press.
        File.Delete(_folder.File_(".gitignore"));
        Assert.False(_files.TurnOn(shown).Done);
        Assert.False(File.Exists(EnvPath));

        _files.IgnoreInGit(_folder.Path_, ".env", out _);
        Assert.True(_files.TurnOn(shown).Done);
        File.Delete(_folder.File_(".gitignore"));
        Save("dev", ("PORT", "9090"));

        var state = Assert.Single(_files.Refresh());
        Assert.Equal((KeptEnvStatus.GitWouldCommit, KeptEnvGit.NotIgnored), (state.Status, state.Git));
        Assert.Equal("8080", Values()["PORT"]);

        Assert.Equal(KeptEnvStatus.UpToDate, _files.AcceptGit(_folder.Path_, ".env", state.Git).State!.Status);
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Fact]
    public void A_file_git_tracks_or_has_in_its_history_is_said()
    {
        _folder.Init();
        File.WriteAllText(EnvPath, "PORT=8080\n");
        Assert.True(_folder.Git("add", "-f", ".env").Succeeded);
        Assert.Equal(KeptEnvGit.Tracked, Preview().Git);

        Assert.True(_folder.Git("-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", "commit", "-qm", "x").Succeeded);
        Assert.True(_folder.Git("rm", "-q", "--cached", ".env").Succeeded);
        _files.IgnoreInGit(_folder.Path_, ".env", out _);
        var shown = Preview();
        Assert.Equal((KeptEnvGit.Ignored, (bool?)true), (shown.Git, shown.InGitHistory));
    }

    [Fact]
    public void A_second_project_is_refused_with_the_first_named_and_so_is_another_vault()
    {
        TurnOn();
        Put("dev", "other", ("A", "1"));
        _vault.Save();

        var second = _files.Preview(_folder.Path_, ".env.local", "other", "dev");
        Assert.Equal("app", second.HeldBy);
        Assert.False(_files.TurnOn(second with { Refusal = string.Empty }).Done);

        using var elsewhere = ClaimedVault.Create(Path.Combine(_directory, "other.kdbx"), EnvStoreTests.MasterPassword);
        Put(elsewhere, "dev", "app", ("A", "1"));
        elsewhere.Save();
        Assert.Contains("another vault", Files(elsewhere).Preview(_folder.Path_, ".env", "app", "dev").Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folders_own_file_with_other_values_goes_through_the_import_check()
    {
        File.WriteAllText(EnvPath, "API_KEY=mine\nPORT=8080\nNEW=1\n");

        var shown = Preview();
        Assert.Equal(["API_KEY", "NEW"], shown.NeedsImport);
        Assert.False(_files.TurnOn(shown).Done);
        Assert.Equal("API_KEY=mine\nPORT=8080\nNEW=1\n", File.ReadAllText(EnvPath));
        Assert.Empty(_files.Refresh());
    }

    [Fact]
    public void Turning_it_off_removes_the_file_or_leaves_it_and_forgets_both_ways()
    {
        TurnOn();
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);
        Assert.Equal(_devKey, Values()["API_KEY"]);
        Assert.False(File.Exists(MarksPath));
        Save("dev", ("PORT", "9090"));
        Assert.Empty(_files.Refresh());
        Assert.Equal("8080", Values()["PORT"]);

        File.Delete(EnvPath);
        TurnOn();
        Assert.Single(_files.Of("app"));
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        Assert.Empty(Directory.GetFiles(_folder.Path_));
        Assert.False(File.Exists(MarksPath));
        Assert.Empty(_files.Of("app"));
    }

    [Fact]
    public void A_project_gone_from_the_vault_leaves_the_file_until_the_person_picks()
    {
        TurnOn();
        var before = File.ReadAllText(EnvPath);
        var store = new EnvStore(_vault);
        store.Remove("app", "dev", "API_KEY");
        store.Remove("app", "dev", "PORT");
        store.Remove("app", "prod", "API_KEY");
        store.Remove("app", "prod", "SENTRY");

        foreach (var entry in _vault.ReadEntries().Where(entry => entry.GroupPath.Contains("app", StringComparison.Ordinal)).ToList())
        {
            _vault.RemoveEntry(EntryName.Of(entry));
        }

        _vault.Save();

        Assert.Equal(KeptEnvStatus.StageGone, Assert.Single(_files.Refresh()).Status);
        Assert.Equal(before, File.ReadAllText(EnvPath));
        var off = _files.TurnOff(_folder.Path_, ".env", removeFile: true);
        Assert.True(off.Done, off.Reason);
        Assert.False(File.Exists(EnvPath));
    }

    [Theory]
    [InlineData("prod")]
    [InlineData(null)]
    public void A_project_or_stage_deleted_on_another_computer_stops_the_file_for_good_and_leaves_it(string? stage)
    {
        TurnOn();
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        var before = File.ReadAllText(EnvPath);
        Elsewhere(vault => Delete(vault, stage));

        var gone = Assert.Single(_files.Refresh());
        Assert.Equal((KeptEnvStatus.StageGone, (string?)null), (gone.Status, gone.Stage));
        Assert.Equal(before, File.ReadAllText(EnvPath));

        foreach (var recycled in _vault.ReadRecycled())
        {
            _vault.RestoreRecycled(recycled.Id);
        }

        Save("prod", ("PORT", "9090"));
        Assert.Contains(_vault.ReadEnvSnapshot().Entries, entry => entry.IsTaggedInto("app", "prod"));
        Assert.Equal(KeptEnvStatus.StageGone, Assert.Single(_files.Refresh()).Status);
        Assert.Equal(before, File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_new_project_under_a_deleted_ones_name_writes_nothing_into_its_folder()
    {
        TurnOn();
        var before = File.ReadAllText(EnvPath);
        Delete(_vault, stage: null);
        _vault.Save();
        _clock.Advance(TimeSpan.FromHours(1));
        Save("dev", ("API_KEY", "another-made-up-1"));
        ProjectRecords.Ensure(_vault, "app");
        _vault.Save();

        Assert.Equal(KeptEnvStatus.StageGone, Assert.Single(_files.Refresh()).Status);
        Assert.Equal(before, File.ReadAllText(EnvPath));
        Assert.Equal("this folder already holds a project that is no longer in the vault", Preview().Refusal);
    }

    [Fact]
    public void Two_projects_of_one_name_made_apart_never_mix_in_a_folder()
    {
        var theirs = Copy();
        Save("dev", "twin", ("MINE", "made-up-mine-1"));
        ProjectRecords.Ensure(_vault, "twin");
        _vault.Save();
        Assert.True(_files.TurnOn(_files.Preview(_folder.Path_, ".env", "twin", "dev")).Done);

        using (var vault = ClaimedVault.Open(theirs, EnvStoreTests.MasterPassword, _clock))
        {
            Put(vault, "dev", "twin", ("THEIRS", "made-up-theirs-1"));
            ProjectRecords.Ensure(vault, "twin");
            vault.Save();
        }

        Merge(theirs);

        var state = Assert.Single(_files.Refresh());
        Assert.Equal(KeptEnvStatus.UpToDate, state.Status);
        Assert.Equal(new Dictionary<string, string> { ["MINE"] = "made-up-mine-1" }, Values());
        Assert.Equal(["THEIRS"], state.LeftOut.Select(each => each.Name));
    }

    [Fact]
    public void A_renamed_project_keeps_its_file()
    {
        TurnOn();
        Assert.True(ProjectRename.Preview(_vault, "app", "renamed").TryApply(_vault, out var problem), problem);
        _vault.Save();

        var state = Assert.Single(_files.Refresh());
        Assert.Equal(("renamed", "dev", KeptEnvStatus.UpToDate), (state.Project, state.Stage, state.Status));
    }

    [Fact]
    public void Each_write_is_a_line_naming_the_folder_and_the_names_and_never_a_value()
    {
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _files.Refresh();
        _files.TurnOff(_folder.Path_, ".env", removeFile: true);

        Assert.Equal(["on", "write", "write", "remove", "off"], _log.Select(line => line.Args.Field));
        Assert.Equal([AuditActor.Person, AuditActor.Person, AuditActor.Keypaste, AuditActor.Person, AuditActor.Person], _log.Select(line => line.Client.Actor));
        Assert.Contains(EnvPath.Replace(Path.DirectorySeparatorChar, '/'), _log[2].Reason, StringComparison.Ordinal);
        Assert.EndsWith("for app/dev: PORT", _log[2].Reason, StringComparison.Ordinal);
        Assert.All(_log, line => Assert.DoesNotContain(_devKey, line.Reason, StringComparison.Ordinal));
        Assert.All(_log, line => Assert.DoesNotContain("9090", line.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_is_written_that_the_log_cannot_say()
    {
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _logs = false;

        Assert.Equal(KeptEnvDiskProblem.NotLogged, Assert.Single(_files.Refresh()).Problem);
        Assert.Equal("8080", Values()["PORT"]);
        Assert.False(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        Assert.True(File.Exists(EnvPath));
    }

    [Fact]
    public void What_could_not_be_saved_is_said_after_the_line_that_told_it()
    {
        _saves = false;

        Assert.False(_files.TurnOn(Preview()).Done);
        Assert.Equal([("on", AuditDecision.Granted), ("on", AuditDecision.Denied)], _log.Select(line => (line.Args.Field!, line.Decision)));
        Assert.False(File.Exists(EnvPath));
    }

    [Fact]
    public void A_reference_is_written_as_the_value_it_follows_and_what_no_file_can_hold_is_named()
    {
        var login = new EntryName("Logins", "Mail");
        _vault.AddEntry(new VaultEntry { GroupPath = login.GroupPath, Title = login.Title, Password = "mail-made-up-1" });
        Special("MAIL", FieldType.Reference, FieldReferences.To(login with { Uuid = _vault.EntryUuid(login) }, "password"));
        Special("CODE", FieldType.OneTimeCode, "JBSWY3DPEHPK3PXP");
        Special("SIGNING", FieldType.PrivateKey, "made-up-private-1");
        Special("PRICE", FieldType.Secret, "cost$five");
        _vault.Save();

        var shown = Preview();
        Assert.Equal(["API_KEY", "MAIL", "PORT"], shown.Names.Order(StringComparer.Ordinal));
        Assert.Equal(["CODE", "PRICE", "SIGNING"], shown.LeftOut.Select(each => each.Name));
        Assert.Equal(KeptEnvFormProblem.Dollar, shown.LeftOut[1].Form);

        TurnOn();
        Assert.Equal("mail-made-up-1", Values()["MAIL"]);
        Assert.DoesNotContain("made-up-private-1", File.ReadAllText(EnvPath), StringComparison.Ordinal);

        _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal);
        Assert.Contains("PRICE='cost$five'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Expanding);
        Assert.Contains("PRICE='cost\\$five'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Any);
        Assert.DoesNotContain("five", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_no_form_suits_stays_on_a_line_the_person_writes()
    {
        Save("dev", ("PORT", "it's \"5\""));
        TurnOn();
        Assert.Equal(KeptEnvFormProblem.Quotes, Assert.Single(_files.States[0].LeftOut).Form);

        var own = File.ReadAllText(EnvPath) + "PORT=\"it's \\\"5\\\"\"\n";
        File.WriteAllText(EnvPath, own);

        var state = Assert.Single(_files.Refresh());
        Assert.Equal(KeptEnvStatus.UpToDate, state.Status);
        Assert.Empty(state.LeftOut);
        Assert.Equal("it's \"5\"", Values()["PORT"]);

        Save("dev", ("API_KEY", "changed-1"));
        _files.Refresh();
        Assert.EndsWith("PORT=\"it's \\\"5\\\"\"\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_a_shell_cannot_hold_stops_the_file_before_anything_is_written()
    {
        File.WriteAllText(EnvPath, "PORT=8080\nmy-key=1\n");

        Assert.Contains("line 2", Preview().Refusal, StringComparison.Ordinal);
        Assert.Equal("PORT=8080\nmy-key=1\n", File.ReadAllText(EnvPath));
    }

    [Theory]
    [InlineData("package.json", """{"dependencies":{"next":"^16.0.0"}}""", "Next.js", @"'\$2b\$10\$madeup'")]
    [InlineData("package.json", """{"devDependencies":{"vite":"~8.4.6"}}""", "Vite", @"'\$2b\$10\$madeup'")]
    [InlineData("package.json", """{"dependencies":{"dotenv":"^18.0.0"}}""", "dotenv", "'$2b$10$madeup'")]
    [InlineData("package.json", """{"scripts":{"start":"node --env-file=.env server.js"}}""", "node --env-file", "'$2b$10$madeup'")]
    [InlineData("requirements.txt", "flask==3.1\npython-dotenv==1.2.4\n", "python-dotenv", "'$2b$10$madeup'")]
    [InlineData("Gemfile", "source 'https://rubygems.org'\ngem 'dotenv-rails'\n", "Ruby's dotenv", "'$2b$10$madeup'")]
    [InlineData("go.mod", "module x\nrequire github.com/joho/godotenv v1.5.1\n", "godotenv", "'$2b$10$madeup'")]
    [InlineData("compose.yaml", "services: {}\n", "Docker Compose", "'$2b$10$madeup'")]
    public void A_value_with_a_dollar_is_written_for_the_one_reader_the_folder_shows(string file, string text, string reader, string written)
    {
        File.WriteAllText(_folder.File_(file), text);
        Save("dev", ("PORT", "$2b$10$madeup"));

        var shown = Preview();
        Assert.Equal(["PORT"], shown.Guess!.Names);
        Assert.Equal([reader], shown.Guess.Readers);
        TurnOn();

        Assert.Contains($"PORT={written}\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        var state = Assert.Single(_files.Refresh());
        Assert.Equal(KeptEnvStatus.UpToDate, state.Status);
        Assert.Equal(["PORT"], state.Guess!.Names);
        Assert.Equal([reader], state.Guess.Readers);
        Assert.Empty(state.LeftOut);
    }

    [Theory]
    [InlineData("package.json", """{"dependencies":{"dotenv":"^18.0.0","vite":"^8.0.0"}}""")]
    [InlineData("package.json", """{"dependencies":{"vite":"^3.0.0"}}""")]
    [InlineData("package.json", """{"dependencies":{"vite":">=8"}}""")]
    [InlineData("package.json", """{"dependencies":{"vite":"^8.0.0","prisma":"^7.0.0"}}""")]
    [InlineData("package.json", """{"dependencies":{"dotenv":"^18.0.0"},"scripts":{"up":"docker run --env-file .env x"}}""")]
    [InlineData("package.json", "{ not json")]
    [InlineData("requirements.txt", "python-dotenv\ndjango-environ\n")]
    [InlineData("requirements.txt", "python-dotenv\nuvicorn[standard]\n")]
    [InlineData("Gemfile", "gem 'dotenv'\ngem 'foreman'\n")]
    [InlineData("README.md", "python-dotenv")]
    public void Readers_that_disagree_or_are_not_known_leave_the_value_out_and_named(string file, string text)
    {
        File.WriteAllText(_folder.File_(file), text);
        Save("dev", ("PORT", "$2b$10$madeup"));

        TurnOn();

        var state = Assert.Single(_files.States);
        Assert.Null(state.Guess);
        Assert.Equal("PORT", Assert.Single(state.LeftOut).Name);
        Assert.DoesNotContain("madeup", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("composer.json", "{}")]
    [InlineData("Makefile", "include .env\n")]
    [InlineData("compose.yaml", "services: {}\n")]
    public void A_reader_that_comes_later_and_would_read_the_value_wrong_takes_it_out(string file, string text)
    {
        File.WriteAllText(_folder.File_("package.json"), """{"devDependencies":{"vite":"^8.0.0"}}""");
        Save("dev", ("PORT", "$2b$10$madeup"));
        TurnOn();
        Assert.Contains("madeup", File.ReadAllText(EnvPath), StringComparison.Ordinal);

        File.WriteAllText(_folder.File_(file), text);
        var state = Assert.Single(_files.Refresh());

        Assert.Equal("PORT", Assert.Single(state.LeftOut).Name);
        Assert.DoesNotContain("madeup", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Python_with_Compose_takes_a_dollar_name_and_not_one_in_braces()
    {
        File.WriteAllText(_folder.File_("compose.yaml"), "services: {}\n");
        File.WriteAllText(_folder.File_("requirements.txt"), "python-dotenv==1.2.4\n");
        Save("dev", ("PORT", "a$b"), ("OTHER", "a${b}"));

        TurnOn();

        var state = Assert.Single(_files.States);
        Assert.Equal(["PORT"], state.Guess!.Names);
        Assert.Equal(["OTHER"], state.LeftOut.Select(each => each.Name));
        Assert.Contains("PORT='a$b'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void The_installed_version_counts_before_the_one_asked_for()
    {
        File.WriteAllText(_folder.File_("package.json"), """{"devDependencies":{"vite":"^8.0.0"}}""");
        Directory.CreateDirectory(_folder.File_("node_modules/vite"));
        File.WriteAllText(_folder.File_("node_modules/vite/package.json"), """{"version":"3.2.11"}""");
        Save("dev", ("PORT", "a$b"));

        Assert.Null(Preview().Guess);
    }

    [Fact]
    public void What_the_person_says_comes_before_what_the_folder_shows()
    {
        File.WriteAllText(_folder.File_("package.json"), """{"devDependencies":{"vite":"^8.0.0"}}""");
        Save("dev", ("PORT", "a$b"));
        TurnOn();

        Assert.Null(_files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal).State!.Guess);
        Assert.Contains("PORT='a$b'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(KeptEnvReader.Expanding, "a$b", "PORT='c\\$d'", "c$d")]
    [InlineData(KeptEnvReader.Python, @"a\\b", @"PORT='c\\d'", @"c\d")]
    public void An_edit_beside_a_value_written_for_one_reader_touches_only_itself(KeptEnvReader reader, string value, string typed, string meant)
    {
        Save("dev", ("PORT", value));
        TurnOn();
        _files.SetReader(_folder.Path_, ".env", reader);
        var written = File.ReadAllText(EnvPath);

        File.WriteAllText(EnvPath, written.Replace(_devKey, "mine", StringComparison.Ordinal));
        _files.Refresh();
        Assert.Equal(["API_KEY"], _files.Difference(_folder.Path_, ".env")!.Rows.Select(row => row.Name));

        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\n{typed}\n");
        _files.Refresh();
        Assert.Equal(meant, Assert.Single(_files.Difference(_folder.Path_, ".env")!.Rows).InFile);
    }

    [Fact]
    public void A_change_by_hand_to_a_reference_is_made_where_it_leads()
    {
        var login = new EntryName("Logins", "Mail");
        _vault.AddEntry(new VaultEntry { GroupPath = login.GroupPath, Title = login.Title, Password = "mail-made-up-1" });
        Special("MAIL", FieldType.Reference, FieldReferences.To(login with { Uuid = _vault.EntryUuid(login) }, "password"));
        _vault.Save();
        TurnOn();
        File.WriteAllText(EnvPath, File.ReadAllText(EnvPath).Replace("mail-made-up-1", "mine", StringComparison.Ordinal));

        var shown = _files.Difference(_folder.Path_, ".env")!;
        Assert.Contains("Mail", Assert.Single(shown.Rows).Follows, StringComparison.Ordinal);
        Assert.False(_files.Take(shown).Done);
        Assert.Equal("mail-made-up-1", _vault.Find(login)!.Password);
    }

    [Fact]
    public void Copies_left_by_a_stopped_write_go_and_somebodys_edit_among_them_stays()
    {
        TurnOn();
        var written = File.ReadAllText(EnvPath);
        string[] left = [EnvPath + ".keypaste-0011223344556677.tmp", EnvPath + ".keypaste-0011223344556677.old", EnvPath + ".keypaste-8899aabbccddeeff.old"];
        File.WriteAllText(left[0], "A=1\n");
        File.WriteAllText(left[1], written);
        File.WriteAllText(left[2], "A=mine\n");
        Array.ForEach(left, file => File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1)));

        _files.Refresh();

        Assert.Equal([EnvPath, left[2]], Directory.GetFiles(_folder.Path_).Order(StringComparer.Ordinal));
    }

    private KeptEnvPreview Preview() => _files.Preview(_folder.Path_, ".env", "app", "dev");

    private void TurnOn(KeptEnvStatus expected = KeptEnvStatus.UpToDate)
    {
        var shown = Preview();
        var result = _files.TurnOn(shown);
        Assert.True(result.Done, result.Reason);
        Assert.Equal(expected, result.State!.Status);
    }

    private KeptEnvFiles Files(Vault? other = null)
    {
        return new KeptEnvFiles(
            _directory,
            VaultIdentity.Of(_directory, (other ?? _vault).Path),
            () => _isLocked ? null : other ?? _vault,
            edit =>
            {
                if (!_saves)
                {
                    return new AgentSave(AgentSaveOutcome.Failed, "the disk is full");
                }

                if (!edit(other ?? _vault))
                {
                    return AgentSave.Unchanged;
                }

                (other ?? _vault).Save();
                return AgentSave.Saved;
            },
            line =>
            {
                if (line.Args.Field == "write" && line.Decision == AuditDecision.Granted && _meanwhile is { } meanwhile)
                {
                    _meanwhile = null;
                    meanwhile();
                }

                _log.Add(line);
                return _logs;
            },
            GitFolder.Runner,
            _clock,
            AuditClient.Of(AuditActor.Person, "keypaste app", null, null));
    }

    private Dictionary<string, string> Values()
    {
        Assert.True(KeptEnvText.TryRead(File.ReadAllBytes(EnvPath), out var text, out var problem), problem);
        return new Dictionary<string, string>(text!.Values);
    }

    private void Save(string stage, params (string Key, string Value)[] values)
    {
        Put(stage, values);
        _vault.Save();
    }

    private void Save(string stage, string project, params (string Key, string Value)[] values)
    {
        Put(stage, project, values);
        _vault.Save();
    }

    private static void Delete(Vault vault, string? stage)
    {
        var problem = string.Empty;
        Assert.True(stage is null ? ProjectDeletion.Preview(vault, "app").TryApply(vault, out problem) : StageRemoval.Preview(vault, "app", stage).TryApply(vault, out problem), problem);
    }

    private string Copy()
    {
        var copy = Path.Combine(_directory, $"copy-{Guid.NewGuid():N}.kdbx");
        File.Copy(_vault.Path, copy);
        return copy;
    }

    /// <summary>Another computer's edit, which reaches this vault as its copy is merged.</summary>
    private void Elsewhere(Action<Vault> edit)
    {
        var copy = Copy();

        _clock.Advance(TimeSpan.FromHours(1));

        using (var vault = ClaimedVault.Open(copy, EnvStoreTests.MasterPassword, _clock))
        {
            edit(vault);
            vault.Save();
        }

        Merge(copy);
    }

    private void Merge(string copy)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        var merged = _vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);

        // The merge is in the file, which the app opens again.
        var path = _vault.Path;
        _vault.Dispose();
        _vault = ClaimedVault.Open(path, EnvStoreTests.MasterPassword, _clock);
    }

    private void Put(string stage, params (string Key, string Value)[] values) => Put(stage, "app", values);

    private void Put(string stage, string project, params (string Key, string Value)[] values) => Put(_vault, stage, project, values);

    private static void Put(Vault vault, string stage, string project, params (string Key, string Value)[] values)
    {
        var store = new EnvStore(vault);
        var plan = store.PlanEach(project, stage, [.. values.Select(each => KeyValuePair.Create(each.Key, each.Value))], types: null, out var refused);
        Assert.Empty(refused);
        Assert.True(store.TryApply(plan, out var rejection), rejection);
    }

    private void Special(string key, FieldType type, string value)
    {
        Assert.True(ProjectTag.TryFor("app", "dev", out var tag, out _));
        _vault.CreateVariableItem(new EntryName(EnvConvention.GroupPath("app"), key), tag, new FieldWrite(key, value, Protect: true, type));
    }

    private void Link(string name, string target)
    {
        try
        {
            File.CreateSymbolicLink(_folder.File_(name), target);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("this Windows account can't make a symbolic link");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AssertOwnerOnly(string path)
    {
        var security = new FileInfo(path).GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        Assert.True(security.AreAccessRulesProtected);
        Assert.All(
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(),
            rule => Assert.True(rule.IdentityReference.Equals(identity.User) || rule.IdentityReference.Equals(system), rule.IdentityReference.Value));
    }
}
