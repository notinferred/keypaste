#pragma warning disable RS0030 // share's upload: one of the CLI's routes to the network.
using System.CommandLine;
using System.Globalization;
using Keypaste.Cli.Clipboard;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Infrastructure;
using Keypaste.Messages.Requests;

namespace Keypaste.Cli.Commands;

/// <summary>
/// <c>keypaste share</c>: an entry's field as an end-to-end encrypted, expiring, view-limited link,
/// the list of links made, and their revocation.
/// </summary>
/// <remarks>
/// The link carries the key, so it is a secret: it goes to the clipboard with <c>get</c>'s clear, or
/// to stdout only under <c>--reveal</c>. A link that cannot be handed over is withdrawn before the
/// command exits. Verbs that save take the vault's claim, so they never write under a running owner; while the app has the
/// vault open, a revoke goes to it, which asks the person and ends the link with the record it keeps.
/// </remarks>
internal static class ShareCommand
{
    private const string _oneLinePassphrase = "A passphrase is one line.";

    private static readonly TimeSpan _defaultTtl = TimeSpan.FromHours(24);

    private static readonly Argument<string> _item = Syntax.Operand("item", "the item, or a kp:// reference, which names its own field");
    private static readonly Option<string> _field = Syntax.Value("--field", "name", $"which field: {ShareService.FieldRule}; the password by default");
    private static readonly Option<string> _ttl = Syntax.Value("--ttl", "5m-7d", $"how long the link works, {_defaultTtl.TotalHours:0}h by default");
    private static readonly Option<string> _expires = new("--expires") { Hidden = true };
    private static readonly Option<string> _views = Syntax.Value("--views", "1-10", "how many times it opens, 1 by default");
    private static readonly Option<bool> _passphrase = Syntax.Flag(
        "--passphrase", "type the passphrase yourself, of at least 20 characters, rather than have six words generated");
    private static readonly Option<bool> _noPassphrase = Syntax.Flag(
        "--no-passphrase", "make a link that opens without a passphrase, so whoever holds it can open it");
    private static readonly Option<string> _to = Syntax.Value("--to", "label", "a label for your own list, never sent");
    internal static Option<bool> Reveal { get; } = Syntax.Flag("--reveal", "print the link rather than copy it");

    /// <summary><see cref="Reveal"/>'s name before 1.0.1, still taken through 1.x with a notice, and left out of help.</summary>
    internal static Option<bool> FormerPrint { get; } = new("--print") { Hidden = true };
    private static readonly Option<string> _endpoint = Syntax.Value("--endpoint", "url", $"the share service, or set {ShareEndpoint.EnvironmentVariable}");
    private static readonly Option<bool> _offline = Syntax.Flag("--offline", "what this vault recorded, without asking the service");
    private static readonly Argument<string?> _id = Syntax.Optional("id", "the share's id, at least its first 6 characters");
    private static readonly Option<bool> _expired = Syntax.Flag("--expired", "every expired link instead");

