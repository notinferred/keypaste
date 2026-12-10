using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Waits for a condition nothing announces, failing the test with a message if it does not hold in time.</summary>
internal static class Eventually
{
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(10);

    /// <summary>Returns once <paramref name="condition"/> holds; fails with <paramref name="message"/> after <paramref name="timeout"/>.</summary>
    internal static void Holds(Func<bool> condition, TimeSpan timeout, string message) => Holds(condition, timeout, () => message);

    /// <summary>As <see cref="Holds(Func{bool}, TimeSpan, string)"/>, with a message written when it fails, for one that reports what happened meanwhile.</summary>
    internal static void Holds(Func<bool> condition, TimeSpan timeout, Func<string> message)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail(message());
            }

            TestContext.Current.CancellationToken.WaitHandle.WaitOne(_poll);
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Returns once <paramref name="condition"/> holds; fails with <paramref name="message"/> after <paramref name="timeout"/>.</summary>
    internal static Task HoldsAsync(Func<bool> condition, TimeSpan timeout, string message) => HoldsAsync(condition, timeout, () => message);

    /// <summary>As <see cref="HoldsAsync(Func{bool}, TimeSpan, string)"/>, with a message written when it fails, for one that reports what happened meanwhile.</summary>
    internal static Task HoldsAsync(Func<bool> condition, TimeSpan timeout, Func<string> message) =>
        HoldsAsync(() => Task.FromResult(condition()), timeout, message);

    /// <summary>As <see cref="HoldsAsync(Func{bool}, TimeSpan, string)"/>, for a condition that is read by awaiting, such as the clipboard.</summary>
    internal static Task HoldsAsync(Func<Task<bool>> condition, TimeSpan timeout, string message) => HoldsAsync(condition, timeout, () => message);

    private static async Task HoldsAsync(Func<Task<bool>> condition, TimeSpan timeout, Func<string> message)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail(message());
            }

            await Task.Delay(_poll, TestContext.Current.CancellationToken);
        }
    }
}
