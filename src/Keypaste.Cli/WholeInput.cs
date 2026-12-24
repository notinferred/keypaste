using Keypaste.Cli.Prompting;
using Keypaste.Core;

namespace Keypaste.Cli;

/// <summary>
/// The one rule for a value typed, pasted or piped to a verb: it is read whole or refused before anything is written, so a value of
/// several lines is never saved as its first, bytes that are no text are never saved as other characters, and a master password
/// piped to a verb that asks for none is never taken for a value.
/// </summary>
/// <remarks>
/// Which line is which is never guessed: a wrong guess would store the master password in an item. <c>keypaste run</c> never
/// asks this, because the rest of its input belongs to the command it starts.
/// </remarks>
internal static class WholeInput
{
    /// <summary>How long a pipe may stay open and silent before it counts as holding nothing more.</summary>
    private static readonly TimeSpan _silence = TimeSpan.FromSeconds(2);

    /// <summary>Reads one line that is about to be saved, such as an item's password or a new master password.</summary>
    /// <param name="context">Where input comes from and the refusal goes.</param>
    /// <param name="verb">The verb, as a person types it after <c>keypaste</c>.</param>
    /// <param name="prompt">Shown to a person at a terminal.</param>
    /// <param name="instead">What to do instead when several lines were pasted, as a sentence.</param>
    /// <param name="value">The value, which the caller disposes, or null when none was given.</param>
    /// <returns>False when it was refused, which exits <see cref="ExitCode.UsageError"/>.</returns>
    internal static bool TryRead(CliContext context, string verb, string prompt, string instead, out SecretBuffer? value)
    {
        value = context.Prompt.ReadNewSecret(prompt, out var problem);

        switch (problem)
        {
            case SecretProblem.SeveralLines:
                context.Refuse($"keypaste {verb}: more lines were pasted than this prompt reads; nothing was saved. {instead}");
                return false;

            case SecretProblem.NotUtf8:
                context.Refuse($"keypaste {verb}: stdin is not UTF-8 text; nothing was saved. Pipe it as UTF-8.");
                return false;

            default:
                return true;
        }
    }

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
