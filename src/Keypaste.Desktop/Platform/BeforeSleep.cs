namespace Keypaste.Desktop.Platform;

/// <summary>Finishes what must be done before the computer sleeps, then lets it, or lets it at the limit whatever is left.</summary>
/// <remarks>
/// A system that is not answered sleeps anyway once its own limit passes, so the limit given here is below that one. What is still
/// going then is left to go on: it finishes before the computer is asleep, or once it wakes.
/// </remarks>
internal static class BeforeSleep
{
    /// <param name="work">What to finish, started here, or null for nothing.</param>
    /// <param name="limit">How long the computer may be held for it.</param>
    /// <param name="allow">Lets the computer sleep; called once, whatever became of the work.</param>
    /// <param name="clock">What the limit is measured on, or null for the system's.</param>
    /// <returns>Completes once the computer may sleep.</returns>
    internal static async Task FinishAsync(Func<Task>? work, TimeSpan limit, Action allow, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(allow);

        try
        {
            if (work is not null)
            {
                await work().WaitAsync(limit, clock ?? TimeProvider.System).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally
        {
            allow();
        }
    }
}
