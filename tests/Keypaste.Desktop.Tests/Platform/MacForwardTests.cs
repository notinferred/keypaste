using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>A copy run from no app bundle has nothing for macOS to open: asked for its folder, macOS would show that in Finder.</summary>
[Trait("Level", "Unit")]
public sealed class MacForwardTests
{
    [Fact]
    public void A_program_outside_an_app_bundle_asks_macOS_for_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only macOS has it");
        Assert.False(MacForward.Come(() => { }));
    }
}
