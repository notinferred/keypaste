using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Xunit;

namespace Keypaste.Core.Tests.Linking;

/// <summary>A Linux package that puts <c>keypaste</c> in <c>/usr/bin</c> gets no link of the app's own, which its removal would leave pointing nowhere.</summary>
[Trait("Level", "Unit")]
public sealed class CliLinksTests
{
    [Theory]
    [InlineData(InstalledBy.Apt)]
    [InlineData(InstalledBy.Dnf)]
    public void Apt_and_dnf_put_the_command_on_PATH_themselves(InstalledBy by) => Assert.True(CliLinks.PackageProvidesCommand(by));

    [Theory]
    [InlineData(InstalledBy.App)]
    [InlineData(InstalledBy.Archive)]
    [InlineData(InstalledBy.Homebrew)]
    [InlineData(InstalledBy.Unknown)]
    public void Every_other_copy_keeps_its_link(InstalledBy by) => Assert.False(CliLinks.PackageProvidesCommand(by));
}