    internal static CliVerb Command { get; } = new(
        "share",
        "share an item or one of its fields by an encrypted, expiring link\n\n"
            + "encrypts one item's field, or the whole item with --field item, on this machine and uploads only ciphertext. the link holds the key, so it is "
            + "copied to the clipboard; --reveal writes it to stdout instead. a passphrase of six generated words is needed too, printed on "
            + "stderr for you to send another way than the link, so a script that keeps stderr keeps the passphrase; --passphrase types "
            + "your own instead, read from stdin when piped.",
        (line, context) => Sending(line, context, Create))
    {
        new CliVerb("ls", "list your share links", (line, context) => Sending(line, context, List))
        {
            _offline, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
        },
        new CliVerb("revoke", "end a share link, or every expired one", (line, context) => Sending(line, context, Revoke))
        {
            _id, _expired, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
        },
        ShareOpenCommand.Command,
        _item, _field, _ttl, _expires, _views, _passphrase, _noPassphrase, _to, Reveal, FormerPrint, _endpoint, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    /// <summary>Runs a subcommand over the context's transport, or a new one of its own.</summary>
    private static int Sending(ParseResult line, CliContext context, Func<ParseResult, CliContext, HttpMessageHandler, int> body)
    {
        using var handler = context.NewServiceTransport();
        return body(line, context, handler);
    }

    private static int Create(ParseResult line, CliContext context, HttpMessageHandler handler)
    {
        var item = line.GetValue(_item)!;
        var field = line.GetValue(_field) ?? "password";
        KpReference? reference = null;

        if (item.StartsWith(KpReferences.Scheme, StringComparison.Ordinal))
        {
            if (!KpReferences.TryParse(item, out reference, out var referenceError))
            {
                return Refuse(context, referenceError, ExitCode.UsageError);
            }

            if (line.GetValue(_field) is not null)
            {
                return Refuse(context, "a kp:// reference names its field, so it takes no --field", ExitCode.UsageError);
            }

            // A share outlives any run, so its reference names the stage it shares rather than borrowing one.
            if (reference is StageFreeReference)
            {
                return Refuse(context, "a shared env value's reference names its stage: kp://<project>/<stage>/<KEY>", ExitCode.UsageError);
            }

            field = reference is EntryReference named ? named.Field : ((EnvReference)reference).Key;
        }

        if (!ShareService.IsShareable(field))
        {
            return Refuse(context, $"--field is one of {ShareService.FieldRule}", ExitCode.UsageError);
        }

        if (line.GetValue(_ttl) is not null && line.GetValue(_expires) is not null)
        {
            return Refuse(context, "give --ttl or --expires, not both", ExitCode.UsageError);
        }

        var ttlText = line.GetValue(_ttl) ?? line.GetValue(_expires);
        var ttl = _defaultTtl;
        if (ttlText is not null && !TryTtl(ttlText, out ttl))
        {
            return Refuse(context, "--ttl takes a span such as 30m, 24h or 7d, from 5m to 7d", ExitCode.UsageError);
        }

        var views = 1;
        if (line.GetValue(_views) is { } viewsText
            && (!int.TryParse(viewsText, NumberStyles.None, CultureInfo.InvariantCulture, out views)
                || !ShareService.IsValidViews(views)))
        {
            return Refuse(context, $"--views takes a whole number from 1 to {ShareService.MaximumViews}", ExitCode.UsageError);
        }

        var typesPassphrase = line.GetValue(_passphrase);
        var noPassphrase = line.GetValue(_noPassphrase);
        if (typesPassphrase && noPassphrase)
        {
            return Refuse(context, "give --passphrase or --no-passphrase, not both", ExitCode.UsageError);
        }

        var recipient = line.GetValue(_to);
        if (!ShareService.IsValidRecipient(recipient))
        {
            return Refuse(context, $"--to takes a label of at most {ShareService.MaximumRecipientLength} characters", ExitCode.UsageError);
        }

        if (!ShareEndpoint.TryResolve(line.GetValue(_endpoint), context.Environment.Get(ShareEndpoint.EnvironmentVariable), out var endpoint, out var endpointError))
        {
            return Refuse(context, endpointError, ExitCode.UsageError);
        }

        if (OnlineTerms.Offline(context) is { } offline)
        {
            return Refuse(context, offline, OnlineTerms.ExitOf(offline));
        }

        // Asked before the password, so a person who is not signed in is not made to unlock the vault for nothing.
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        if (ShareEndpoint.IsDefault(endpoint) && new AccountStore(home).Read() is null)
        {
            return Refuse(context, ShareClient.AccountRequiredMessage, ExitCode.UsageError);
        }

        // A link on keypaste.com is one of keypaste's online services; one made with --endpoint is not keypaste's to ask terms for.
        if (ShareEndpoint.IsDefault(endpoint) && OnlineTerms.Refusal(context) is { } refused)
        {
            return Refuse(context, refused, OnlineTerms.ExitOf(refused));
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Refuse(context, locateError, ExitCode.UsageError);
        }

        var service = Service(context, handler, endpoint);
        var print = line.GetValue(Reveal) || line.GetValue(FormerPrint);
        var json = line.GetValue(CliOptions.Json);
        var copied = false;

        // Copies or prints the link and says what was made, whether this keypaste made it or the app holding the vault did.
        int Handed(string link, ShareInfo info, ReadOnlySpan<char> generated, Func<string, string> uncopied)
        {
            if (print)
            {
                // Under --json the link is one of the object's keys, so stdout stays one object.
                if (!json)
                {
                    context.Stdout.WriteLine(link);
                }
            }
            else if (context.Clipboard.TrySet(link, clearedLater: true, out var clipboardError) != ClipboardStatus.Ok)
            {
                context.Refuse(uncopied(clipboardError));
                return ExitCode.InternalError;
            }
            else
            {
                copied = true;
            }

            Announce(context, info, endpoint, print, generated);
            return EditJson.Write(context, json, ExitCode.Success, writer =>
            {
                WriteJson(writer, (info, "open", info.Views));
                writer.WriteBoolean("copied", !print);

                if (print)
                {
                    writer.WriteString("link", link);
                }
            });
        }

        var seal = noPassphrase ? ShareSeal.None : typesPassphrase ? ShareSeal.Typed : ShareSeal.Generated;

        // While the app has the vault open, it asks the person and makes the link with its own copy of the vault, then hands it back.
        TerminalEdit? Routed(CliContext asked)
        {
            if (!ShareEndpoint.IsDefault(endpoint))
            {
                asked.Stderr.WriteLine("keypaste share: the keypaste app has this vault open and makes links on the service it was started with; drop --endpoint, or run `keypaste lock` and try again");
                return null;
            }

            if (seal != ShareSeal.Typed)
            {
                return new CreateShare(item, field, (int)ttl.TotalSeconds, views, seal, null, recipient) { Receipt = true };
            }

            using var typed = ReadPassphrase(asked);
            return typed is null ? null : new CreateShare(item, field, (int)ttl.TotalSeconds, views, seal, new string(typed.Value), recipient) { Receipt = true };
        }

        int RoutedDone(EditDone done, CliContext asked)
        {
            if (done is not { Handover: { } handover, Names: [var id, ..] })
            {
                asked.Refuse("keypaste share: the keypaste app said the link was made but did not hand it over; end it in the app's Security › Shared links");
                return ExitCode.InternalError;
            }

            var info = new ShareInfo(
                id,
                done.Item,
                ShareContents.OfWord(field).Text,
                recipient is { Length: > 0 } label ? Clean(label) : null,
                handover.Expires - ttl,
                handover.Expires,
                views,
                seal != ShareSeal.None,
                endpoint.GetLeftPart(UriPartial.Authority),
                handover.Item);

            return Handed(
                handover.Link,
                info,
                handover.Passphrase,
                clipboardError =>
                {
                    // Ended here as a link this keypaste made is, so a link nobody could hand on is not left open.
                    var ended = handover.RevokeToken is { } token
                        && new ShareClient(handler, endpoint).RevokeAsync(id, token, CancellationToken.None).GetAwaiter().GetResult() == ShareFailure.None;
                    return ended
                        ? $"keypaste share: {clipboardError}; the link the app made was ended, so pass --reveal to get a link on stdout"
                        : $"keypaste share: {clipboardError}, and the link the app made still opens; end it with keypaste share revoke {AsOperand(id)}, or pass --reveal to get a link on stdout";
                });
        }

        var route = new OwnerRoute("share", Routed, RoutedDone)
        {
            Closed = OwnerEdit.ClosedOnShare("share", "no link was made"),
            ForMoreInput = typesPassphrase ? _oneLinePassphrase : null,
        };

        var exit = VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            if (ShareTarget.Resolve(vault, item, out var refusal) is not { } entry)
            {
                context.Stderr.WriteLine($"keypaste share: {refusal!.Reason}");
                foreach (var then in refusal.Then)
                {
                    context.Stderr.WriteLine(then);
                }

                return EditLines.ExitOf(refusal.Kind);
            }

            if (ShareService.Ambiguous(vault, entry, field) is { } ambiguous)
            {
                context.Stderr.WriteLine($"keypaste share: {ambiguous}");
                return EditLines.ExitOf(EditRefusalKind.Invalid);
            }

            using var passphrase = noPassphrase ? null : typesPassphrase ? ReadPassphrase(context) : ShareService.GeneratePassphrase();
            if (typesPassphrase && passphrase is null)
            {
                return ExitCode.UsageError;
            }

            if (WholeInput.RefusesMore(context, "share", typesPassphrase ? _oneLinePassphrase : ValueFile.OnlyTheMasterPassword))
            {
                return ExitCode.UsageError;
            }

            var outcome = service.CreateAsync(vault, new ShareRequest(entry, ShareContents.OfWord(field), ttl, views, passphrase, recipient), CancellationToken.None)
                .GetAwaiter().GetResult();
            if (!outcome.Ok)
            {
                // Needing an account is one answer however it was learned, here or before the vault was opened.
                return Refuse(context, outcome.Message, outcome.Failure == ShareFailure.AccountRequired ? ExitCode.UsageError : ExitCode.InternalError);
            }

            return Handed(outcome.Link!, outcome.Info!, typesPassphrase || passphrase is null ? default : passphrase.Value, clipboardError =>
            {
                var withdrawn = service.RevokeAsync(vault, outcome.Info!.Id, CancellationToken.None).GetAwaiter().GetResult();
                return withdrawn.Ok
                    ? $"keypaste share: {clipboardError}; pass --reveal to get the link on stdout"
                    : $"keypaste share: {clipboardError}, and the link could not be withdrawn ({withdrawn.Message}); run keypaste share revoke {AsOperand(outcome.Info.Id)}";
            });
        });

