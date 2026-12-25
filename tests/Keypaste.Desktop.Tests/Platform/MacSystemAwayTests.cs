using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>macOS's sleep: the lock comes before the answer that lets the computer sleep, and a question about sleeping locks nothing.</summary>
[Trait("Level", "Unit")]
public sealed class MacSystemAwayTests
{
    [Theory]
    [InlineData(0xE0000280, "locked, allowed")]
    [InlineData(0xE0000270, "allowed")]
    [InlineData(0xE0000300, "")]
    public async Task Sleep_waits_for_the_lock(uint message, string expected)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "IOKit's power notices are macOS's.");
#pragma warning disable CA1416 // The line above skips every other system.
        List<string> did = [];
        using var away = new MacSystemAway("com.keypaste.tests." + Guid.NewGuid().ToString("N"));
        var locking = new TaskCompletionSource();
        away.Sleeping += async () =>
        {
            await locking.Task;
            did.Add("locked");
        };

        var answered = away.AnswerAsync(message, () => did.Add("allowed"));
        Assert.Equal(expected.StartsWith("locked", StringComparison.Ordinal), !answered.IsCompleted);
        locking.SetResult();
        await answered;

        Assert.Equal(expected, string.Join(", ", did));
#pragma warning restore CA1416
    }

    [Fact]
    public void This_Mac_takes_both_registrations_and_gives_them_back()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "IOKit's power notices are macOS's.");
#pragma warning disable CA1416 // The line above skips every other system.
        using var away = new MacSystemAway("com.keypaste.tests." + Guid.NewGuid().ToString("N"));

        away.Start();
        Assert.Equal((true, true), (away.TellsSleep, away.TellsScreenLock));

        away.Dispose();
        Assert.Equal((false, false), (away.TellsSleep, away.TellsScreenLock));
#pragma warning restore CA1416
    }
}
