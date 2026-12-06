#pragma warning disable RS0030 // account's sign-in: the CLI's route to the account service.
using System.CommandLine;
using System.Globalization;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Account;
using Keypaste.Core.Audit;
using Keypaste.Core.Sharing;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste account</c>: signs this computer in to the free keypaste account that makes share links on keypaste.com,
/// says which it is, signs it out and deletes the account.
/// </summary>
/// <remarks>The sign-in is <c>account.json</c> under keypaste's home, which the app reads too.</remarks>
internal static class AccountCommand
{
    private const string _verb = "account";

    private static readonly Argument<string?> _email = Syntax.Optional("email", "the address to sign in with; asked for when not given");
    private static readonly Option<bool> _everywhere = Syntax.Flag("--everywhere", "sign out every computer signed in to this account");

    internal static CliVerb Command { get; } = new(
        _verb,
        "sign in to the free account share links need\n\n"
            + "links on keypaste.com are made by a keypaste account you sign in to with your email. the account only "
            + "makes links: it reads no vault and holds no key, and opening a link needs none. --endpoint needs no account.",
        Status)
    {
        new CliVerb("login", "email a sign-in link and wait for it", Login) { _email },
        new CliVerb("status", "say which account this computer is signed in to", Status),
        new CliVerb("logout", "sign this computer out", Logout) { _everywhere },
        new CliVerb("delete", "delete the account and stop its share links opening", Delete) { CliOptions.Yes },
    };

    private static int Login(ParseResult line, CliContext context) => Signing(context, signIn =>
    {
        if (signIn.Current is { } current)
        {
            return Refuse(context, $"this computer is signed in as {Shown(current.Email)}; run `keypaste account logout` first", CliApp.ExitUsageError);
        }

        // A keypaste account is one of keypaste's online services, so its terms come before the email is asked for.
        if (OnlineTerms.Refusal(context) is { } refused)
        {
            return Refuse(context, refused, OnlineTerms.ExitOf(refused));
        }

        var email = line.GetValue(_email) ?? context.Prompt.ReadLine("Email: ");
        if (email is null)
        {
            return Refuse(context, "no email address given", CliApp.ExitUsageError);
        }

        var (started, message) = signIn.StartAsync(email, CancellationToken.None).GetAwaiter().GetResult();
        if (started is null)
        {
            return Refuse(context, message, AccountStore.IsEmail(email.Trim()) ? CliApp.ExitInternalError : CliApp.ExitUsageError);
        }

        var style = context.ConsoleStyle;
        var minutes = Math.Max(1, (int)Math.Ceiling((started.ExpiresAt - context.Clock.GetUtcNow()).TotalMinutes));
        context.Stderr.WriteLine($"  open the link we sent to {Shown(email.Trim())} on this computer, and keypaste finishes signing in");
        context.Stderr.WriteLine(style.Paint(context.Stderr, Tone.Muted, string.Create(CultureInfo.InvariantCulture, $"  waiting… (expires in {minutes} minute{(minutes == 1 ? string.Empty : "s")})")));

        using var stop = new CancellationTokenSource();
        SignInOutcome outcome;
        using (context.OnInterrupt(stop.Cancel))
        {
            var waiting = signIn.WaitAsync(started, stop.Token);

            // Where the link opened somewhere without keypaste, its page shows a code, typed here while the wait goes on.
            if (context.Prompt.IsInteractive)
            {
                _ = Task.Run(() => TypeCodes(context, signIn, started, waiting, stop.Token));
            }

            outcome = waiting.GetAwaiter().GetResult();
        }

        if (outcome.End == SignInEnd.Cancelled)
        {
            signIn.Abandon(started);
        }

        return outcome.End switch
        {
            SignInEnd.SignedIn => Done(context, $"signed in as {Shown(outcome.Account!.Email)}"),
            SignInEnd.Expired => Refuse(context, "the link expired, or too many wrong codes were typed, before it was confirmed; run `keypaste account login` again", CliApp.ExitInternalError),
            SignInEnd.Cancelled => Refuse(context, "stopped waiting; nothing was signed in", CliApp.ExitInterrupted),
            _ => Refuse(context, outcome.Message, CliApp.ExitInternalError),
        };
    });

