using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>Each exit code keeps its number, since scripts branch on the number and a rename must not move one.</summary>
[Trait("Level", "Unit")]
public sealed class ExitCodeTests
{
    [Fact]
    public void Every_exit_code_keeps_its_number()
    {
        Assert.Equal(0, ExitCode.Success);
        Assert.Equal(1, ExitCode.UsageError);
        Assert.Equal(2, ExitCode.InternalError);
        Assert.Equal(3, ExitCode.NotFound);
        Assert.Equal(4, ExitCode.AuthFailed);
        Assert.Equal(5, ExitCode.TamperDetected);
        Assert.Equal(6, ExitCode.ClientsRefused);
        Assert.Equal(7, ExitCode.NeedsFixing);
        Assert.Equal(8, ExitCode.Refused);
        Assert.Equal(9, ExitCode.ToolsLeft);
        Assert.Equal(126, ExitCode.CommandNotExecutable);
        Assert.Equal(127, ExitCode.CommandNotFound);
        Assert.Equal(130, ExitCode.Interrupted);
    }
}
