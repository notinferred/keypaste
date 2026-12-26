using System.Text.Json;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>A real Mac window holds the sheet while it is covered, and no longer.</summary>
/// <remarks>The window is real and never shown (<see cref="UnshownMacWindow"/>), so what the screen shows as it returns stays unseen here.</remarks>
[Trait("Level", "Process")]
public sealed class MacWindowCoverInTheWindowTests
{
    [Fact]
    public async Task A_real_window_holds_the_sheet_while_it_is_covered()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only a Mac has it");

        var layers = JsonSerializer.Deserialize<UnshownMacWindow.Layers>(Assert.Single(await UnshownMacWindow.AskAsync(UnshownMacWindow.Cover, Environment.ProcessPath!)))!;

        Assert.Equal(layers.Before + 1, layers.Covered);
        Assert.Equal(layers.Before, layers.After);
    }
}
