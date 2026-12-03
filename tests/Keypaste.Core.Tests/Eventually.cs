using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Waits for a condition nothing announces, failing the test with a message if it does not hold in time.</summary>
internal static class Eventually
{
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(10);

    /// <summary>Returns once <paramref name="condition"/> holds; fails with <paramref name="message"/> after <paramref name="timeout"/>.</summary>
    internal static void Holds(Func<bool> condition, TimeSpan timeout, string message)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, message);
            TestContext.Current.CancellationToken.WaitHandle.WaitOne(_poll);
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Returns once <paramref name="condition"/> holds; fails with <paramref name="message"/> after <paramref name="timeout"/>.</summary>
    internal static async Task HoldsAsync(Func<bool> condition, TimeSpan timeout, string message)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, message);
            await Task.Delay(_poll, TestContext.Current.CancellationToken);
        }
    }
}
