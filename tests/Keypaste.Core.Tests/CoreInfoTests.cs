using Xunit;

namespace Keypaste.Core.Tests;

[Trait("Level", "Unit")]
public sealed class CoreInfoTests
{
    [Fact]
    public void Version_IsNotThePlaceholder()
    {
        Assert.NotEqual("0.0.0-unknown", CoreInfo.Version);
    }

    [Fact]
    public void Version_CarriesNoBuildMetadata()
    {
        Assert.DoesNotContain("+", CoreInfo.Version, StringComparison.Ordinal);
    }

    /// <summary>A copy built outside a checkout records no commit, and then keypaste names none.</summary>
    [Theory]
    [InlineData("1.1.0+a3f9c21d0e4b5a69788796a5b4c3d2e1f0a9b8c7", "a3f9c21")]
    [InlineData("1.1.0-rc.1+a3f9c21d0e4b5a69788796a5b4c3d2e1f0a9b8c7", "a3f9c21")]
    [InlineData("1.1.0", null)]
    [InlineData("1.1.0+local", null)]
    [InlineData("1.1.0+", null)]
    [InlineData(null, null)]
    public void The_commit_is_the_first_seven_characters_the_build_recorded(string? informational, string? commit) =>
        Assert.Equal(commit, CoreInfo.ReadCommit(informational));
}
