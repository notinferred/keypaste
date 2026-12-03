using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A pipe whose socket this system cannot hold is named with the reason, and a vault's own fits.</summary>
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

    [Fact]
    public void A_vaults_own_pipe_fits_under_the_usual_temporary_folder()
    {
        var home = Path.Combine(Path.GetTempPath(), "keypaste-endpoint");
        var pipe = ApproverEndpoint.Resolve(null, null, VaultIdentity.Of(home, Path.Combine(home, "vault.kdbx")))!;

        Assert.Null(ApproverEndpoint.SocketPathProblem(pipe));
    }
}
