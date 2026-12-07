using System.Diagnostics;
using Keypaste.Core.Launch;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Telling the app about a run's child never changes the run (D.19): whatever the telling throws, its end still settles.</summary>
[Trait("Level", "Process")]
public sealed class RunListingTests
{
    [Fact]
    public async Task A_telling_that_throws_leaves_the_run_to_settle()
    {
        using var child = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "ping.exe" : "/bin/sleep", OperatingSystem.IsWindows() ? ["-n", "30", "127.0.0.1"] : ["30"])
        {
            UseShellExecute = false,
            RedirectStandardOutput = OperatingSystem.IsWindows(),
        })!;

        try
        {
            using var listing = new RunListing(
                (_, _) => throw new InvalidOperationException("the app went away"),
                (_, _) => Task.FromException(new InvalidOperationException("the app went away")),
                joinsJob: false);

            listing.Started(child);
            listing.Ended();

            await listing.Settled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(listing.Settled.IsCompletedSuccessfully);
        }
        finally
        {
            child.Kill();
        }
    }
}
