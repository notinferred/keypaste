using Keypaste.Core;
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
    private readonly CliHarness _harness = new();
    private readonly string _path;

    public VaultUpgradeVerbTests() => _path = UpgradeFixture.Copy(Directory.CreateDirectory(Path.Combine(_harness.Directory, "vaults")).FullName);

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void A_reading_command_upgrades_the_vault_first_and_prints_the_notice()
    {
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.Success, _harness.Run("project", "show", "shop", "--json", "--vault", _path));

        Assert.Contains("keypaste: keypaste upgraded this vault to its new format.", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("5 project variables moved to items of their own.", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(UpgradeNotice.OldDevices, _harness.Err, StringComparison.Ordinal);
        Assert.Contains("api_url", _harness.Out, StringComparison.Ordinal);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(_path));
        var kept = Assert.Single(VaultBackups.List(_path), backup => backup.KeptApart);
        Assert.Contains($"'{kept.Path}'", _harness.Err, StringComparison.Ordinal);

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

        Assert.Contains("keypaste upgraded this vault to its new format.", _harness.Err, StringComparison.Ordinal);
        using var vault = Vault.OpenReadOnly(_path, UpgradeFixture.Password);
        Assert.Null(vault.Find(UpgradeFixture.Home));
        Assert.Equal("new-value", vault.ReadField(new EntryName("env/shop", "NEW_KEY"), "NEW_KEY"));
    }

    [Fact]
    public void A_vault_that_needs_the_upgrade_and_cannot_be_written_is_refused_and_left_as_it_is()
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

            _harness.AssertExit(ExitCode.Refused, _harness.Run("project", "show", "shop", "--vault", _path));

            Assert.Contains("this vault needs a one-time upgrade to keypaste's current format before this keypaste can read it, and keypaste can't write it", _harness.Err, StringComparison.Ordinal);
            Assert.Empty(_harness.Out);
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal(before, File.ReadAllBytes(_path));
    }

    [Fact]
    public void A_vault_a_newer_keypaste_wrote_is_refused_with_update_keypaste()
    {
        UpgradeFixture.WriteFormat(_path, "2");
        _harness.Prompt.Enqueue(UpgradeFixture.Password);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("project", "show", "shop", "--vault", _path));

        Assert.Contains($"keypaste: {VaultFormatTooNewException.Text}", _harness.Err, StringComparison.Ordinal);
    }
}