    /// <summary>Reads codes typed while the wait goes on, until one confirms the sign-in, the wait ends or input does.</summary>
    private static async Task TypeCodes(CliContext context, AccountSignIn signIn, LoginStarted started, Task<SignInOutcome> waiting, CancellationToken stop)
    {
        while (!waiting.IsCompleted && !stop.IsCancellationRequested)
        {
            var typed = context.Prompt.ReadLine("  opened it on another computer? type the code its page shows: ");
            if (typed is null || waiting.IsCompleted)
            {
                return;
            }

            if (typed.Trim().Length == 0)
            {
                continue;
            }

            var confirmed = await signIn.ConfirmCodeAsync(started, typed, stop).ConfigureAwait(false);
            switch (confirmed.End)
            {
                // The wait says how it ended: signed in, or expired after the last wrong code.
                case SignInLinkEnd.Confirmed or SignInLinkEnd.SignedIn or SignInLinkEnd.Expired:
                    return;
                default:
                    context.Stderr.WriteLine($"keypaste account: {confirmed.Message}");
                    break;
            }
        }
    }

    private static int Status(ParseResult line, CliContext context) => Signing(context, signIn =>
    {
        var status = signIn.StatusAsync(CancellationToken.None).GetAwaiter().GetResult();
        var dot = context.ConsoleStyle.Glyph(context.Stderr, Mark.Dot);

        if (status.Account is not { } account)
        {
            var ended = status.Message.Length > 0 ? $"{status.Message} {dot} " : string.Empty;
            context.Stderr.WriteLine($"  not signed in {dot} {ended}share links on keypaste.com need `keypaste account login`");
            return CliApp.ExitSuccess;
        }

        var since = TimeZoneInfo.ConvertTime(account.IssuedAt, context.Clock.LocalTimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Done(context, $"signed in as {Shown(account.Email)} {dot} since {since}");

        if (status.Details is null)
        {
            context.Stderr.WriteLine(context.ConsoleStyle.Paint(context.Stderr, Tone.Muted, $"  {status.Message}, so this is what this computer last knew"));
        }

        return CliApp.ExitSuccess;
    });

    private static int Logout(ParseResult line, CliContext context) => Signing(context, signIn =>
    {
        var everywhere = line.GetValue(_everywhere);

        if (signIn.Current is null)
        {
            context.Stderr.WriteLine("  not signed in");
            return CliApp.ExitSuccess;
        }

        var change = signIn.SignOutAsync(everywhere, CancellationToken.None).GetAwaiter().GetResult();
        return change.Ok
            ? Done(context, everywhere ? "signed out of every computer" : "signed out")
            : Refuse(context, change.Message, CliApp.ExitInternalError);
    });

    private static int Delete(ParseResult line, CliContext context) => Signing(context, signIn =>
    {
        var assumeYes = line.GetValue(CliOptions.Yes);

        // Deleting ends every link the account made, so a piped run says so rather than whatever stdin's next line is.
        if (!assumeYes && !context.Prompt.IsInteractive)
        {
            return Refuse(context, "--yes is required when stdin is not a terminal", CliApp.ExitUsageError);
        }

        if (signIn.Current is not { } account)
        {
            return Refuse(context, "this computer is not signed in to a keypaste account", CliApp.ExitUsageError);
        }

        if (!assumeYes && !EditLines.Confirmed(context.Prompt.ReadLine(
                $"Delete the keypaste account {Shown(account.Email)}? Your share links stop opening. Your vaults aren't affected. [y/N] ")))
        {
            context.Stderr.WriteLine("Cancelled.");
            return CliApp.ExitRefused;
        }

        var change = signIn.DeleteAsync(CancellationToken.None).GetAwaiter().GetResult();
        return change.Ok
            ? Done(context, $"deleted the keypaste account {Shown(account.Email)}")
            : Refuse(context, change.Message, CliApp.ExitInternalError);
    });

    /// <summary>Runs a subcommand over the context's transport, or a new one of its own.</summary>
    private static int Signing(CliContext context, Func<AccountSignIn, int> body)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (context.ShareTransport is { } given)
        {
            return body(new AccountSignIn(new AccountClient(given), new AccountStore(home), context.Clock));
        }

        using var handler = ShareClient.CreateTransport();
        return body(new AccountSignIn(new AccountClient(handler), new AccountStore(home), context.Clock));
    }

    private static int Done(CliContext context, string what)
    {
        var style = context.ConsoleStyle;
        context.Stderr.WriteLine($"  {style.Paint(context.Stderr, Tone.Ok, style.Glyph(context.Stderr, Mark.Done))} {what}");
        return CliApp.ExitSuccess;
    }

    private static string Shown(string email) => EntryNameSanitizer.SanitizeProse(email).Text;

    private static int Refuse(CliContext context, string message, int exit)
    {
        context.Stderr.WriteLine($"keypaste {_verb}: {message}");
        return exit;
    }
}
