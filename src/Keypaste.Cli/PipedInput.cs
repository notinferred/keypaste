namespace Keypaste.Cli;

/// <summary>
/// The one rule for input a verb was piped but does not read: it is refused before anything is written, so a value of several
/// lines is never saved as its first, and a master password piped to a verb that asks for none is never taken for a value.
/// </summary>
/// <remarks>
/// Which line is which is never guessed: a wrong guess would store the master password in an item. <c>keypaste run</c> never
/// asks this, because the rest of its input belongs to the command it starts.
/// </remarks>
internal static class PipedInput
{
    /// <summary>How long a pipe may stay open and silent before it counts as holding nothing more.</summary>
    private static readonly TimeSpan _silence = TimeSpan.FromSeconds(2);

    /// <summary>Refuses input beyond what the verb read, with the vault opened here, before the verb writes.</summary>
    /// <param name="context">Where input comes from and the refusal goes.</param>
    /// <param name="verb">The verb, as a person types it after <c>keypaste</c>.</param>
    /// <param name="instead">What to do instead, as a sentence.</param>
    /// <returns>Whether it was refused, which exits <see cref="ExitCode.UsageError"/>.</returns>
    internal static bool RefusesMore(CliContext context, string verb, string instead) =>
        RefusesMoreAsync(context, verb, "nothing was saved", instead).GetAwaiter().GetResult();

    /// <summary>Refuses input beyond what the verb read, before the verb writes or sends anything.</summary>
    /// <param name="context">Where input comes from and the refusal goes.</param>
    /// <param name="verb">The verb, as a person types it after <c>keypaste</c>.</param>
    /// <param name="nothing">What was not done, such as <c>nothing was sent</c>.</param>
    /// <param name="instead">What to do instead, as a sentence.</param>
    /// <returns>Whether it was refused, which exits <see cref="ExitCode.UsageError"/>.</returns>
    internal static async Task<bool> RefusesMoreAsync(CliContext context, string verb, string nothing, string instead)
    {
        if (!await HoldsMoreAsync(context))
        {
            return false;
        }

        context.Refuse($"keypaste {verb}: stdin held more lines than this command reads; {nothing}. {instead}");
        return true;
    }

    private static async Task<bool> HoldsMoreAsync(CliContext context)
    {
        if (context.Prompt.IsInteractive)
        {
            return false;
        }

        var reading = Task.Run(context.Prompt.HoldsMore);

        try
        {
            return await reading.WaitAsync(_silence);
        }
        // Only the wait's own timeout means no more input; a TimeoutException the read threw is the read's failure.
        catch (TimeoutException timeout) when (!ReferenceEquals(timeout, reading.Exception?.InnerException))
        {
            return false;
        }
    }
}
