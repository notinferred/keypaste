using System.Security.Cryptography;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The project commands that only read names, <c>ls</c>, <c>show</c> and <c>diff</c>, take them from the app that has the vault open, when it
/// can tell the terminal is the person's, and otherwise open the vault with the master password.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectNamesFromTheAppTests : IDisposable
{
    private const string _master = "names-from-the-app-master-pw";
    private const string _value = "sk_live_names_from_the_app_sentinel";

    private readonly CliHarness _harness = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public ProjectNamesFromTheAppTests()
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "dev", "TOKEN", _value);
            vault.Save();
        }

        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Interactive = true;
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
    }

    public void Dispose() => _harness.Dispose();

    private UnlockedOwner Owner(ApprovalAnswer answer) => UnlockedOwner.Start(_harness, _pipe, _master, answer);

    /// <summary>The vault's claim, taken as the app takes it when it unlocks.</summary>
    private VaultClaim Hold(OwnerKind holder)
    {
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, holder, out var claim, out var refusal), refusal);
        return claim;
    }

    [Fact]
    public async Task The_project_verbs_that_read_names_open_the_vault_here_when_the_app_cannot_tell_whose_terminal_asks()
    {
        await using var owner = Owner(ApprovalAnswer.Denied);
        owner.Peer = () => null;
        _harness.Prompt.Enqueue(_master);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, _harness.Run("project", "ls", "--vault", _harness.VaultPath));
        }

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Contains("a terminal it can tell is yours", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("dev", _harness.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("project ls", "dev")]
    [InlineData("project show dev", "TOKEN")]
    [InlineData("project diff dev", "has only the dev stage")]
    public async Task With_the_app_open_the_project_verbs_that_read_names_ask_it_and_need_no_password(string verb, string shown)
    {
        await using var owner = Owner(ApprovalAnswer.Denied);
        owner.Peer = () => PeerLineage.Read(500, "/usr/local/bin/keypaste", new Terminal(), _ => true);

        using (Hold(OwnerKind.DesktopApp))
        {
            _harness.AssertExit(0, _harness.Run([.. verb.Split(' '), "--vault", _harness.VaultPath]));
        }

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Contains(shown, _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    private sealed class Terminal : IProcessTree
    {
        public ProcessFacts? Of(int pid) => pid switch
        {
            500 => new(500, "/usr/local/bin/keypaste", 400, 300),
            400 => new(400, "/bin/zsh", 200, 200),
            200 => new(200, "/Applications/iTerm.app/Contents/MacOS/iTerm2", 1, 100),
            _ => null,
        };
    }
}
