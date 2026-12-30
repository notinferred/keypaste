#pragma warning disable RS0030 // Opening a share link: the CLI's route to the share service.
using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste share open</c>: a share link received, opened and decrypted on this computer, then printed under
/// <c>--reveal</c>, added to a vault as a new item under <c>--add</c>, or both.
/// </summary>
/// <remarks>
/// Opening spends one of the link's views, so a command that would show nothing is refused before the service is asked,
/// <c>--add</c> unlocks the vault first, or reaches the app that has it open, so a mistyped password or an app that does not
/// answer spends no view, and the opens left are said and agreed to, or <c>--yes</c> given, before one is spent. The service sends the passphrase check only with the envelope (THREATS
/// T-33), so the passphrase is asked for after the open, and a mistyped one is asked again without another view. Needs no
/// keypaste account; signed in, it opens as that account, so the sender's receipt names who opened it, and says so before
/// a view is spent.
/// </remarks>
internal static class ShareOpenCommand
{
    private static readonly Argument<string> _link = Syntax.Operand("link", "the share link, https://share.keypaste.com/#…");
    private static readonly Option<bool> _reveal = Syntax.Flag("--reveal", "print what the link holds");
    private static readonly Option<bool> _add = Syntax.Flag("--add", "add it to the vault as a new item");
    private static readonly Option<string> _title = Syntax.Value("--title", "title", "the new item's title under --add, the shared title by default");
    private static readonly Option<string> _from = Syntax.Value("--from", "host", "agree to fetch a link made on a host other than keypaste.com");

    // How long reaching the app holding the vault may take before the command says it did not answer.
    private static readonly TimeSpan _attachBound = TimeSpan.FromSeconds(10);

    // A person mistyping a long passphrase gets a few goes at the envelope already fetched; a script's one line is read once.
    private const int _passphraseTries = 3;

    internal static CliVerb Command { get; } = new(
        "open",
        "open a share link sent to you\n\n"
            + "decrypts it on this machine and spends one of its views, so say what to do with it: --reveal prints it, --add "
            + "puts it in your vault as a new item. it says how many opens are left and asks before using one; --yes skips the "
            + "question, which a piped run must pass. signed in to a keypaste account, it opens as you, so its sender sees who "
            + "opened it and when, and says so first. a passphrase is asked for once the link is open, and a mistyped one can be "
            + "typed again without using another view.",
        (line, context) => Run(line, context))
    {
        _link, _reveal, _add, _title, _from, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Run(ParseResult line, CliContext context)
    {
        var reveal = line.GetValue(_reveal);
        var add = line.GetValue(_add);
        var title = line.GetValue(_title);

        if (!ShareAddress.TryRead(line.GetValue(_link)!, out var address))
        {
            return Refuse(context, ShareAddress.IsNewer(line.GetValue(_link)!) ? ShareAddress.NewerRule : ShareAddress.LinkRule, ExitCode.UsageError);
        }

        // Another host is asked only by name: a link alone could make keypaste reach anywhere and show what it serves.
        if (address.IsElsewhere && !string.Equals(line.GetValue(_from), address.Endpoint.Authority, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(context, $"this link was made on {address.Endpoint.Authority}, not keypaste.com; pass --from {address.Endpoint.Authority} if you trust it", ExitCode.UsageError);
        }

        if (!reveal && !add)
        {
            return Refuse(context, "opening spends one of the link's views; pass --reveal to print it, --add to put it in your vault, or both", ExitCode.UsageError);
        }

        if (line.GetValue(CliOptions.Json) && !reveal)
        {
            return Refuse(context, "--json prints the values, so it takes --reveal", ExitCode.UsageError);
        }

        if (title is not null && !add)
        {
            return Refuse(context, "--title names the item --add makes", ExitCode.UsageError);
        }

        // Spending a view is not something to have answered by whatever the next line of stdin happens to be.
        if (!line.GetValue(CliOptions.Yes) && !context.Prompt.IsInteractive)
        {
            return Refuse(context, "opening spends one of the link's views; pass --yes when stdin is not a terminal", ExitCode.UsageError);
        }

        if (OnlineTerms.Offline(context) is { } offline)
        {
            return Refuse(context, offline, OnlineTerms.ExitOf(offline));
        }

        using var handler = context.NewServiceTransport();
        return Open(line, context, handler, address, reveal, add, title);
    }

    private static int Open(ParseResult line, CliContext context, HttpMessageHandler handler, ShareAddress address, bool reveal, bool add, string? title)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var opener = new ShareOpener(new ShareClient(handler, address.Endpoint), new AccountStore(home));
        var assumeYes = line.GetValue(CliOptions.Yes);

        if (!add)
        {
            return Opened(context, opener, address, assumeYes, opened => Show(line, context, address, opened, null));
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Refuse(context, locateError, ExitCode.UsageError);
        }

        return VaultSession.OpenHeld(
            path,
            line,
            context,
            vault => Opened(context, opener, address, assumeYes, opened =>
        {
            ShareReceived received;
            try
            {
                received = ShareReceipt.AddItem(vault, opened.Payload!, title ?? ShareReceipt.FreeTitle(vault, opened.Payload!.Title), opened.SharedBy);
                vault.Save();
            }
            catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException)
            {
                // The view is spent, so what it held still reaches the person who asked for it.
                if (reveal)
                {
                    Show(line, context, address, opened, null);
                }

                return Refuse(context, $"the link opened, but the item could not be added ({ex.Message}){(reveal ? string.Empty : "; open it again with --reveal while it has views left")}", ExitCode.InternalError);
            }

            return Show(line, context, address, opened, received, reveal);
        }),
            (holder, refusal) => AddThroughHolder(line, context, opener, address, assumeYes, reveal, title, path, holder, refusal));
    }

