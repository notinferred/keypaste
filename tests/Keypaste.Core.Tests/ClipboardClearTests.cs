using Keypaste.Core.Clipboard;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The rule for clearing a secret keypaste copied, which the terminal and the app both follow.</summary>
[Trait("Level", "Unit")]
public sealed class ClipboardClearTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    // The branch a reader takes to be the other way round: a secret left behind can't be taken back.
    [InlineData(null, true)]
    public void Only_a_copy_known_to_be_somebody_elses_is_left(bool? stillOurs, bool cleared) =>
        Assert.Equal(cleared, ClipboardClear.Should(stillOurs));

    [Fact]
    public void The_default_window_is_fifteen_seconds() =>
        Assert.Equal(TimeSpan.FromSeconds(15), ClipboardClear.DefaultWindow);
}
