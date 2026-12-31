using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Home;
using Keypaste.Messages.Ipc;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A pipe whose socket this system cannot hold is named with the reason, a vault's own fits, and its name never changes.</summary>
[Trait("Level", "Unit")]
public sealed class ApproverEndpointTests
{
    [Fact]
    public void A_socket_path_too_long_for_this_system_says_TMPDIR_is_why()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a Windows pipe name is not a file path");

        var problem = ApproverEndpoint.SocketPathProblem(new string('k', ApproverEndpoint.MaximumLength));

        Assert.NotNull(problem);
        Assert.Contains(Path.GetTempPath(), problem, StringComparison.Ordinal);
        Assert.Contains("TMPDIR", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789abcdef0")]
    [InlineData("0123456789ABCDEF")]
    [InlineData("0123456789abcdeg")]
    [InlineData("0123456789abcd/f")]
    public void A_vault_key_must_be_sixteen_lowercase_hex_digits(string key)
    {
        Assert.Throws<ArgumentException>("vaultKey", () => ApproverEndpoint.Resolve(null, null, key));
        Assert.Throws<ArgumentException>("vaultKey", () => ApproverEndpoint.Resolve("explicit", null, key));
    }

    [Fact]
    public void A_vaults_own_pipe_fits_under_the_usual_temporary_folder()
    {
        var home = Path.Combine(Path.GetTempPath(), "keypaste-endpoint");
        var pipe = ApproverEndpoint.Resolve(null, null, VaultIdentity.Of(home, Path.Combine(home, "vault.kdbx")).Key)!;

        Assert.Null(ApproverEndpoint.SocketPathProblem(pipe));
    }

    [Fact]
    public void A_vaults_pipe_name_is_its_prefix_and_the_digest_of_user_home_and_vault()
    {
        // Spelled out here rather than through VaultIdentity, so a change to how the name is made fails: an app and a requester of different versions must meet on one pipe.
        var home = PathIdentity.Canonical(Path.Combine(Path.GetTempPath(), "keypaste-pipe-name", "home"));
        var vault = PathIdentity.Canonical(Path.Combine(Path.GetTempPath(), "keypaste-pipe-name", "Vault.kdbx"));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Folded(string path) => OperatingSystem.IsLinux() ? path : InvariantUpper.Of(path);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(profile + "\n" + Folded(home) + "\n" + Folded(vault)));

        var pipe = ApproverEndpoint.Resolve(null, null, VaultIdentity.Of(home, vault).Key);

        Assert.Equal("keypaste-vault-" + Convert.ToHexStringLower(digest.AsSpan(0, 8)), pipe);
    }
}
