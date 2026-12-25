using System.Security.Cryptography;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A command that would save a vault a person marked read-only is refused before it asks for anything or spends anything, saying why; one
/// that only reads works as before, and a share link is still ended, since its service forgets it whether or not the vault can.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ReadOnlyVaultVerbTests : IDisposable
{
    private const string _master = "read-only-verbs-master";
    private const string _secret = "read-only-verbs-secret";

    private readonly CliHarness _cli = new();
    private readonly FakeShareServer _server = new();

    public ReadOnlyVaultVerbTests()
    {
        _cli.SeedVault(_master, ("work/github", _secret));
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Home;
        TestAccount.SignIn(Home);
        TestAccount.AgreeToTerms(Home);
        Clear();
    }

    private string Home => Path.Combine(_cli.Directory, "home");

    public void Dispose()
    {
        _server.Dispose();
        _cli.Dispose();
    }

    [Theory]
    [InlineData("set", "work/new")]
    [InlineData("rm", "work/github", "--yes")]
    [InlineData("project", "set", "acme", "KEY=value")]
    [InlineData("unlock-methods", "--password")]
    [InlineData("share", "work/github", "--no-passphrase")]
    [InlineData("share", "revoke", "--expired")]
    public void A_command_that_saves_is_refused_before_it_asks_for_a_password(params string[] verb)
    {
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, _cli.VaultPath);
        var before = File.ReadAllBytes(_cli.VaultPath);

        _cli.AssertExit(ExitCode.InternalError, Run(verb));

        Assert.Equal("keypaste: the vault file is read-only, so nothing was changed", _cli.Err.Trim());
        Assert.Empty(_cli.Prompt.SecretPrompts);
        Assert.Empty(_server.Requests);
        Assert.Equal(before, File.ReadAllBytes(_cli.VaultPath));
    }

    [Fact]
    public void A_command_that_reads_works_as_before()
    {
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, _cli.VaultPath);
        _cli.Prompt.Enqueue(_master);

        _cli.AssertExit(ExitCode.Success, Run("get", "work/github", "--reveal"));

        Assert.Equal(_secret, _cli.Out.Trim());
    }

    /// <summary>Opening a link spends one of its views, so a vault that can't take what it holds is refused first.</summary>
    [Fact]
    public void Adding_what_a_link_holds_is_refused_before_the_link_is_opened()
    {
        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, Run("share", "work/github", "--reveal", "--no-passphrase"));
        var link = _cli.Out.Trim();
        Clear();
        _server.Requests.Clear();
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, _cli.VaultPath);

        _cli.AssertExit(ExitCode.InternalError, Run("share", "open", link, "--add", "--yes"));

        Assert.Equal("keypaste: the vault file is read-only, so nothing was changed", _cli.Err.Trim());
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_share_link_is_still_ended_and_recorded_and_stays_listed()
    {
        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, Run("share", "work/github", "--reveal", "--no-passphrase"));
        Assert.True(ShareLink.TryParse(_cli.Out.Trim(), out var id, out _));
        Clear();

        using (ReadOnlyMark.Put(ReadOnlyMark.File, _cli.VaultPath))
        {
            _cli.Prompt.Enqueue(_master);
            _cli.AssertExit(ExitCode.InternalError, Run("share", "revoke", "--", id));
        }

        Assert.Contains("the link was revoked and no longer opens, but it stays listed: the vault could not be saved (the vault file is read-only)", _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Shares);
        Assert.True(AuditReader.TryRead(KeypasteHome.AuditPath(Home), out var lines, out _, out var error), error);
        Assert.Equal("share-revoked", lines[^1].Method);

        // Once it can be written again, ending it once more takes it off the list.
        Clear();
        _cli.Prompt.Enqueue(_master);
        _cli.AssertExit(ExitCode.Success, Run("share", "revoke", "--", id));
    }

    [Fact]
    public void A_vault_that_needs_its_first_upgrade_is_read_from_memory_and_nothing_is_asked()
    {
        var path = UpgradeFixture.Copy(Directory.CreateDirectory(Path.Combine(_cli.Directory, "old")).FullName);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, path);
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue(UpgradeFixture.Password);
        var before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

        _cli.AssertExit(ExitCode.Success, _cli.Run("project", "show", "shop", "--vault", path));

        Assert.Contains("DATABASE_URL", _cli.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_cli.Prompt.PromptsSeen, prompt => prompt.Contains("Upgrade now?", StringComparison.Ordinal));
        Assert.Equal(before, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
    }

    private int Run(params string[] args)
    {
        // An option after `--` is an argument.
        var end = Array.IndexOf(args, "--");
        string[] line = end < 0 ? [.. args, "--vault", _cli.VaultPath] : [.. args[..end], "--vault", _cli.VaultPath, .. args[end..]];
        return CliApp.Run(line, _cli.NewContext(shareTransport: _server));
    }

    private void Clear()
    {
        _cli.ResetOutput();
        _cli.Prompt.PromptsSeen.Clear();
        _cli.Prompt.SecretPrompts.Clear();
    }
}
