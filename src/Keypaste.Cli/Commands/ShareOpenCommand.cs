#pragma warning disable RS0030 // Opening a share link: the CLI's route to the share service.
using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Sharing;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste share open</c>: a share link received, opened and decrypted on this computer, then printed under
/// <c>--reveal</c>, added to a vault as a new item under <c>--add</c>, or both.
/// </summary>
/// <remarks>
/// Opening spends one of the link's views, so a command that would show nothing is refused before the service is asked, and
/// <c>--add</c> unlocks the vault first, so a mistyped password spends no view. Needs no keypaste account.
/// </remarks>
internal static class ShareOpenCommand
{
    private static readonly Argument<string> _link = Syntax.Operand("link", "the share link, https://share.keypaste.com/#…");
    private static readonly Option<bool> _reveal = Syntax.Flag("--reveal", "print what the link holds");
    private static readonly Option<bool> _add = Syntax.Flag("--add", "add it to the vault as a new item");
    private static readonly Option<string> _title = Syntax.Value("--title", "title", "the new item's title under --add, the shared title by default");
    private static readonly Option<string> _from = Syntax.Value("--from", "host", "agree to fetch a link made on a host other than keypaste.com");

    internal static CliVerb Command { get; } = new(
        "open",
        "open a share link sent to you\n\n"
            + "decrypts it on this machine and spends one of its views, so say what to do with it: --reveal prints it, --add "
            + "puts it in your vault as a new item.",
        (line, context) => Run(line, context))
    {
        _link, _reveal, _add, _title, _from, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Run(ParseResult line, CliContext context)
    {
        var reveal = line.GetValue(_reveal);
        var add = line.GetValue(_add);
        var title = line.GetValue(_title);

        if (!ShareAddress.TryRead(line.GetValue(_link)!, out var address))
        {
            return Refuse(context, ShareAddress.LinkRule, CliApp.ExitUsageError);
        }

        // Another host is asked only by name: a link alone could make keypaste reach anywhere and show what it serves.
        if (address.IsElsewhere && !string.Equals(line.GetValue(_from), address.Endpoint.Authority, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(context, $"this link was made on {address.Endpoint.Authority}, not keypaste.com; pass --from {address.Endpoint.Authority} if you trust it", CliApp.ExitUsageError);
        }

        if (!reveal && !add)
        {
            return Refuse(context, "opening spends one of the link's views; pass --reveal to print it, --add to put it in your vault, or both", CliApp.ExitUsageError);
        }

        if (line.GetValue(CliOptions.Json) && !reveal)
        {
            return Refuse(context, "--json prints the values, so it takes --reveal", CliApp.ExitUsageError);
        }

        if (title is not null && !add)
        {
            return Refuse(context, "--title names the item --add makes", CliApp.ExitUsageError);
        }

        if (context.ShareTransport is { } given)
        {
            return Open(line, context, given, address, reveal, add, title);
        }

        using var handler = ShareClient.CreateTransport();
        return Open(line, context, handler, address, reveal, add, title);
    }

    private static int Open(ParseResult line, CliContext context, HttpMessageHandler handler, ShareAddress address, bool reveal, bool add, string? title)
    {
        var opener = new ShareOpener(new ShareClient(handler, address.Endpoint));

        if (!add)
        {
            return Opened(context, opener, address, opened => Show(line, context, address, opened, null));
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Refuse(context, locateError, CliApp.ExitUsageError);
        }

        return VaultSession.OpenHeld(path, line, context, vault => Opened(context, opener, address, opened =>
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

                return Refuse(context, $"the link opened, but the item could not be added ({ex.Message}){(reveal ? string.Empty : "; open it again with --reveal while it has views left")}", CliApp.ExitInternalError);
            }

            return Show(line, context, address, opened, received, reveal);
        }));
    }

    /// <summary>Asks whether the link opens, asks for its passphrase where it needs one, then opens it and hands it on.</summary>
    private static int Opened(CliContext context, ShareOpener opener, ShareAddress address, Func<ShareOpened, int> then)
    {
        var peek = opener.PeekAsync(address, CancellationToken.None).GetAwaiter().GetResult();
        if (peek.End is ShareOpenEnd.Gone or ShareOpenEnd.Failed)
        {
            return Refuse(context, peek.Message, peek.End == ShareOpenEnd.Gone ? CliApp.ExitNotFound : CliApp.ExitInternalError);
        }

        using var passphrase = peek.End == ShareOpenEnd.NeedsPassphrase ? context.Prompt.ReadSecret("Passphrase: ") : null;
        if (peek.End == ShareOpenEnd.NeedsPassphrase && passphrase is not { Length: > 0 })
        {
            return Refuse(context, "this link needs the passphrase its sender gave you", CliApp.ExitAuthFailed);
        }

        var typed = passphrase is null ? [] : passphrase.Value.ToArray();
        ShareOpened opened;
        try
        {
            // The CLI opens without the keypaste sign-in, since nothing on its way to the open says the sender would see it.
            opened = opener.OpenAsync(address, typed, opensAs: null, CancellationToken.None).GetAwaiter().GetResult();
        }
        finally
        {
            Array.Clear(typed);
        }

        return opened.End switch
        {
            ShareOpenEnd.Opened => then(opened),
            ShareOpenEnd.Gone => Refuse(context, opened.Message, CliApp.ExitNotFound),
            ShareOpenEnd.WrongPassphrase or ShareOpenEnd.NeedsPassphrase => Refuse(context, opened.Message, CliApp.ExitAuthFailed),
            _ => Refuse(context, opened.Message, CliApp.ExitInternalError),
        };
    }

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
            return CliApp.ExitSuccess;
        }

        if (line.GetValue(CliOptions.Json))
        {
            CliJson.WriteArray(context.Stdout, payload.Fields, (json, field) =>
            {
                json.WriteString("title", payload.Title);
                json.WriteString("shared_by", opened.SharedBy);
                json.WriteString("name", field.Name);
                json.WriteString("value", field.Value);
                json.WriteBoolean("protected", field.Protected);
            });
            return CliApp.ExitSuccess;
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

        return CliApp.ExitSuccess;
    }

    private static string Clean(string text) => EntryNameSanitizer.SanitizeProse(text).Text;

    private static int Refuse(CliContext context, string message, int exit)
    {
        context.Stderr.WriteLine($"keypaste share open: {message}");
        return exit;
    }
}
