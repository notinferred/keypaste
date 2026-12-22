using Keypaste.Core.Ipc;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>Settings shows the line that adds keypaste's shell hook to the shell this person uses, and the file it goes in.</summary>
[Trait("Level", "Unit")]
public sealed class ShellHookLineTests
{
    [Theory]
    [InlineData("/bin/zsh", "Zsh")]
    [InlineData("/usr/local/bin/bash", "Bash")]
    [InlineData("/opt/homebrew/bin/fish", "Fish")]
    [InlineData("/usr/local/bin/pwsh", "PowerShell")]
    public void The_shell_is_the_one_SHELL_names(string shell, string expected) =>
        Assert.Equal(expected, ShellHookLine.Current(shell, windows: false).ToString());

    [Fact]
    public void Windows_takes_PowerShell_and_an_unknown_shell_the_platforms_own()
    {
        Assert.Equal(ShellKind.PowerShell, ShellHookLine.Current("/usr/bin/bash", windows: true));
        Assert.Equal(OperatingSystem.IsMacOS() ? ShellKind.Zsh : ShellKind.Bash, ShellHookLine.Current(null, windows: false));
        Assert.Equal(OperatingSystem.IsMacOS() ? ShellKind.Zsh : ShellKind.Bash, ShellHookLine.Current("/bin/tcsh", windows: false));
    }

    [Theory]
    [InlineData("Zsh", "eval \"$(keypaste hook init zsh)\"", "~/.zshrc")]
    [InlineData("Bash", "eval \"$(keypaste hook init bash)\"", "~/.bashrc")]
    [InlineData("Fish", "keypaste hook init fish | source", "~/.config/fish/config.fish")]
    [InlineData("PowerShell", "keypaste hook init pwsh | Out-String | Invoke-Expression", "$PROFILE")]
    public void Each_shell_gets_its_line_and_its_file(string name, string line, string file)
    {
        var shell = Enum.Parse<ShellKind>(name);
        Assert.Equal(line, ShellHookLine.For(shell));
        Assert.Equal(file, ShellHookLine.File(shell));
    }
}
