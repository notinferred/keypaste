using System.Text.Json;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>
/// The unlock card is the panel that takes the keyboard on a Mac, in a program that names the macOS SDK the packaged app names, which AppKit
/// changes its windows by.
/// </summary>
/// <remarks>The windows are real and never shown (<see cref="UnshownMacWindow"/>), so who gets the keys stays unseen here.</remarks>
[Trait("Level", "Process")]
public sealed class MacCardPanelTests
{
    [Fact]
    public async Task The_card_alone_is_a_panel_in_a_program_stamped_as_the_app_is()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only a Mac has it");

        var host = await UnshownMacWindow.StampAsync();

        try
        {
            var made = JsonSerializer.Deserialize<UnshownMacWindow.Made>(Assert.Single(await UnshownMacWindow.AskAsync(UnshownMacWindow.Card, host)))!;

            // Only macOS 26 and later observes its windows so; before it the panel alone can be shown.
            if (OperatingSystem.IsMacOSVersionAtLeast(26))
            {
                Assert.True(made.Observed, "AppKit made the windows as it does for an older SDK, so this shows nothing of the packaged app");
            }

            Assert.True(made.CardIsPanel, "the card is no panel, so it never gets the keyboard");
            Assert.False(made.MainIsPanel);
            Assert.False(made.NextIsPanel);
        }
        finally
        {
            File.Delete(host);
        }
    }
}
