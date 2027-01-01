using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A command that opens a vault keypaste 1.0.2 wrote upgrades it first, printing the notice, whether it reads or saves; one that can't write
/// it is refused, saying why, and changes nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultUpgradeVerbTests : IDisposable
{
    private static readonly string _told = "keypaste: another copy of this vault changed 1 key here: DATABASE_URL in shop. keypaste keeps its own values. Update keypaste on your other computers." + Environment.NewLine;

    private readonly CliHarness _harness = new();
    private readonly string _path;

    public VaultUpgradeVerbTests() => _path = UpgradeFixture.Copy(Directory.CreateDirectory(Path.Combine(_harness.Directory, "vaults")).FullName);

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void A_reading_command_upgrades_the_vault_first_and_prints_the_notice()
    {
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--json", "--vault", _path));

        // With no terminal to ask, as in CI, it upgrades and says to update every device.
        Assert.Contains("keypaste: keypaste upgraded this vault; update keypaste on every device that uses it.", _harness.Err, StringComparison.Ordinal);
        Assert.Matches(@"\n  [0-9]+ fields got a type; check the guesses\.\n  5 project variables moved to items of their own\.\n", _harness.Err);
        Assert.DoesNotContain("Upgrade now?", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("api_url", _harness.Out, StringComparison.Ordinal);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(_path));
        var kept = Assert.Single(VaultBackups.List(_path), backup => backup.KeptApart);
        Assert.Contains($"  A copy from before the upgrade is at '{kept.Path}' for four weeks.", _harness.Err, StringComparison.Ordinal);

        // The next command finds nothing to upgrade and says nothing of it.
        _harness.ResetOutput();
        _harness.Prompt.Enqueue(UpgradeFixture.Password);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--json", "--vault", _path));
        Assert.DoesNotContain("upgraded", _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void A_saving_command_upgrades_the_vault_before_its_change()
    {
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "set", "shop", "NEW_KEY=new-value", "--vault", _path));

        Assert.Contains("keypaste upgraded this vault;", _harness.Err, StringComparison.Ordinal);
        using var vault = Vault.OpenReadOnly(_path, UpgradeFixture.Password);
        Assert.Null(vault.Find(UpgradeFixture.Home));
        Assert.Equal("new-value", vault.ReadField(new EntryName("env/shop", "NEW_KEY"), "NEW_KEY"));
    }

    /// <summary>1.1.2 could not open this vault again once KeePassXC merged its two copies: a command that reads and one that saves both use it, and tell of no web address as a changed key.</summary>
    [Fact]
    public void A_merged_vault_a_released_keypaste_could_no_longer_open_is_read_and_changed()
    {
        var path = UpgradeFixture.CopyMerged(Path.GetDirectoryName(_path)!);

        foreach (var command in (string[][])[["project", "show", "shop"], ["project", "set", "shop", "NEW_KEY=new-value"], ["project", "show", "shop"]])
        {
            _harness.ResetOutput();
            _harness.Prompt.Enqueue(UpgradeFixture.Password);
            _harness.AssertExit(ExitCode.Success, _harness.Run([.. command, "--vault", path]));
            Assert.DoesNotContain("URL", _harness.Err, StringComparison.Ordinal);
        }

        Assert.Contains("API_KEY", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("NEW_KEY", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>An error nobody expected, once the person said yes: a command that reads and one that saves both say the upgrade failed and leave the file as it was, and the next one upgrades it.</summary>
    [Theory]
    [InlineData("project", "show", "shop")]
    [InlineData("project", "set", "shop", "NEW_KEY=new-value")]
    public void An_unexpected_error_in_the_upgrade_is_said_and_changes_nothing(params string[] command)
    {
        var before = File.ReadAllBytes(_path);
        var culture = CultureInfo.CurrentCulture;
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue(UpgradeFixture.Password, "y");
        _harness.Prompt.OnPrompt = prompt => CultureInfo.CurrentCulture = prompt.Contains("Upgrade now?", StringComparison.Ordinal) ? new FailingCulture() : culture;

        try
        {
            _harness.AssertExit(ExitCode.InternalError, _harness.Run([.. command, "--vault", _path]));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Contains("keypaste: keypaste couldn't upgrade this vault. The file wasn't changed. The error: InvalidOperationException at ", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(FailingCulture.Message, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.Empty(VaultBackups.List(_path));

        _harness.Prompt.OnPrompt = null;
        _harness.Prompt.Enqueue(UpgradeFixture.Password, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run([.. command, "--vault", _path]));
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(_path));
    }

    /// <summary>An older keypaste on another device changed the old .env item since: each command names the key in one line, never a value, uses keypaste's own, and says nothing once that was dismissed here.</summary>
    [Fact]
    public void A_change_of_the_old_env_item_after_the_upgrade_is_said_and_not_used()
    {
        _harness.Prompt.Enqueue(UpgradeFixture.Password);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "set", "shop", "NEW_KEY=new-value", "--vault", _path));
        ForeignEdit.InFile(_path, UpgradeFixture.Password, database =>
        {
            var home = database.RootGroup.GetEntries(true).First(entry => entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal) && entry.Strings.Exists("DATABASE_URL"));
            home.CreateBackup(null);
            home.Strings.Set("DATABASE_URL", new ProtectedString(true, "postgres://changed-since"));
            home.LastModificationTime = new DateTime(2027, 3, 4, 5, 6, 0, DateTimeKind.Utc);
        });
        _harness.ResetOutput();
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "set", "shop", "NEW_KEY=newer-value", "--vault", _path));

        Assert.Contains(_told, _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("changed-since", _harness.Err + _harness.Out, StringComparison.Ordinal);

        _harness.ResetOutput();
        _harness.Prompt.Enqueue(UpgradeFixture.Password);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--vault", _path));
        Assert.Contains(_told, _harness.Err, StringComparison.Ordinal);

        using (var vault = Vault.OpenReadOnly(_path, UpgradeFixture.Password))
        {
            Assert.True(DismissedEnvChanges.Dismiss(Assert.Single(vault.EnvDifferences()).Records, _harness.Environment[KeypasteHome.EnvironmentVariable]));
        }

        _harness.ResetOutput();
        _harness.Prompt.Enqueue(UpgradeFixture.Password);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--vault", _path));
        Assert.DoesNotContain("another copy of this vault", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>The same before any keypaste opened the vault to write: the command checks it in memory, says so and leaves the file.</summary>
    [Fact]
    public void A_command_that_only_reads_says_what_changed_in_the_old_env_item_and_writes_nothing()
    {
        _harness.Prompt.Enqueue(UpgradeFixture.Password);
        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "set", "shop", "NEW_KEY=new-value", "--vault", _path));
        ForeignEdit.InFile(_path, UpgradeFixture.Password, database =>
        {
            var home = database.RootGroup.GetEntries(true).First(entry => entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal) && entry.Strings.Exists("DATABASE_URL"));
            home.CreateBackup(null);
            home.Strings.Set("DATABASE_URL", new ProtectedString(true, "postgres://changed-since"));
            home.LastModificationTime = new DateTime(2027, 3, 4, 5, 6, 0, DateTimeKind.Utc);
        });
        var before = File.ReadAllBytes(_path);
        _harness.ResetOutput();
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--vault", _path));

        Assert.Contains(_told, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_path));
    }

    [Theory]
    [InlineData("project", "show", "shop")]
    [InlineData("project", "set", "shop", "NEW_KEY=new-value")]
    public void In_a_terminal_the_first_upgrade_is_asked_and_not_now_changes_nothing(params string[] verb)
    {
        _harness.Prompt.Interactive = true;
        var before = File.ReadAllBytes(_path);
        _harness.Prompt.Enqueue(UpgradeFixture.Password, "n");

        _harness.AssertExit(ExitCode.Refused, _harness.Run([.. verb, "--vault", _path]));

        Assert.Contains($"keypaste: {UpgradeNotice.Ask(_path)}", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste: nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.Empty(VaultBackups.List(_path));

        _harness.ResetOutput();
        _harness.Prompt.Enqueue(UpgradeFixture.Password, "y");
        _harness.AssertExit(ExitCode.Success, _harness.Run([.. verb, "--vault", _path]));
        Assert.Contains("keypaste upgraded this vault;", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(_path));
    }

    [Fact]
    public void A_vault_that_needs_the_upgrade_and_cannot_be_written_is_read_and_left_as_it_is()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a folder's write permission is a Unix mode here");
            return;
        }

        var folder = Path.GetDirectoryName(_path)!;
        var before = File.ReadAllBytes(_path);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            _harness.Prompt.Enqueue(UpgradeFixture.Password);

            _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--vault", _path));

            Assert.Contains("DATABASE_URL", _harness.Out, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal(before, File.ReadAllBytes(_path));
    }

    [Theory]
    [InlineData("project", "show", "shop")]
    [InlineData("project", "set", "shop", "NEW_KEY=new-value")]
    public void A_vault_a_newer_keypaste_wrote_is_refused_with_update_keypaste(params string[] command)
    {
        UpgradeFixture.WriteFormat(_path, "2");
        var theirs = File.ReadAllBytes(_path);
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run([.. command, "--vault", _path]));

        Assert.Contains($"keypaste: {VaultFormatTooNewException.Text}", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(theirs, File.ReadAllBytes(_path));
    }

    [Fact]
    public void A_vault_with_a_damaged_format_mark_is_refused_as_damaged()
    {
        UpgradeFixture.WriteFormat(_path, "abc");
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("project", "show", "shop", "--vault", _path));

        Assert.Contains($"keypaste: {VaultFormatDamagedException.Text}", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A newer keypaste saves the vault while this one asks about its own upgrade: nothing is written over that save, and the next command says to update.</summary>
    [Theory]
    [InlineData("project", "show", "shop")]
    [InlineData("project", "set", "shop", "NEW_KEY=new-value")]
    public void A_vault_a_newer_keypaste_saves_during_a_command_is_left_as_it_is(params string[] command)
    {
        byte[] theirs = [];
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue(UpgradeFixture.Password, "y", UpgradeFixture.Password);
        _harness.Prompt.OnPrompt = prompt =>
        {
            if (prompt.Contains("Upgrade now?", StringComparison.Ordinal))
            {
                UpgradeFixture.WriteFormat(_path, "2");
                theirs = File.ReadAllBytes(_path);
            }
        };

        Assert.NotEqual((int)ExitCode.Success, (int)_harness.Run([.. command, "--vault", _path]));
        Assert.Equal(theirs, File.ReadAllBytes(_path));

        _harness.AssertExit(ExitCode.InternalError, _harness.Run([.. command, "--vault", _path]));
        Assert.Contains($"keypaste: {VaultFormatTooNewException.Text}", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(theirs, File.ReadAllBytes(_path));
    }
}