    /// <summary>
    /// While the app has the vault open: reaches it before the link is opened, so a vault nothing answers for spends no view,
    /// then opens the link here and sends what it held to the app as a new item on the same connection, which the app asks
    /// about and saves.
    /// </summary>
    private static int AddThroughHolder(
        ParseResult line, CliContext context, ShareOpener opener, ShareAddress address, bool assumeYes, bool reveal, string? title, string path, VaultOwner holder, string refusal)
    {
        if (!SessionPipe.TryResolve(line, path, context, out var pipe, out var pipeError))
        {
            return Refuse(context, pipeError, ExitCode.UsageError);
        }

        return AddThroughHolderAsync(line, context, opener, address, assumeYes, reveal, title, path, pipe, holder, refusal).GetAwaiter().GetResult();
    }

    private static async Task<int> AddThroughHolderAsync(
        ParseResult line, CliContext context, ShareOpener opener, ShareAddress address, bool assumeYes, bool reveal, string? title, string path, string pipe, VaultOwner holder, string refusal)
    {
        SessionAttachment attachment;

        using (var attaching = new CancellationTokenSource(_attachBound))
        {
            attachment = await SessionPipe.AttachAsync(pipe, path, context, attaching.Token);
        }

        await using (attachment)
        {
            if (attachment is not { Client: { } client, Session: { } session })
            {
                context.Refuse($"keypaste: {attachment.Refusal ?? refusal}");
                return ExitCode.InternalError;
            }

            // Asked before the link is opened, so an app that can't take the item leaves no view spent for nothing.
            if (!attachment.Takes(ApproverWire.ActionWord(EditAction.AddShared)))
            {
                return Refuse(context, OwnerEdit.OlderAppForShares, ExitCode.UsageError);
            }

            context.Stderr.WriteLine($"keypaste share open: {holder.Describe()} has this vault open; it will ask you to allow adding the item, and no master password is needed.");

            return Opened(context, opener, address, assumeYes, opened =>
            {
                var added = false;
                var request = new EditRequest(new AddSharedItem(title, opened.Payload!, opened.SharedBy)) { Vault = path, Session = session };
                var exit = OwnerEdit.SendEditAsync(client, request, context, holder, "share open", (done, asked) =>
                {
                    added = true;
                    return Show(line, asked, address, opened, new ShareReceived(done.Entry ?? new EntryName(string.Empty, done.Item), done.Names), reveal);
                }).GetAwaiter().GetResult();

                if (added)
                {
                    return exit;
                }

                // The view is spent, so what it held still reaches the person who asked for it.
                if (reveal)
                {
                    Show(line, context, address, opened, null);
                }
                else
                {
                    context.Stderr.WriteLine("keypaste share open: the link opened, but the item was not added; open it again with --reveal while it has views left");
                }

                return exit;
            });
        }
    }

