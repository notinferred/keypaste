using System.Security.Cryptography;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Messages.Ipc;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The project commands that only read names, <c>ls</c>, <c>show</c> and <c>diff</c>, ask for the master password while the app has the
/// vault open too: whoever types them, an agent included, learns no name from the app that the agent's own view would hide.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectNamesFromTheAppTests : IDisposable
{
    private const string _master = "names-from-the-app-master-pw";

    private readonly CliHarness _harness = new();
    private readonly string _pipe = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public ProjectNamesFromTheAppTests()
    {
        _harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            ProjectVariables.Set(vault, "hidden-project", "HIDDEN_TOKEN", "sk_live_names_from_the_app_sentinel");
            ProjectVariables.Set(vault, "hidden-project", "hidden-stage", "HIDDEN_TOKEN", "another");
            vault.Save();
        }

        _harness.Prompt.PromptsSeen.Clear();
        _harness.Prompt.Interactive = true;
        _harness.Environment[ApproverEndpoint.EnvironmentVariable] = _pipe;
        _harness.Environment[KeypasteHome.EnvironmentVariable] = _harness.Directory;
    }

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData("project ls", "hidden-stage")]
    [InlineData("project show hidden-project", "HIDDEN_TOKEN")]
    [InlineData("project diff hidden-project", "hidden-stage")]
    public async Task With_the_app_open_no_name_is_given_without_the_master_password(string verb, string named)
    {
        await using var owner = UnlockedOwner.Start(_harness, _pipe, _master, ApprovalAnswer.ApprovedOnce);
        var home = KeypasteHome.Resolve(_harness.Environment[KeypasteHome.EnvironmentVariable]);
        Assert.True(VaultClaim.TryAcquire(home, _harness.VaultPath, OwnerKind.DesktopApp, out var claim, out var refusal), refusal);
        using var held = claim;
        string[] args = [.. verb.Split(' '), "--vault", _harness.VaultPath];

        _harness.Prompt.Enqueue("not-the-master-password");
        Assert.NotEqual(ExitCode.Success, _harness.Run(args));

        Assert.Equal([CliHarness.MasterPasswordPrompt], _harness.Prompt.PromptsSeen);
        Assert.Empty(_harness.Out);
        Assert.DoesNotContain("hidden-stage", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_TOKEN", _harness.Err, StringComparison.Ordinal);

        _harness.ResetOutput();
        _harness.Prompt.Enqueue(_master);
        _harness.AssertExit(ExitCode.Success, _harness.Run(args));

        Assert.Contains(named, _harness.Out, StringComparison.Ordinal);
        Assert.Equal(0, owner.Channel.EditsAsked);
    }
}
