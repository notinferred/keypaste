namespace Keypaste.Desktop.Notifications;

/// <summary>
/// Asks the person to allow notifications, where the system wants that and they have not answered, once keypaste has one to post
/// and no card is up for the system's dialog to land beside.
/// </summary>
/// <param name="notifications">The platform's notifications.</param>
/// <param name="cardIsUp">Whether a request or an unlock card waits for the person. Read on the UI thread.</param>
/// <param name="clock">The clock looks for the card's end are timed on.</param>
/// <param name="post">Runs an action on the UI thread.</param>
internal sealed class PermissionAsk(ISystemNotifications notifications, Func<bool> cardIsUp, TimeProvider clock, Action<Action> post)
{
    /// <summary>How long after a look that found a card up the next one is.</summary>
    internal static readonly TimeSpan LooksAgain = TimeSpan.FromSeconds(1);

    /// <summary>Returns once the person has answered, whatever they said, or at once where nothing need be asked.</summary>
    /// <param name="isWanted">Whether the notice still waits to be posted; once it does not, nothing is asked.</param>
    internal async Task AnsweredAsync(Func<bool> isWanted)
    {
        if (!await notifications.NeedsPermissionAsync().ConfigureAwait(false))
        {
            return;
        }

        while (isWanted())
        {
            if (await AskUnlessCardIsUpAsync().ConfigureAwait(false) is { } answered)
            {
                await answered.ConfigureAwait(false);
                return;
            }

            await Task.Delay(LooksAgain, clock).ConfigureAwait(false);
        }
    }

    // Looked and asked in one turn of the UI thread, so no card comes up between the two.
    private Task<Task?> AskUnlessCardIsUpAsync()
    {
        var asked = new TaskCompletionSource<Task?>(TaskCreationOptions.RunContinuationsAsynchronously);

        post(() =>
        {
            try
            {
                asked.SetResult(cardIsUp() ? null : notifications.AskPermissionAsync());
            }
            catch (Exception e)
            {
                asked.SetException(e);
            }
        });

        return asked.Task;
    }
}