    /// <summary>
    /// Asks whether the link opens and says how many opens are left, asks before spending one, opens it, asks for its
    /// passphrase where it needs one, and hands it on.
    /// </summary>
    private static int Opened(CliContext context, ShareOpener opener, ShareAddress address, bool assumeYes, Func<ShareOpened, int> then)
    {
        var peek = opener.PeekAsync(address, CancellationToken.None).GetAwaiter().GetResult();
        if (peek.End is ShareOpenEnd.Gone or ShareOpenEnd.Failed)
        {
            return Refuse(context, peek.Message, peek.End == ShareOpenEnd.Gone ? ExitCode.NotFound : ExitCode.InternalError);
        }

        context.Stderr.WriteLine($"  {OpensLeft(peek.ViewsLeft ?? 1)}; opening it uses one");

        // The sender's receipt names whoever opened it and when, so a person signed in is told before the open carries their account.
        if (peek.OpensAs is { } account)
        {
            context.Stderr.WriteLine($"  opening tells its sender you received it as {Clean(account.Email)}, and when");
        }

        if (!assumeYes && !EditLines.Confirmed(context.Prompt.ReadLine("Open it? [y/N] ")))
        {
            context.Refuse("Cancelled. No view was used.");
            return ExitCode.Refused;
        }

        // A link keypaste 1.0.0 made still has its check in the free check, so its passphrase is asked for and checked first.
        using var early = peek.End == ShareOpenEnd.NeedsPassphrase ? context.Prompt.ReadSecret("Passphrase: ") : null;
        if (peek.End == ShareOpenEnd.NeedsPassphrase && early is not { Length: > 0 })
        {
            return Refuse(context, "this link needs the passphrase its sender gave you; no view was used", ExitCode.AuthFailed);
        }

        var typed = early is null ? [] : early.Value.ToArray();
        ShareOpened opened;
        try
        {
            // Only the account the person was just told of goes with the open, so it never names someone they were not told it would.
            opened = opener.OpenAsync(address, typed, peek.OpensAs, CancellationToken.None).GetAwaiter().GetResult();
        }
        finally
        {
            Array.Clear(typed);
        }

        for (var tries = 0; opened is { End: ShareOpenEnd.NeedsPassphrase or ShareOpenEnd.WrongPassphrase, Held: { } held }; tries++)
        {
            var spent = opened.ViewsLeft is 0 ? "opening it used its last view, so the link won't open again" : "opening it used one of its views";
            if (tries >= _passphraseTries || (tries > 0 && !context.Prompt.IsInteractive))
            {
                return Refuse(context, $"that passphrase does not open this link; {spent}", ExitCode.AuthFailed);
            }

            if (opened.End == ShareOpenEnd.WrongPassphrase)
            {
                context.Stderr.WriteLine($"keypaste share open: {opened.Message}");
            }

            using var passphrase = context.Prompt.ReadSecret("Passphrase: ");
            if (passphrase is not { Length: > 0 })
            {
                return Refuse(context, $"this link needs the passphrase its sender gave you; {spent}", ExitCode.AuthFailed);
            }

            opened = ShareOpener.Unseal(held, passphrase.Value);
        }

        return opened.End switch
        {
            ShareOpenEnd.Opened => then(opened),
            ShareOpenEnd.Gone => Refuse(context, opened.Message, ExitCode.NotFound),
            ShareOpenEnd.SignInExpired => Refuse(context, opened.Message, ExitCode.UsageError),
            ShareOpenEnd.WrongPassphrase or ShareOpenEnd.NeedsPassphrase => Refuse(context, opened.Message, ExitCode.AuthFailed),
            _ => Refuse(context, opened.Message, ExitCode.InternalError),
        };
    }

    private static string OpensLeft(int views) => views == 1 ? "this link opens once more" : $"this link opens {views} more times";

    private static int Show(ParseResult line, CliContext context, ShareAddress address, ShareOpened opened, ShareReceived? received, bool reveal = true)
    {
        var payload = opened.Payload!;
        var dot = ConsoleMarks.For(context.Stderr, Mark.Dot);
        var left = opened.ViewsLeft is { } views ? $" {dot} {(views == 1 ? "1 view" : $"{views} views")} left" : string.Empty;
        var via = address.IsElsewhere ? $" {dot} via {address.Endpoint.Authority}" : string.Empty;
        var done = context.ConsoleStyle.Glyph(context.Stderr, Mark.Done);

        context.Stderr.WriteLine($"  {done} opened {Clean(payload.Title)}{left}{via}");
        if (opened.SharedBy is { } sender)
        {
            context.Stderr.WriteLine($"  from {Clean(sender)}");
        }

        if (received is not null)
        {
            context.Stderr.WriteLine($"  {done} added as {EntryNameSanitizer.SanitizePath(received.Name.Title).Text}");
            foreach (var skipped in received.Skipped)
            {
                context.Stderr.WriteLine($"  left out {Clean(skipped)}, a field keypaste does not write");
            }
        }

        if (!reveal)
        {
            return ExitCode.Success;
        }

        if (line.GetValue(CliOptions.Json))
        {
            CliJson.WriteArray(context.Stdout, payload.Fields, (json, field) =>
            {
                json.WriteString("title", payload.Title);
                json.WriteString("shared_by", opened.SharedBy);
                json.WriteString("name", field.Name);
                json.WriteString("value", field.Value);
                json.WriteString("type", FieldTypes.Token(field.Type));
                json.WriteString("release", FieldTypes.ReleaseToken(FieldTypes.Of(field.Type).Release));
            });
            return ExitCode.Success;
        }

        var width = payload.Fields.Select(field => Clean(field.Name).Length).DefaultIfEmpty(0).Max();
        foreach (var field in payload.Fields)
        {
            // The sender wrote these, so a value that could steer the terminal is not printed as text.
            if (field.Value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            {
                context.Stdout.WriteLine($"  {Clean(field.Name).PadRight(width)}  (holds control characters; print it with --json)");
                continue;
            }

            var lines = field.Value.Split('\n');
            context.Stdout.WriteLine($"  {Clean(field.Name).PadRight(width)}  {lines[0].TrimEnd('\r')}");
            foreach (var more in lines.Skip(1))
            {
                context.Stdout.WriteLine($"  {new string(' ', width)}  {more.TrimEnd('\r')}");
            }
        }

        return ExitCode.Success;
    }

    private static string Clean(string text) => EntryNameSanitizer.SanitizeProse(text).Text;

    private static int Refuse(CliContext context, string message, int exit)
    {
        context.Stderr.WriteLine($"keypaste share open: {message}");
        return exit;
    }
}
