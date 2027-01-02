using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Keypaste.Core.SiteIcons;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The project folders whose <c>.env</c> keypaste keeps up to date: written from the open vault alone, never over a change by hand, never
/// where Git would commit it untold, with nothing of a stage left after a switch and no trace of a value outside the folder.
/// </summary>
[Trait("Level", "Integration")]
public sealed partial class KeptEnvFilesTests : IDisposable
{
    private const string _devKey = "sk-made-up-dev-4Hq7";
    private const string _prodKey = "sk-made-up-prod-9Zt2";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-kept-env-").FullName;
    private readonly GitFolder _folder = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
    private readonly List<AuditRecord> _log = [];
    private KeptEnvFiles _files;
    private Vault _vault;
    private bool _isLocked;
    private bool _logs = true;
    private bool _saves = true;

    // Runs once, just before a file is replaced, where another program could still save it.
    private Action? _meanwhile;

    // Runs once, just before a file is removed.
    private Action? _whileRemoving;

    // Deletes a file that was set aside to go.
    private Action<string> _delete = File.Delete;

    // Runs each time Git is asked, between the look at a file and its replacement.
    private Action? _whileGitLooks;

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

    /// <summary>The key of the saved website icons goes with whichever save comes first; when none can be made, that save and the file are as they would be.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_website_icons_key_waiting_changes_nothing_about_the_file_or_a_projects_save(bool canBeMade)
    {
        _vault.AddEntry(new VaultEntry { Title = "web", Password = "example-password", Url = "https://github.com" });
        _vault.Save();
        var icons = SavedSiteIcons.Open(_directory, Identity, _vault);

        if (!canBeMade)
        {
            icons.WriteKey = _ => throw new InvalidOperationException("injected");
        }

        icons.Keep(_vault, "github.com", new SavedSiteIcon(SiteIconSet.None, _clock.GetUtcNow()));
        TurnOn();
        Save("dev", ("API_KEY", "changed-1"));

        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Equal("changed-1", Values()["API_KEY"]);
        using var saved = Vault.OpenReadOnly(_vault.Path, EnvStoreTests.MasterPassword);
        Assert.Equal("changed-1", ProjectTable.ReadValue(saved, "app", "API_KEY", "dev"));
        Assert.Equal(canBeMade, SiteIconKey.Of(saved) is not null);
        Assert.Equal(canBeMade, icons.Write(_vault));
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
            before.Replace($"# old key {_devKey}\n", string.Empty, StringComparison.Ordinal).Replace($"\"{_devKey}\"", _devKey, StringComparison.Ordinal),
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
        Assert.Equal($"{KeptEnvText.Header}API_KEY={_devKey}\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_persons_own_empty_line_stays()
    {
        Save("dev", ("PORT", ""));
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\nPORT=\n");
        TurnOn();
        Save("dev", ("API_KEY", "changed-1"));
        _files.Refresh();

        Assert.Equal("API_KEY=changed-1\nPORT=\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_note_beside_a_variable_the_next_stage_lacks_goes_with_its_line()
    {
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\nPORT=8080 # ask Kim first\n");
        TurnOn();

        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);

        Assert.Equal($"API_KEY={_prodKey}\nSENTRY=made-up-sentry-1\n", File.ReadAllText(EnvPath));
    }

    [Fact]
    public void A_private_key_is_written_and_told_of_once()
    {
        const string key = "-----BEGIN PRIVATE KEY-----\nmade+up/1=\n-----END PRIVATE KEY-----\n";
        Special("SIGNING", FieldType.PrivateKey, key);
        var item = new EntryName(EnvConvention.GroupPath("app"), "SIGNING");
        Special("LINKED", FieldType.Reference, FieldReferences.To(item with { Uuid = _vault.EntryUuid(item) }, "SIGNING"));
        _vault.Save();

        Assert.Equal(["LINKED", "SIGNING"], Preview().PrivateKeys.Order(StringComparer.Ordinal));
        TurnOn();
        Assert.Equal((key, key), (Values()["SIGNING"], Values()["LINKED"]));
        Assert.Equal(["LINKED", "SIGNING"], _files.States[0].NewPrivateKeys.Order(StringComparer.Ordinal));

        // Nobody has shown it yet, so the next pass and the next unlock still say so.
        var state = Assert.Single(Files().Refresh());
        Assert.Equal(2, state.NewPrivateKeys.Count);

        _files.ToldOfPrivateKeys(state);
        Assert.Empty(_files.States[0].NewPrivateKeys);
        Save("dev", ("PORT", "9090"));
        Assert.Empty(Assert.Single(_files.Refresh()).NewPrivateKeys);
    }

    [Fact]
    public void An_expired_private_key_is_left_out_as_any_value_is()
    {
        Special("SIGNING", FieldType.PrivateKey, "made-up-private-1");
        _vault.SetExpiryUnchecked(new EntryName(EnvConvention.GroupPath("app"), "SIGNING"), _clock.GetUtcNow().AddDays(-1));
        _vault.Save();

        Assert.Contains("expired", Assert.Single(Preview().LeftOut).Reason, StringComparison.Ordinal);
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

    /// <summary>A setting another KeePass app would fill in from around its item is kept as written, from the vault to the file and from the file to the vault.</summary>
    [Fact]
    public void A_setting_with_a_percent_name_or_a_group_in_braces_goes_both_ways_as_written()
    {
        const string data = @"%USERPROFILE%\data", url = "https://git.example/{GROUP}/repo";
        Save("dev", ("DATA", data), ("TEAM_URL", url));
        TurnOn();
        Assert.Equal((data, url), (Values()["DATA"], Values()["TEAM_URL"]));

        File.WriteAllText(EnvPath, File.ReadAllText(EnvPath).Replace("data", "files", StringComparison.Ordinal).Replace("/repo", "/other", StringComparison.Ordinal));
        var edited = File.ReadAllText(EnvPath);
        var taken = _files.Take(_files.Difference(_folder.Path_, ".env")!);
        _files.Refresh();

        Assert.True(taken.Done, taken.Reason);
        Assert.Equal(edited, File.ReadAllText(EnvPath));
        var held = EnvResolution.Resolve(_vault, "app", "dev", _clock).Variables.ToDictionary(each => each.Key, each => each.Value);
        Assert.Equal((@"%USERPROFILE%\files", "https://git.example/{GROUP}/other"), (held["DATA"], held["TEAM_URL"]));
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
    public void A_save_in_place_that_ends_after_the_write_stays_beside_the_file_and_is_named()
    {
        TurnOn();
        FileStream? editor = null;
        _meanwhile = () => editor = new FileStream(EnvPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);

        using (editor)
        {
            editor!.SetLength(0);
            editor.Write(Encoding.UTF8.GetBytes($"API_KEY={_devKey}\nPORT=1\n"));
        }

        Assert.True(_files.LooksChanged());
        SomeSecondsLater();

        var state = Assert.Single(_files.Refresh());
        var copy = Assert.Single(state.EditedCopies);
        Assert.Equal(KeptEnvStatus.UpToDate, state.Status);
        Assert.Equal(_prodKey, Values()["API_KEY"]);
        Assert.Contains("PORT=1\n", File.ReadAllText(Path.Combine(copy, "replaced")), StringComparison.Ordinal);
        Assert.Contains(copy, KeptEnvFiles.Words(state.EditedCopies), StringComparison.Ordinal);
        Assert.False(_files.LooksChanged());

        Directory.Delete(copy, recursive: true);
        Assert.Empty(Assert.Single(_files.Refresh()).EditedCopies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_a_write_replaced_goes_at_the_next_look_and_when_the_file_is_turned_off(bool off)
    {
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _files.Refresh();
        Assert.Single(Directory.GetDirectories(_folder.Path_));

        if (off)
        {
            Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);
        }
        else
        {
            SomeSecondsLater();
            Assert.True(_files.LooksChanged());
            _files.Refresh();
            Assert.False(_files.LooksChanged());
        }

        Assert.Empty(Directory.GetDirectories(_folder.Path_));
        Assert.Equal("9090", Values()["PORT"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Turning_off_after_a_question_clears_keypastes_copies_and_names_one_with_an_edit(bool edited)
    {
        TurnOn();
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        var first = Assert.Single(Directory.GetDirectories(_folder.Path_));
        byte[] marks = [];
        _meanwhile = () => marks = File.ReadAllBytes(MarksPath);
        Assert.True(_files.Switch(_folder.Path_, ".env", "dev").Done);
        _meanwhile = null;
        File.WriteAllBytes(MarksPath, marks);
        Directory.Delete(Assert.Single(Directory.GetDirectories(_folder.Path_), aside => aside != first), recursive: true);
        File.AppendAllText(EnvPath, "MINE=1\n");

        if (edited)
        {
            File.AppendAllText(Path.Combine(first, "replaced"), "LATE=1\n");
        }

        Assert.Equal(KeptEnvStatus.NotConfirmed, Assert.Single(_files.Refresh()).Status);
        var off = _files.TurnOff(_folder.Path_, ".env", removeFile: false);

        Assert.True(off.Done, off.Reason);
        Assert.Equal(edited ? [Path.GetFileName(first)] : [], off.EditedCopies.Select(Path.GetFileName));
        Assert.Equal(edited, Directory.Exists(first));
        Assert.Contains("MINE=1\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_cannot_be_read_after_a_stop_changes_nothing_until_it_can()
    {
        TurnOn();
        byte[] marks = [];
        _meanwhile = () => marks = File.ReadAllBytes(MarksPath);
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        _meanwhile = null;
        File.WriteAllBytes(MarksPath, marks);
        File.AppendAllText(EnvPath, "MINE=1\n");
        SomeSecondsLater();

        using (Unreadable())
        {
            var state = Assert.Single(_files.Refresh());
            Assert.Equal((KeptEnvStatus.CannotWrite, null), (state.Status, state.FileStage));
            Assert.Equal(marks, File.ReadAllBytes(MarksPath));
            Assert.True(File.Exists(Path.Combine(Assert.Single(Directory.GetDirectories(_folder.Path_)), "replaced")));
        }

        _files.Refresh();
        var shown = _files.Difference(_folder.Path_, ".env")!;
        Assert.Equal(("prod", "MINE"), (shown.Stage, Assert.Single(shown.Rows).Name));

        IDisposable Unreadable()
        {
            if (OperatingSystem.IsWindows())
            {
                return new FileStream(EnvPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }

            var mode = File.GetUnixFileMode(EnvPath);
            File.SetUnixFileMode(EnvPath, UnixFileMode.None);
            return new Restored(() =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(EnvPath, mode);
                }
            });
        }
    }

    [Fact]
    public void A_file_another_account_owns_is_switched_and_known_for_what_it_holds()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "owners as Unix has them");
        TurnOn();
        Sudo("chown", "root", EnvPath);
        Sudo("chmod", "666", EnvPath);

        Assert.Equal(KeptEnvStatus.UpToDate, _files.Switch(_folder.Path_, ".env", "prod").State!.Status);
        Assert.Equal(_prodKey, Values()["API_KEY"]);
        SomeSecondsLater();
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Empty(Directory.GetDirectories(_folder.Path_));

        static void Sudo(params string[] arguments)
        {
            using var run = System.Diagnostics.Process.Start("sudo", ["-n", .. arguments]);
            run.WaitForExit();
            Assert.SkipWhen(run.ExitCode != 0, "this account can't give a file to another");
        }
    }

    [Fact]
    public void A_write_that_fails_once_the_file_is_replaced_is_known_for_what_it_wrote()
    {
        TurnOn();
        _meanwhile = () => Directory.CreateDirectory(Path.Combine(Assert.Single(Directory.GetDirectories(_folder.Path_)), "replaced"));

        Assert.Equal(KeptEnvStatus.CannotWrite, _files.Switch(_folder.Path_, ".env", "prod").State!.Status);
        Assert.Equal(_prodKey, Values()["API_KEY"]);
        _meanwhile = null;
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Equal(_prodKey, Values()["API_KEY"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_one_value_two_stages_differ_in_edited_after_a_stop_is_never_shown_as_the_others(bool copyIsThere)
    {
        Save("prod", ("PORT", "8080"));
        Save("dev", ("SENTRY", "made-up-sentry-1"));
        TurnOn();
        byte[] marks = [];
        _meanwhile = () => marks = File.ReadAllBytes(MarksPath);
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        File.WriteAllBytes(MarksPath, marks);
        File.WriteAllText(EnvPath, File.ReadAllText(EnvPath).Replace(_prodKey, "edited-1", StringComparison.Ordinal));

        if (!copyIsThere)
        {
            Directory.Delete(Assert.Single(Directory.GetDirectories(_folder.Path_)), recursive: true);
        }

        var state = Assert.Single(_files.Refresh());

        Assert.Equal(copyIsThere ? KeptEnvStatus.ChangedByHand : KeptEnvStatus.NotConfirmed, state.Status);
        Assert.Equal(copyIsThere ? "prod" : null, _files.Difference(_folder.Path_, ".env")?.Stage);
        Assert.Equal("edited-1", Values()["API_KEY"]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void A_stop_in_the_middle_of_a_switch_is_settled_at_the_next_look(bool written, bool edited)
    {
        TurnOn();
        var dev = File.ReadAllBytes(EnvPath);
        byte[] marks = [];
        _meanwhile = () => marks = File.ReadAllBytes(MarksPath);
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        File.WriteAllBytes(MarksPath, marks);

        if (!written)
        {
            var aside = Assert.Single(Directory.GetDirectories(_folder.Path_));
            File.Delete(Path.Combine(aside, "replaced"));
            File.Move(EnvPath, Path.Combine(aside, "next"));
            File.WriteAllBytes(EnvPath, dev);
        }

        if (edited)
        {
            File.AppendAllText(EnvPath, "MINE=1\n");
        }

        var state = Assert.Single(Files().Refresh());
        var shown = _files.Difference(_folder.Path_, ".env");

        Assert.Equal(edited ? KeptEnvStatus.ChangedByHand : KeptEnvStatus.UpToDate, state.Status);
        Assert.Equal(edited ? (written ? "prod: MINE" : "dev: MINE") : null, shown is null ? null : $"{shown.Stage}: {string.Join(",", shown.Rows.Select(row => row.Name))}");
        Assert.Equal(written || !edited ? _prodKey : _devKey, Values()["API_KEY"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_moved_vaults_file_can_be_turned_off_and_on_again(bool confirmed)
    {
        TurnOn();
        using var vault = ClaimedVault.Open(Copy(), EnvStoreTests.MasterPassword, _clock);
        var files = Files(vault);
        var asked = Assert.Single(files.Refresh());
        Assert.True(!confirmed || files.Confirm(asked).Done);
        Assert.True(files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);

        var written = File.ReadAllText(EnvPath);
        File.WriteAllText(EnvPath, written + "MINE=1\n");
        Assert.Equal(["MINE"], files.Preview(_folder.Path_, ".env", "app", "dev").NeedsImport);
        File.WriteAllText(EnvPath, written);
        Assert.Equal(KeptEnvStatus.UpToDate, files.TurnOn(files.Preview(_folder.Path_, ".env", "app", "dev")).State!.Status);
        Assert.Equal(KeptEnvDoubt.NoRecord, Assert.Single(_files.Refresh()).Doubt);
    }

    [Theory]
    [InlineData(FieldType.OneTimeCode, "JBSWY3DPEHPK3PXP", true)]
    [InlineData(FieldType.OneTimeCode, "JBSWY3DPEHPK3PXP", false)]
    [InlineData(FieldType.PrivateKey, "made-up-private-1", true)]
    [InlineData(FieldType.PrivateKey, "made-up-private-1", false)]
    public void A_name_on_two_items_goes_by_the_type_of_the_one_picked(FieldType type, string value, bool textFirst)
    {
        var text = new EntryName(EnvConvention.GroupPath("app"), "text item");
        var other = new EntryName(EnvConvention.GroupPath("app"), "other item");
        (EntryName Item, FieldWrite Field)[] made = [(text, new("CODE", "plain", Protect: true, FieldType.Text)), (other, new("CODE", value, Protect: true, type))];
        Assert.True(ProjectTag.TryFor("app", "dev", out var tag, out _));
        Array.ForEach(textFirst ? made : [made[1], made[0]], each => _vault.CreateVariableItem(each.Item, tag, each.Field));
        Pick(other);
        TurnOn();
        Assert.Equal(type == FieldType.PrivateKey ? value : null, Values().GetValueOrDefault("CODE"));
        Assert.Equal(type == FieldType.PrivateKey ? ["CODE"] : [], _files.States[0].NewPrivateKeys);

        Pick(text);
        _files.Refresh();
        Assert.Equal("plain", Values()["CODE"]);

        void Pick(EntryName item)
        {
            _vault.Save();
            ProjectRecords.Pick(_vault, "app", "dev", item with { Uuid = _vault.EntryUuid(item) }, "CODE");
            _vault.Save();
        }
    }

    [Fact]
    public void A_value_that_uses_another_variable_is_named_before_the_file_is_turned_on()
    {
        const string own = "DB_HOST=db.local\nDB_URL=postgres://$DB_HOST/app\n";
        File.WriteAllText(EnvPath, own);
        Save("dev", ("DB_HOST", "db.local"), ("DB_URL", "postgres://$DB_HOST/app"), ("PORT", "pa$word"));

        Assert.Equal(["DB_URL"], Preview().UsingOthers);
        TurnOn();
        Assert.StartsWith(own, File.ReadAllText(EnvPath), StringComparison.Ordinal);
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
        // Not a value that random hex can hold by chance.
        const string port = "port-made-up";
        Save("dev", ("PORT", port));
        TurnOn();

        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".kdbx", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(_devKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain(port, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(port))), text, StringComparison.Ordinal);
        }

        var key = KeptEnvChoices.Key(_vault, AgentRulesFile.For(_directory, Identity).HomeId()!)!;
        Assert.NotEqual(
            KeptEnvMarks.OfValue(key, "/a", ".env", "s", "A", port),
            KeptEnvMarks.OfValue(key, "/a", ".env", "s", "B", port));
    }

    [Fact]
    public void Lost_marks_lose_no_edit()
    {
        TurnOn();
        File.WriteAllText(EnvPath, $"API_KEY={_devKey}\nPORT=1\n");
        File.Delete(MarksPath);

        var asked = Assert.Single(_files.Refresh());
        Assert.Equal((KeptEnvStatus.NotConfirmed, KeptEnvDoubt.NoRecord), (asked.Status, asked.Doubt));
        Assert.False(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        Assert.Equal(KeptEnvStatus.ChangedByHand, _files.Confirm(asked).State!.Status);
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
        Assert.Empty(_files.Folders);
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

        Assert.Equal(["on", "write", "write", "off", "remove"], _log.Select(line => line.Args.Field));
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
        Assert.Equal(["API_KEY", "MAIL", "PORT", "SIGNING"], shown.Names.Order(StringComparer.Ordinal));
        Assert.Equal(["CODE", "PRICE"], shown.LeftOut.Select(each => each.Name));
        Assert.Equal(KeptEnvFormProblem.Dollar, shown.LeftOut[1].Form);

        TurnOn();
        Assert.Equal("mail-made-up-1", Values()["MAIL"]);

        _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal);
        Assert.Contains("PRICE='cost$five'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Expanding);
        Assert.Contains("PRICE='cost\\$five'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        var asked = _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Any).State!;
        Assert.Equal((KeptEnvStatus.LeavesOut, true), (asked.Status, asked.IsBehind));
        Assert.Equal(["PRICE"], asked.Unanswered);
        Assert.Contains("PRICE='cost\\$five'\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);

        Assert.Equal(KeptEnvStatus.UpToDate, _files.GoWithout(asked).State!.Status);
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
    public void The_reader_the_folder_shows_is_asked_about_and_the_file_stays_until_it_is_confirmed(string file, string text, string reader, string written)
    {
        TurnOn();
        File.WriteAllText(_folder.File_(file), text);
        Assert.Null(Assert.Single(_files.Refresh()).Suggestion);
        var before = File.ReadAllText(EnvPath);
        Save("dev", ("PORT", "$2b$10$madeup"), ("API_KEY", "changed-1"));

        var asked = Assert.Single(_files.Refresh());

        Assert.Equal((KeptEnvStatus.LeavesOut, true), (asked.Status, asked.IsBehind));
        Assert.Equal([reader], asked.Suggestion!.Readers);
        Assert.Equal(before, File.ReadAllText(EnvPath));
        Assert.Equal(KeptEnvStatus.UpToDate, _files.SetReader(_folder.Path_, ".env", asked.Suggestion.Reader).State!.Status);
        Assert.Contains($"PORT={written}\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("package.json", """{"dependencies":{"vite":"^8.0.0"}}""", KeptEnvReader.Any)]
    [InlineData("package.json", "{ not json", KeptEnvReader.Any)]
    [InlineData("requirements.txt", "python-dotenv\n", KeptEnvReader.LiteralAndPython)]
    [InlineData("README.md", "python-dotenv", KeptEnvReader.Literal)]
    public void Readers_found_together_are_offered_only_where_they_take_one_form(string file, string text, KeptEnvReader offered)
    {
        File.WriteAllText(_folder.File_("compose.yaml"), "services: {}\n");
        File.WriteAllText(_folder.File_(file), text);
        Save("dev", ("PORT", "a$b"));

        var shown = Preview();

        Assert.Equal("PORT", Assert.Single(shown.LeftOut).Name);
        Assert.Equal(offered, shown.Suggestion?.Reader ?? KeptEnvReader.Any);
    }

    [Fact]
    public void A_switch_to_a_value_with_no_form_waits_for_the_answer()
    {
        TurnOn();
        Save("prod", ("API_KEY", "pa$word"));

        var asked = _files.Switch(_folder.Path_, ".env", "prod").State!;

        Assert.Equal((KeptEnvStatus.LeavesOut, true, "dev"), (asked.Status, asked.IsBehind, asked.FileStage));
        Assert.Equal((_devKey, "8080"), (Values()["API_KEY"], Values()["PORT"]));
        Assert.Equal("prod", _files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal).State!.FileStage);
        Assert.False(Values().ContainsKey("PORT"));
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

    [Theory]
    [InlineData("LINKED={0}", KeptEnvStatus.ChangedByHand)]
    [InlineData("LINKED=kp:///Logins/Mail#password", KeptEnvStatus.Unreadable)]
    [InlineData("PORT={{PASSWORD}}", KeptEnvStatus.ChangedByHand)]
    [InlineData("PORT={{CMD:/tool/}}", KeptEnvStatus.ChangedByHand)]
    public void Text_in_the_file_never_links_a_variable(string line, KeptEnvStatus expected)
    {
        var login = new EntryName("Logins", "Mail");
        _vault.AddEntry(new VaultEntry { GroupPath = login.GroupPath, Title = login.Title, Password = "mail-made-up-1" });
        _vault.Save();
        TurnOn();
        var edited = File.ReadAllText(EnvPath) + string.Format(System.Globalization.CultureInfo.InvariantCulture, line, FieldReferences.To(login with { Uuid = _vault.EntryUuid(login) }, "password")) + "\n";
        File.WriteAllText(EnvPath, line.StartsWith("PORT", StringComparison.Ordinal) ? edited.Replace("PORT=8080\n", string.Empty, StringComparison.Ordinal) : edited);
        edited = File.ReadAllText(EnvPath);

        Assert.Equal(expected, Assert.Single(_files.Refresh()).Status);
        var shown = _files.Difference(_folder.Path_, ".env")!;
        var taken = _files.Take(shown);
        _files.Refresh();

        Assert.Equal((false, edited), (taken.Done, File.ReadAllText(EnvPath)));
        Assert.StartsWith(line[..line.IndexOf('=', StringComparison.Ordinal)], expected == KeptEnvStatus.Unreadable ? shown.Why : taken.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Copies_left_by_a_stopped_write_go_and_somebodys_edit_among_them_stays()
    {
        TurnOn();
        var written = File.ReadAllText(EnvPath);
        var ours = Leftover("0011223344556677", ("part", "A="), ("next", written), ("before", written));
        var theirs = Leftover("8899aabbccddeeff", ("next", "A=mine\n"));

        _files.Refresh();

        Assert.False(Directory.Exists(ours));
        Assert.Equal("A=mine\n", File.ReadAllText(Path.Combine(theirs, "next")));
    }

    /// <summary>A file that never went in still lies beside the one a program saved in its place, and isn't what the folder holds.</summary>
    [Fact]
    public void A_write_stopped_because_a_program_saved_first_is_known_not_to_be_made()
    {
        File.WriteAllText(EnvPath, "A=mine\n");
        var aside = Leftover("0011223344556677", ("next", "A=new\n"), ("before", "A=old\n"));

        Assert.False(KeptEnvDisk.WasReplaced(EnvPath, Path.GetFileName(aside), _ => false));

        File.Delete(Path.Combine(aside, "next"));
        Assert.True(KeptEnvDisk.WasReplaced(EnvPath, Path.GetFileName(aside), _ => false));
    }

    [Fact]
    public void The_only_copy_left_by_a_stopped_replacement_goes_back()
    {
        File.WriteAllText(EnvPath, $"# my notes\nAPI_KEY={_devKey}\n");
        TurnOn();
        var written = File.ReadAllText(EnvPath);
        File.Delete(EnvPath);
        var aside = Leftover("0011223344556677", ("before", written));

        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
        Assert.Equal(written, File.ReadAllText(EnvPath));
        Assert.False(Directory.Exists(aside));
    }

    [Fact]
    public void A_restored_vaults_choice_is_followed_once_the_person_confirms_it()
    {
        TurnOn();
        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        var earlier = Copy();
        Assert.True(_files.Switch(_folder.Path_, ".env", "dev").Done);
        PutEarlierVaultBack(earlier);

        var asked = Assert.Single(_files.Refresh());
        Assert.Equal((KeptEnvStatus.NotConfirmed, KeptEnvDoubt.OtherStage, "prod", "dev"), (asked.Status, asked.Doubt, asked.Stage, asked.FileStage));
        Assert.False(_files.Confirm(asked with { Stage = "dev" }).Done);
        Assert.Equal(_devKey, Values()["API_KEY"]);

        Assert.Equal(KeptEnvStatus.UpToDate, _files.Confirm(asked).State!.Status);
        Assert.Equal(_prodKey, Values()["API_KEY"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_vault_from_before_a_file_was_turned_on_says_it_does_not_keep_it(bool again)
    {
        var earlier = Copy();
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _files.Refresh();
        var written = File.ReadAllText(EnvPath);
        PutEarlierVaultBack(earlier);

        var state = Assert.Single(_files.Refresh());
        Assert.Equal((KeptEnvStatus.NotKept, PathIdentity.Canonical(_folder.Path_)), (state.Status, state.Folder));
        Assert.False(_files.LooksChanged());
        Assert.False(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        Assert.Equal(written, File.ReadAllText(EnvPath));

        if (again)
        {
            Assert.Equal(["PORT"], Preview().NeedsImport);
            File.Delete(EnvPath);
            TurnOn();
            Assert.Contains("PORT=8080\n", File.ReadAllText(EnvPath), StringComparison.Ordinal);
        }
        else
        {
            Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);
            Assert.Empty(_files.Refresh());
            Assert.Equal(written, File.ReadAllText(EnvPath));
        }
    }

    [Fact]
    public void Another_folder_at_the_path_is_asked_about_and_one_put_there_at_the_last_moment_gets_nothing()
    {
        TurnOn();
        var away = _folder.Path_ + "-away";

        try
        {
            Save("dev", ("PORT", "9090"));
            _meanwhile = () =>
            {
                Directory.Move(_folder.Path_, away);
                Directory.CreateDirectory(_folder.Path_);
                Directory.SetCreationTimeUtc(_folder.Path_, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            };
            Assert.Equal(KeptEnvStatus.CannotWrite, Assert.Single(_files.Refresh()).Status);
            Assert.False(File.Exists(EnvPath));

            var asked = Assert.Single(_files.Refresh());
            Assert.Equal((KeptEnvStatus.NotConfirmed, KeptEnvDoubt.OtherFolder), (asked.Status, asked.Doubt));
            Assert.False(File.Exists(EnvPath));

            Assert.Equal(KeptEnvStatus.UpToDate, _files.Confirm(asked).State!.Status);
            Assert.Equal("9090", Values()["PORT"]);
        }
        finally
        {
            if (Directory.Exists(away))
            {
                Directory.Delete(away, recursive: true);
            }
        }
    }

    [Fact]
    public void A_copy_of_the_folder_put_in_its_place_during_a_write_gets_nothing()
    {
        _folder.Init();
        _files.IgnoreInGit(_folder.Path_, ".env", out _);
        TurnOn();
        Save("dev", ("PORT", "9090"));
        var away = _folder.Path_ + "-away";
        var other = Directory.CreateDirectory(_folder.Path_ + "-other").FullName;
        File.Copy(EnvPath, Path.Combine(other, ".env"));
        File.Copy(_folder.File_(".gitignore"), Path.Combine(other, ".gitignore"));
        Assert.True(GitFolder.Runner.Run("git", ["init", "-q", other], null, new UTF8Encoding(false), TimeSpan.FromSeconds(30)).Succeeded);
        Directory.SetCreationTimeUtc(other, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        try
        {
            _whileGitLooks = () =>
            {
                _whileGitLooks = null;
                Directory.Move(_folder.Path_, away);
                Directory.Move(other, _folder.Path_);
            };

            Assert.Equal(KeptEnvDoubt.OtherFolder, Assert.Single(_files.Refresh()).Doubt);
            Assert.Equal("8080", Values()["PORT"]);
        }
        finally
        {
            Directory.Move(_folder.Path_, other);
            Directory.Move(away, _folder.Path_);
            GitFolder.Delete(other);
        }
    }

    [Fact]
    public void A_new_variable_with_no_form_is_asked_about_while_the_rest_is_written()
    {
        TurnOn();
        Save("dev", ("PORT", "9090"), ("NEW", "it's \"5\""));

        var state = Assert.Single(_files.Refresh());

        Assert.Equal((KeptEnvStatus.LeavesOut, false), (state.Status, state.IsBehind));
        Assert.Equal(["NEW"], state.Unanswered);
        Assert.Equal("9090", Values()["PORT"]);
        Assert.Equal(KeptEnvStatus.UpToDate, _files.GoWithout(state).State!.Status);
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
    }

    [Fact]
    public void Another_env_file_that_gives_a_program_another_value_is_said()
    {
        File.WriteAllText(_folder.File_(".env.development"), $"API_KEY={_devKey}\n");
        File.WriteAllText(_folder.File_(".env.local"), "PORT=1\n");
        File.WriteAllText(_folder.File_(".env.example"), "API_KEY=yours\n");
        TurnOn();
        Assert.Equal([".env.local: PORT"], Said());

        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        Assert.Equal([".env.development: API_KEY"], Said());

        IEnumerable<string> Said() => _files.States[0].Overrides.Select(each => $"{each.File}: {string.Join(",", each.Names)}");
    }

    [Fact]
    public void An_error_nobody_foresaw_leaves_no_file_said_to_be_up_to_date()
    {
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _meanwhile = () => throw new InvalidOperationException("made up");

        Assert.Throws<InvalidOperationException>(() => _files.Refresh());

        var state = Assert.Single(_files.States);
        Assert.Equal((KeptEnvStatus.CannotWrite, KeptEnvDiskProblem.Failed), (state.Status, state.Problem));
        Assert.Equal(KeptEnvStatus.UpToDate, Assert.Single(_files.Refresh()).Status);
    }

    [Fact]
    public void Restoring_an_earlier_vault_does_not_bring_back_a_file_turned_off()
    {
        TurnOn();
        var earlier = Copy();
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);

        PutEarlierVaultBack(earlier);
        _files.Refresh();

        Assert.False(File.Exists(EnvPath), "the file is back: " + string.Join(",", File.Exists(EnvPath) ? Values().Keys : []));
    }

    [Fact]
    public void Opening_a_copy_of_the_vault_does_not_write_over_the_open_vaults_file()
    {
        TurnOn();
        var earlier = Copy();
        new EnvStore(_vault).Remove("app", "dev", "PORT");
        _vault.Save();
        _files.Refresh();
        Assert.False(Values().ContainsKey("PORT"));

        using var copy = ClaimedVault.Open(earlier, EnvStoreTests.MasterPassword, _clock);
        Files(copy).Refresh();

        Assert.False(Values().ContainsKey("PORT"), "the copy wrote the removed variable back");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_link_put_in_the_folders_place_gets_no_values(bool marksLost)
    {
        TurnOn();
        var away = _folder.Path_ + "-away";
        var elsewhere = Directory.CreateDirectory(Path.Combine(_directory, "elsewhere")).FullName;
        var there = Path.Combine(elsewhere, ".env");
        Directory.Move(_folder.Path_, away);

        try
        {
            try
            {
                Directory.CreateSymbolicLink(_folder.Path_, elsewhere);
            }
            catch (IOException) when (OperatingSystem.IsWindows())
            {
                Assert.Skip("this Windows account can't make a symbolic link");
            }

            if (marksLost)
            {
                File.Delete(MarksPath);
            }
            else
            {
                File.Copy(Path.Combine(away, ".env"), there);
            }

            Save("dev", ("PORT", "9090"));
            var state = Assert.Single(_files.Refresh());

            Assert.False(File.Exists(there) && File.ReadAllText(there).Contains("9090", StringComparison.Ordinal), $"the new value went to another folder; state {state.Status}");
        }
        finally
        {
            if (Directory.Exists(_folder.Path_))
            {
                Directory.Delete(_folder.Path_);
            }

            Directory.Move(away, _folder.Path_);
        }
    }

    [Theory]
    [InlineData("pa$word", KeptEnvReader.Expanding)]
    [InlineData(@"C:\new\table", KeptEnvReader.Python)]
    public void A_comment_added_by_hand_is_no_change_whatever_reads_the_file(string value, KeptEnvReader reader)
    {
        Save("dev", ("PORT", value));
        TurnOn();
        Assert.True(_files.SetReader(_folder.Path_, ".env", reader).Done);
        File.AppendAllText(EnvPath, "# a note\n");

        var state = Assert.Single(_files.Refresh());
        var row = _files.Difference(_folder.Path_, ".env")?.Rows[0];
        Assert.True(state.Status == KeptEnvStatus.UpToDate, $"{state.Status}: file read as {row?.InFile}, vault {row?.InVault}");
    }

    [Theory]
    [InlineData("pa$word", KeptEnvReader.Expanding)]
    [InlineData(@"C:\new\table", KeptEnvReader.Python)]
    public void Taking_another_variables_change_keeps_this_value(string value, KeptEnvReader reader)
    {
        Save("dev", ("PORT", value));
        TurnOn();
        Assert.True(_files.SetReader(_folder.Path_, ".env", reader).Done);
        File.WriteAllText(EnvPath, File.ReadAllText(EnvPath).Replace(_devKey, "changed-1", StringComparison.Ordinal));

        var taken = _files.Take(_files.Difference(_folder.Path_, ".env")!);
        Assert.True(taken.Done, taken.Reason);
        Assert.True(_files.SetReader(_folder.Path_, ".env", KeptEnvReader.Literal).Done);
        Assert.Contains($"PORT='{value}'", File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Turning_it_off_and_on_again_asks_nothing_about_keypastes_own_lines()
    {
        Save("dev", ("PORT", "pa$word"));
        TurnOn();
        Assert.True(_files.SetReader(_folder.Path_, ".env", KeptEnvReader.Expanding).Done);
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: false).Done);

        Assert.Empty(Preview().Refusal);
    }

    [Fact]
    public void A_switch_keeps_a_comment_that_only_uses_a_common_word()
    {
        Save("dev", ("NODE_ENV", "development"));
        Save("prod", ("NODE_ENV", "production"));
        const string comment = "# For local development, run the seed script first and ask Kim for access.\n";
        File.WriteAllText(EnvPath, comment + "NODE_ENV=development\n");
        TurnOn();

        Assert.True(_files.Switch(_folder.Path_, ".env", "prod").Done);
        Assert.Contains(comment, File.ReadAllText(EnvPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Git_never_takes_the_copy_beside_the_file()
    {
        _folder.Init();
        _files.IgnoreInGit(_folder.Path_, ".env", out _);
        TurnOn();
        Save("dev", ("PORT", "9090"));
        _meanwhile = () => _folder.Git("add", "-A");

        _files.Refresh();

        Assert.DoesNotContain(".env.keypaste", _folder.Git("ls-files").StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void A_gitignore_line_that_went_is_said_before_the_next_value_changes()
    {
        _folder.Init();
        _files.IgnoreInGit(_folder.Path_, ".env", out _);
        TurnOn();
        File.Delete(_folder.File_(".gitignore"));

        var state = Assert.Single(_files.Refresh());
        Assert.True(state.Git == KeptEnvGit.NotIgnored, $"status {state.Status}, Git {state.Git}, while git add takes the file");
        Assert.Equal(KeptEnvStatus.GitWouldCommit, state.Status);
    }

    [Fact]
    public async Task A_named_pipe_in_the_files_place_does_not_hang_the_app()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a pipe has a place in a folder on Unix alone");
        using (var made = System.Diagnostics.Process.Start("mkfifo", [EnvPath]))
        {
            await made.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        var preview = Task.Run(() => Preview().Refusal, TestContext.Current.CancellationToken);
        var first = await Task.WhenAny(preview, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var hung = first != preview;

        if (hung)
        {
            // Lets the waiting reader go.
            await File.WriteAllTextAsync(EnvPath, "A=1\n", TestContext.Current.CancellationToken);
        }

        Assert.False(hung, "the look at the folder waited for the pipe's writer");
        Assert.NotEmpty(await preview);
    }

    [Fact]
    public void Merging_a_copy_from_before_it_was_turned_off_does_not_turn_it_on()
    {
        TurnOn();
        var earlier = Copy();
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(_files.TurnOff(_folder.Path_, ".env", removeFile: true).Done);
        _clock.Advance(TimeSpan.FromMinutes(5));

        using (var vault = ClaimedVault.Open(earlier, EnvStoreTests.MasterPassword, _clock))
        {
            Put(vault, "dev", "app", ("PORT", "9191"));
            vault.Save();
        }

        Merge(earlier);
        Assert.Empty(_files.Refresh());
        Assert.False(File.Exists(EnvPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edits_saved_while_keypaste_writes_are_never_lost(bool byRename)
    {
        TurnOn();
        List<string> lost = [];

        for (var i = 0; i < 150; i++)
        {
            Save("dev", ("PORT", $"{10_000 + i}"));
            var edit = $"# edit {i} end";
            using var start = new Barrier(2);
            var wait = i % 30;
            var writing = Task.Run(() =>
            {
                start.SignalAndWait();
                _files.Refresh();
            }, TestContext.Current.CancellationToken);
            var editing = Task.Run(() =>
            {
                start.SignalAndWait();
                Thread.SpinWait(wait * 2000);

                for (var tries = 0; ; tries++)
                {
                    try
                    {
                        var text = File.ReadAllText(EnvPath) + edit + "\n";

                        if (byRename)
                        {
                            var beside = _folder.File_("editor.tmp");
                            File.WriteAllText(beside, text);
                            File.Move(beside, EnvPath, overwrite: true);
                        }
                        else
                        {
                            File.WriteAllText(EnvPath, text);
                        }

                        return;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 200)
                    {
                        Thread.Sleep(1);
                    }
                }
            }, TestContext.Current.CancellationToken);
            await Task.WhenAll(writing, editing);

            if (!Directory.GetFiles(_folder.Path_, "*", SearchOption.AllDirectories).Any(file => File.ReadAllText(file).Contains(edit, StringComparison.Ordinal)))
            {
                lost.Add(edit);
            }

            _files.Refresh();

            if (_files.Difference(_folder.Path_, ".env") is { } shown)
            {
                _files.PutBack(shown);
            }
        }

        Assert.True(lost.Count == 0, $"{lost.Count} of 150 saves gone: {string.Join(", ", lost.Take(5))}");
        Assert.Equal([EnvPath], Directory.GetFiles(_folder.Path_));
    }

    /// <summary>Windows has no one step that changes two files' places, so a program can save in the moment the file is missing.</summary>
    [Fact]
    public async Task A_save_made_while_the_file_is_missing_is_never_lost()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS and Linux exchange the two files in one step");
        var editor = _folder.File_("editor.tmp");
        List<string> lost = [];
        var saves = 0;

        for (var i = 0; i < 400; i++)
        {
            var was = Encoding.UTF8.GetBytes($"A={i}\n");
            var edit = $"# edit {i} end";
            File.WriteAllBytes(EnvPath, was);
            File.WriteAllText(editor, edit);
            var isWritten = false;
            var editing = Task.Factory.StartNew(
                () =>
                {
                    while (!Volatile.Read(ref isWritten))
                    {
                        if (!File.Exists(EnvPath))
                        {
                            try
                            {
                                File.Move(editor, EnvPath, overwrite: false);
                                return true;
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                // The new file came first.
                            }
                        }
                    }

                    return false;
                },
                TestContext.Current.CancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            KeptEnvDisk.Replace(EnvPath, was, "A=new\n"u8, _ => KeptEnvDiskProblem.None);
            Volatile.Write(ref isWritten, true);

            if (await editing)
            {
                saves++;

                if (File.ReadAllText(EnvPath) != edit)
                {
                    lost.Add(edit);
                }
            }

            Array.ForEach(Directory.GetDirectories(_folder.Path_), aside => Directory.Delete(aside, recursive: true));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{saves} saves in the gap, {lost.Count} lost");
        Assert.True(lost.Count == 0, $"{lost.Count} of {saves} saves gone: {string.Join(", ", lost.Take(5))}");
    }

    /// <summary>Gives what the writes left beside the file the age at which a look settles it.</summary>
    private void SomeSecondsLater() => Array.ForEach(Directory.GetDirectories(_folder.Path_, ".env.keypaste-*"), aside => Directory.SetLastWriteTimeUtc(aside, DateTime.UtcNow.AddSeconds(-5)));

    /// <summary>The folder a write stopped an hour ago left beside the file.</summary>
    private string Leftover(string id, params (string Name, string Text)[] files)
    {
        var aside = Directory.CreateDirectory(EnvPath + ".keypaste-" + id).FullName;
        File.WriteAllText(Path.Combine(aside, ".gitignore"), "*\n");
        Array.ForEach(files, file => File.WriteAllText(Path.Combine(aside, file.Name), file.Text));
        Directory.SetLastWriteTimeUtc(aside, DateTime.UtcNow.AddHours(-1));
        return aside;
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

                if ((other ?? _vault).WriteBlock is { } block)
                {
                    return new AgentSave(AgentSaveOutcome.Failed, VaultWriteBlocks.Why(block));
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

                if (line.Args.Field == "remove" && line.Decision == AuditDecision.Granted && _whileRemoving is { } removing)
                {
                    _whileRemoving = null;
                    removing();
                }

                _log.Add(line);
                return _logs;
            },
            new WatchedGit(() => _whileGitLooks?.Invoke()),
            _clock,
            AuditClient.Of(AuditActor.Person, "keypaste app", null, null))
        {
            Delete = path => _delete(path),
        };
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

    private void PutEarlierVaultBack(string earlier)
    {
        var path = _vault.Path;
        _vault.Dispose();
        File.Copy(earlier, path, overwrite: true);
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

    private sealed class WatchedGit(Action asked) : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            var result = GitFolder.Runner.Run(fileName, arguments, stdin, stdinEncoding, timeout);
            asked();
            return result;
        }
    }

    private sealed class Restored(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