        if (copied)
        {
            // A copy left behind is said, not failed: the link is made, and a script that tried again would make a second one.
            context.ClearCopyAfter("share", TimeSpan.FromSeconds(GetCommand.DefaultTimeoutSeconds));
        }

        return exit;
    }

    private static int List(ParseResult line, CliContext context, HttpMessageHandler handler)
    {
        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Refuse(context, locateError, ExitCode.UsageError);
        }

        var service = Service(context, handler, ShareEndpoint.Default);
        var online = !line.GetValue(_offline);

        if (online && OnlineTerms.Offline(context) is { } offline)
        {
            context.Stderr.WriteLine($"  {offline}, so this is what this computer knows");
            online = false;
        }

        return VaultSession.Open(path, line, context, vault =>
        {
            var rows = service.ListAsync(vault, online, CancellationToken.None).GetAwaiter().GetResult();

            if (line.GetValue(CliOptions.Json))
            {
                CliJson.WriteArray(context.Stdout, rows, WriteJson);
            }
            else if (rows.Count == 0)
            {
                context.Stderr.WriteLine("  no share links");
            }
            else
            {
                WriteTable(context, rows);
            }

            return ExitCode.Success;
        });
    }

    private static int Revoke(ParseResult line, CliContext context, HttpMessageHandler handler)
    {
        var expired = line.GetValue(_expired);
        var id = line.GetValue(_id);
        if (expired == (id is not null))
        {
            return Refuse(context, "give one share id, or --expired", ExitCode.UsageError);
        }

        if (!expired && id!.Length < 6)
        {
            return Refuse(context, "give at least the first 6 characters of the id", ExitCode.UsageError);
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Refuse(context, locateError, ExitCode.UsageError);
        }

        var service = Service(context, handler, ShareEndpoint.Default);
        var json = line.GetValue(CliOptions.Json);

        // While the app has the vault open, it asks the person and ends the link with the record it keeps.
        TerminalEdit routed = expired ? new ForgetExpiredShares() : new RevokeShare(id!);
        var route = new OwnerRoute("share revoke", _ => routed, (made, asked) => made.Action == EditAction.ForgetExpiredShares
            ? Forgot(asked, json, made.Names.Count)
            : Revoked(asked, json, made.Names.Count > 0 ? made.Names[0] : id!))
        {
            Closed = OwnerEdit.ClosedOnShare("share revoke", "nothing was ended"),
        };

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            var store = new ShareStore(vault);

            if (expired)
            {
                var forgotten = service.ForgetExpired(vault);
                if (forgotten.Failure is { } failure)
                {
                    return Refuse(context, failure, ExitCode.InternalError);
                }

                return Forgot(context, json, forgotten.Forgotten);
            }

            var prefix = id!;
            var info = store.Find(prefix, out var ambiguous);
            if (info is null)
            {
                return ambiguous
                    ? Refuse(context, $"more than one share starts with '{Clean(prefix)}'; give more of the id", ExitCode.UsageError)
                    : Refuse(context, $"no share starts with '{Clean(prefix)}'", ExitCode.NotFound);
            }

            var outcome = service.RevokeAsync(vault, info.Id, CancellationToken.None).GetAwaiter().GetResult();
            if (!outcome.Ok)
            {
                return outcome.Failure == ShareFailure.None
                    ? Refuse(context, outcome.Message, ExitCode.InternalError)
                    : Refuse(context, $"{outcome.Message}; the link still opens", ExitCode.InternalError);
            }

            return Revoked(context, json, info.Id);
        }, evenReadOnly: !expired);
    }

    /// <summary>Says the link was ended, as <c>share revoke</c> does whether it saved the vault or the app did.</summary>
    private static int Revoked(CliContext context, bool json, string id)
    {
        context.Stderr.WriteLine($"  {context.ConsoleStyle.Glyph(context.Stderr, Mark.Done)} revoked {ShortId(id)} {Dot(context.Stderr)} the link no longer opens");
        return EditJson.Write(context, json, ExitCode.Success, writer =>
        {
            writer.WriteString("action", "share revoke");
            writer.WriteString("id", id);
            writer.WriteBoolean("revoked", true);
        });
    }

    /// <summary>Says how many expired links were forgotten, as <c>share revoke --expired</c> does whether it saved the vault or the app did.</summary>
    private static int Forgot(CliContext context, bool json, int forgotten)
    {
        context.Stderr.WriteLine(forgotten == 0
            ? "  nothing has expired"
            : $"  {context.ConsoleStyle.Glyph(context.Stderr, Mark.Done)} forgot {forgotten} expired link{(forgotten == 1 ? string.Empty : "s")}");
        return EditJson.Write(context, json, ExitCode.Success, writer =>
        {
            writer.WriteString("action", "share revoke");
            writer.WriteNumber("forgotten", forgotten);
        });
    }

    private static SecretBuffer? ReadPassphrase(CliContext context)
    {
        if (!WholeInput.TryRead(context, "share", "Passphrase: ", _oneLinePassphrase, out var first))
        {
            return null;
        }

        if (first is null || first.Length == 0)
        {
            first?.Dispose();
            context.Stderr.WriteLine("keypaste share: no passphrase given");
            return null;
        }

        if (!ShareService.IsValidPassphrase(first.Value))
        {
            first.Dispose();
            context.Stderr.WriteLine($"keypaste share: {ShareService.PassphraseLengthRule}, of Latin letters, digits, spaces and punctuation, with no hidden characters");
            return null;
        }

        if (!context.Prompt.IsInteractive)
        {
            return first;
        }

        if (!WholeInput.TryRead(context, "share", "Repeat passphrase: ", _oneLinePassphrase, out var repeated))
        {
            first.Dispose();
            return null;
        }

        using var second = repeated;
        if (second is null || !first.ValueEquals(second))
        {
            first.Dispose();
            context.Stderr.WriteLine("keypaste share: the passphrases do not match");
            return null;
        }

        return first;
    }

    /// <summary>Says the link was made, and shows a generated passphrase once, since nothing keeps it.</summary>
    private static void Announce(CliContext context, ShareInfo info, Uri endpoint, bool printed, ReadOnlySpan<char> generated)
    {
        var dot = Dot(context.Stderr);
        var views = info.Views == 1 ? "1 view" : $"{info.Views} views";
        var expires = TimeZoneInfo.ConvertTime(info.Expires, context.Clock.LocalTimeZone)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var via = ShareEndpoint.IsDefault(endpoint) ? string.Empty : $" {dot} via {endpoint.Authority}";

        context.Stderr.WriteLine(
            $"  {context.ConsoleStyle.Glyph(context.Stderr, Mark.Done)} link {(printed ? "created" : "copied")} {dot} {views} {dot} expires {expires}{via}");

        if (!generated.IsEmpty)
        {
            context.Stderr.Write("  passphrase: ");
            context.Stderr.Write(generated);
            context.Stderr.WriteLine($" {dot} send it another way than the link");
        }
        else if (info.Passphrase)
        {
            context.Stderr.WriteLine("  passphrase: send it separately");
        }
    }

    private static void WriteTable(CliContext context, IReadOnlyList<(ShareInfo Info, string Status, int? ViewsLeft)> rows)
    {
        var dot = Dot(context.Stdout);
        var table = rows.Select(row => new[]
        {
            ShortId(row.Info.Id),
            Clean(row.Info.What, path: true),
            row.Info.Recipient is { } to ? Clean(to) : "-",
            row.Info.Rule.Replace("·", dot, StringComparison.Ordinal),
            row.Status,
        }).ToList();

        string[] header = ["ID", "WHAT", "TO", "RULE", "STATUS"];
        var widths = Enumerable.Range(0, header.Length - 1)
            .Select(column => table.Append(header).Max(cells => cells[column].Length))
            .ToArray();

        context.Stdout.WriteLine("  " + Pad(header, widths) + header[^1]);
        for (var i = 0; i < table.Count; i++)
        {
            var status = rows[i].ViewsLeft is not null
                ? context.ConsoleStyle.Paint(context.Stdout, Tone.Accent, table[i][^1])
                : context.ConsoleStyle.Paint(context.Stdout, Tone.Muted, table[i][^1]);
            context.Stdout.WriteLine("  " + Pad(table[i], widths) + status);
        }
    }

    private static string Pad(string[] cells, int[] widths) =>
        string.Concat(widths.Select((width, column) => cells[column].PadRight(width + 2)));

    private static void WriteJson(System.Text.Json.Utf8JsonWriter json, (ShareInfo Info, string Status, int? ViewsLeft) row)
    {
        var (info, status, viewsLeft) = row;

        json.WriteString("id", info.Id);
        json.WriteString("what", info.What);
        json.WriteString("item", info.Item);
        json.WriteString("field", info.Field);
        if (info.Recipient is null)
        {
            json.WriteNull("to");
        }
        else
        {
            json.WriteString("to", info.Recipient);
        }

        json.WriteNumber("views", info.Views);
        json.WriteNumber("ttl_seconds", (long)Math.Round((info.Expires - info.Created).TotalSeconds));
        json.WriteBoolean("passphrase", info.Passphrase);
        json.WriteString("created", info.Created.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        json.WriteString("expires", info.Expires.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        json.WriteString("status", viewsLeft is null ? status : "open");
        if (viewsLeft is { } left)
        {
            json.WriteNumber("views_left", left);
        }
        else
        {
            json.WriteNull("views_left");
        }
    }

    private static ShareService Service(CliContext context, HttpMessageHandler handler, Uri endpoint)
    {
        var home = KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable));
        var auditPath = KeypasteHome.AuditPath(home);

        return new ShareService(
            new ShareClient(handler, endpoint),
            context.Clock,
            home,
            AuditActor.Terminal,
            () => AuditLog.TryOpen(auditPath, context.Clock, out var log, out _) ? log : null);
    }

    private static bool TryTtl(string text, out TimeSpan ttl)
    {
        ttl = default;

        if (text.Length < 2
            || !int.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
        {
            return false;
        }

        var unit = text[^1] switch
        {
            'm' => TimeSpan.FromMinutes(1),
            'h' => TimeSpan.FromHours(1),
            'd' => TimeSpan.FromDays(1),
            _ => TimeSpan.Zero,
        };

        // Bounded before multiplying, since an amount past TimeSpan's range would throw instead of being refused.
        if (unit == TimeSpan.Zero || amount > ShareService.MaximumTtl / unit)
        {
            return false;
        }

        ttl = unit * amount;
        return ShareService.IsValidTtl(ttl);
    }

    private static string ShortId(string id) => id[..Math.Min(8, id.Length)];

    /// <summary>An id as a command line must give it: one starting with <c>--</c> would read as an option, so it follows <c>--</c>.</summary>
    private static string AsOperand(string id) => id.StartsWith("--", StringComparison.Ordinal) ? "-- " + id : id;

    private static string Dot(TextWriter writer) => ConsoleMarks.For(writer, Mark.Dot);

    private static string Clean(string text, bool path = false) =>
        path ? EntryNameSanitizer.SanitizePath(text).Text : EntryNameSanitizer.SanitizeProse(text).Text;

    private static int Refuse(CliContext context, string message, int exit)
    {
        context.Stderr.WriteLine($"keypaste share: {message}");
        return exit;
    }
}
