using System.CommandLine;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <see cref="VaultSession.OpenHeld(string, ParseResult, CliContext, Func{Keypaste.Core.Vault, int}, bool, string?)"/>: a verb that saves takes the vault's claim before it asks for
/// the password, so it never saves under a running owner, and gives the claim back after.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultSessionTests : IDisposable
{
    private const string _master = "vault-session-master";

    private readonly CliHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private string Home => KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);

    private static ParseResult Line() => CliApp.Parse([]);

    [Fact]
    public void OpenHeld_ReleasesTheClaimAfterward()
    {
        _harness.SeedVault(_master);
        string? heldAs = null;

        _harness.Prompt.Enqueue(_master);
        var exit = VaultSession.OpenHeld(_harness.VaultPath, Line(), _harness.NewContext(), vault =>
        {
            Assert.False(VaultClaim.TryAcquire(Home, _harness.VaultPath, OwnerKind.DesktopApp, out var second, out heldAs));
            return ExitCode.Success;
        });

        _harness.AssertExit(ExitCode.Success, exit);
        Assert.Contains("a keypaste command", heldAs, StringComparison.Ordinal);
        Assert.True(VaultClaim.TryAcquire(Home, _harness.VaultPath, OwnerKind.DesktopApp, out var after, out var refusal), refusal);
        after.Dispose();
    }

    /// <summary>A verb reading or saving a file put back to an older copy warns on stderr, once, and still runs.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOlderCopyPutBack_IsWarnedOfOnStderrOnce_AndTheVerbRuns(bool held)
    {
        _harness.SeedVault(_master, ("env/dev/TOKEN", "first"));
        var older = File.ReadAllBytes(_harness.VaultPath);
        _harness.Prompt.Enqueue(_master, "later");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/LATER", "--vault", _harness.VaultPath));
        Assert.DoesNotContain(Vault.OlderCopyText, _harness.Err, StringComparison.Ordinal);
        File.WriteAllBytes(_harness.VaultPath, older);

        Assert.Equal(ExitCode.Success, Open(held));
        Assert.Contains($"keypaste: warning: {Vault.OlderCopyText}", _harness.Err, StringComparison.Ordinal);
        Assert.Contains(VaultBackups.DirectoryFor(_harness.VaultPath), _harness.Err, StringComparison.Ordinal);

        _harness.Stderr.GetStringBuilder().Clear();
        Assert.Equal(ExitCode.Success, Open(held));
        Assert.DoesNotContain(Vault.OlderCopyText, _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A verb whose save leaves out another program's data says once, on stderr, where the copy holding it is; a verb that only reads says nothing.</summary>
    [Fact]
    public void ASaveLeavingOutAnotherProgramsData_SaysWhereTheCopyIs_Once()
    {
        _harness.SeedVault(_master, ("env/dev/TOKEN", "first"));
        _harness.Prompt.Enqueue(_master, "later");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/LATER", "--vault", _harness.VaultPath));
        ForeignXml.AddTo(_harness.VaultPath, _master);
        const string warning = "keypaste: warning: This vault held data from another program";

        Assert.Equal(ExitCode.Success, Open(held: false));
        Assert.DoesNotContain(warning, _harness.Err, StringComparison.Ordinal);

        _harness.Prompt.Enqueue(_master, "again");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/AGAIN", "--vault", _harness.VaultPath));
        var kept = VaultBackups.List(_harness.VaultPath)[0];
        Assert.Single(_harness.Err.Split('\n'), line => line.StartsWith(warning, StringComparison.Ordinal));
        Assert.Contains(kept.Path, _harness.Err, StringComparison.Ordinal);
        Assert.True(ForeignXml.Holds(kept.Path, _master));

        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master, "third");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/THIRD", "--vault", _harness.VaultPath));
        Assert.DoesNotContain(warning, _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A verb whose save is a KDBX 3.1 vault's first says once, on stderr, that it wrote the current format and where the old file is.</summary>
    [Fact]
    public void AKdbx31VaultsFirstSave_SaysSoOnStderrOnce()
    {
        _harness.SeedVault(_master, ("env/dev/TOKEN", "first"));
        Kdbx31.SaveAs(_harness.VaultPath, _master);
        const string warning = "keypaste: warning: keypaste saved this vault in the current KeePass format, which KeePass before 2.35 can't open.";

        _harness.Prompt.Enqueue(_master, "later");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/LATER", "--vault", _harness.VaultPath));
        var kept = VaultBackups.List(_harness.VaultPath)[0];
        Assert.Single(_harness.Err.Split('\n'), line => line.StartsWith(warning, StringComparison.Ordinal));
        Assert.Contains(kept.Path, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(3, KdbxHeader.Read(kept.Path).FormatMajorVersion);

        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master, "again");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/AGAIN", "--vault", _harness.VaultPath));
        Assert.DoesNotContain(warning, _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A verb whose save the system did not flush the vault's folder for says so once, on stderr, and succeeds.</summary>
    [Fact]
    public void ASaveWhoseFolderIsNotFlushed_SaysSoOnStderr()
    {
        _harness.SeedVault(_master, ("env/dev/TOKEN", "first"));
        _harness.Prompt.Enqueue(_master, "later");

        using (UnflushableFolder.Stage(Path.GetDirectoryName(_harness.VaultPath)!))
        {
            _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/LATER", "--vault", _harness.VaultPath));
        }

        Assert.Single(_harness.Err.Split('\n'), line => line.StartsWith($"keypaste: warning: {Vault.UnflushedText}", StringComparison.Ordinal));

        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master, "again");
        _harness.AssertExit(ExitCode.Success, _harness.Run("set", "env/dev/AGAIN", "--vault", _harness.VaultPath));
        Assert.DoesNotContain(Vault.UnflushedText, _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A command ends with nothing of the vault open, so one whose saved file another program took each time fails and says where the earlier versions are.</summary>
    [Fact]
    public void ASaveWhoseFileIsTakenEachTime_FailsAndSaysWhereTheEarlierVersionsAre()
    {
        _harness.SeedVault(_master, ("env/dev/TOKEN", "first"));
        _harness.Prompt.Enqueue(_master);

        var exit = VaultSession.OpenHeld(_harness.VaultPath, Line(), _harness.NewContext(), vault =>
        {
            vault.AfterReplacing = () => File.Delete(_harness.VaultPath);
            vault.AddEntry(new VaultEntry { Title = "new", Password = "p" });
            vault.SaveWaiting(_ => { });
            return ExitCode.Success;
        });

        Assert.Equal(ExitCode.InternalError, exit);
        Assert.Contains($"Couldn't save: another program moved or deleted the vault's file as keypaste saved it. Earlier versions of the vault are in '{VaultBackups.DirectoryFor(_harness.VaultPath)}'.", _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A command whose saved file was away for a moment has saved, and never says that nothing was.</summary>
    [Fact]
    public void ASaveWhoseFileIsAwayForAMoment_IsSaved()
    {
        _harness.SeedVault(_master, ("env/dev/TOKEN", "first"));
        _harness.Prompt.Enqueue(_master);
        var away = _harness.VaultPath + ".away";

        var exit = VaultSession.OpenHeld(_harness.VaultPath, Line(), _harness.NewContext(), vault =>
        {
            vault.AfterReplacing = () => File.Move(_harness.VaultPath, away);
            vault.AddEntry(new VaultEntry { Title = "new", Password = "p" });
            vault.SaveWaiting(_ => File.Move(away, _harness.VaultPath));
            return ExitCode.Success;
        });

        Assert.Equal(ExitCode.Success, exit);
        Assert.DoesNotContain("Nothing was saved", _harness.Err, StringComparison.Ordinal);
        using var saved = Vault.OpenReadOnly(_harness.VaultPath, _master);
        Assert.NotNull(saved.Find("new"));
    }

    private int Open(bool held)
    {
        _harness.Prompt.Enqueue(_master);
        Func<Vault, int> body = _ => ExitCode.Success;
        return held
            ? VaultSession.OpenHeld(_harness.VaultPath, Line(), _harness.NewContext(), body)
            : VaultSession.Open(_harness.VaultPath, Line(), _harness.NewContext(), body);
    }
}
