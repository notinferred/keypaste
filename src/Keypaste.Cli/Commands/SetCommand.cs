using System.CommandLine;
using System.Security.Cryptography;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Infrastructure;
using Keypaste.Messages.Requests;

namespace Keypaste.Cli.Commands;

/// <summary>Creates an item or changes any part of it: <c>keypaste set &lt;item&gt;</c>.</summary>
/// <remarks>
/// <para>
/// With no part named it creates the item, or replaces the password of the one there, whose old password stays in its
/// KeePass history. A value is never an argument, because it would land in the shell's history and in the process list:
/// it is prompted for, read as one line from stdin, read whole from the file <c>--value-file</c> names, or generated, and it is
/// never printed. Lines piped beyond the one read are refused (<see cref="WholeInput"/>).
/// </para>
/// <para>
/// <c>--username</c>, <c>--url</c> and <c>--notes</c> create the item or set those of the one there, in one edit with
/// one revision; with <c>--password</c>, which asks for it, or <c>--generate</c> the same edit sets the password too.
/// A new item is never made without a password, so on one that is not there yet they ask for it as plain <c>set</c>
/// does. While the app has the vault, only the person's answer there says whether the item is new, so they ask for a
/// password that only a new item takes, which Return leaves out. They are not secrets, so they are flags.
/// <c>--password</c> alone is plain <c>set</c>, so a script may always write it.
/// </para>
/// <para>
/// <c>--field</c>, once or several times, sets custom fields of an item that already exists instead. A new field takes
/// the type <c>--type</c> names, or the type keypaste guesses from its name and value, marked as a guess for the person to
/// confirm in the app; the type decides whether it is protected. An existing field keeps its type and protection, so
/// <c>--type</c> naming one is refused rather than ignored.
/// </para>
/// <para>
/// <c>--attach</c> adds a file to an item, or replaces the attachment of that name; an item not there yet is created holding
/// it. While the app has
/// the vault, the file goes to it in parts that each fit its 64 KiB request, ahead of the edit, as every other write is
/// sent to it to allow.
/// </para>
/// </remarks>
internal static class SetCommand
{
    /// <summary>What a value prompt says when it read nothing, in DESIGN's words, with what to do.</summary>
    internal const string NoValueGiven = "No value given. Type it at the prompt or pipe it in.";

    private static readonly Argument<string> _item = Syntax.Operand("item", "the item's name, after its group as in work/github if you like");
    private static readonly Option<string> _username = Syntax.Value("--username", "name", "set its username");
    private static readonly Option<string> _url = Syntax.Value("--url", "url", "set its website");
    private static readonly Option<string> _notes = Syntax.Value("--notes", "text", "set its notes");
    private static readonly Option<string[]> _fields = Syntax.Values("--field", "name", "set this custom field of an existing item instead, as often as you like");
    private static readonly Option<string> _type = Syntax.Value("--type", "type", $"the type of a new --field, one of {string.Join(", ", Settable)}; guessed from its name and value when not given");
    private static readonly Option<bool> _password = Syntax.Flag("--password", "ask for the password too, with --username, --url or --notes on an item already there");
    private static readonly Option<string> _attach = Syntax.Value("--attach", "file", $"attach a file of up to {EntryAttachment.MaximumSize / (1024 * 1024)} MiB to the item, creating it when it is not there, or replace the one of that name");
    private static readonly Option<string> _named = Syntax.Value("--name", "name", "name the attachment this rather than after its file");

    internal static CliVerb Command { get; } = new(
        "set",
        "create an item, or change its password or any other part\n\n"
            + "creates the item, or replaces the password of the one already there; the old password stays in its "
            + "history where the vault's limits keep it. the password is asked for, read as one line from stdin, or generated, and never printed; --value-file "
            + "takes it, or one --field's value, whole from a file, such as a key of several lines. --username, --url "
            + "and --notes set those; a new item asks for its password too, or with input piped needs --password or --generate, and one already there only with --password. "
            + "--generate makes the password instead, and changes the vault only; change the password at the site or "
            + "provider too. --field sets custom fields of an existing item, asking for each value in turn; a new field "
            + "takes the type --type names, or one guessed from its name and value. --attach adds a file to the item, "
            + "creating it when it is not there, or replaces the one of that name.",
        Execute)
    {
        _item, _username, _url, _notes, _password, _fields, _type, ValueFile.Option, GenerateOption.Options, _attach, _named, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(context);

        if (!GenerateOption.TryRead(line, out var recipe, out var recipeError))
        {
            context.Refuse($"keypaste set: {recipeError}");
            return ExitCode.UsageError;
        }

        var fields = line.GetValue(_fields) ?? [];
        var typeToken = line.GetValue(_type);
        var (username, url, notes) = (line.GetValue(_username), line.GetValue(_url), line.GetValue(_notes));
        var details = username is not null || url is not null || notes is not null;
        var askPassword = line.GetValue(_password);
        var attach = line.GetValue(_attach);
        var attachmentName = line.GetValue(_named);
        var valueFile = line.GetValue(ValueFile.Option);
        var json = line.GetValue(CliOptions.Json);

        if (!TryCheckParts(fields, typeToken is not null, recipe is not null, details, askPassword, valueFile is not null, attach, attachmentName, out var partError)
            || !TryCheckFields(fields, out partError)
            || !TryReadType(typeToken, out var type, out partError))
        {
            context.Refuse($"keypaste set: {partError}");
            return ExitCode.UsageError;
        }

        var typed = EntryName.Parse(line.GetValue(_item)!);
        var name = new EntryName(WrittenGroup.Normalize(typed.GroupPath), typed.Title);
        var entryPath = PathOf(name);

        if (name.Title.Length == 0)
        {
            context.Refuse("keypaste set: the item name cannot be empty");
            return ExitCode.UsageError;
        }

        if (ReservedGroups.IsReserved(name.GroupPath))
        {
            context.Refuse($"keypaste set: {EditLines.Shown(entryPath)} is keypaste's own group; it cannot be written here");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"keypaste set: {locateError}");
            return ExitCode.UsageError;
        }

        if (attach is not null)
        {
            return Attach(path, line, context, name, Path.GetFullPath(attach, context.WorkingDirectory), attachmentName, json);
        }

        var unread = ExitCode.Success;
        using var fromFile = valueFile is null ? null : ValueFile.Read(context, "set", valueFile, out unread);

        if (unread != ExitCode.Success)
        {
            return unread;
        }

        var password = recipe is { } wanted ? NewSecret.Generated(wanted)
            : fromFile is not null && fields.Length == 0 ? NewSecret.Of(new string(fromFile.Value))
            : null;

        // Checked before any prompt, so a refusal costs nobody a value.
        TerminalEdit named = fields.Length > 0
            ? new SetFields(name, [.. fields.Select(field => new FieldWrite(field, null, Type: type))])
            : details
                ? new SetDetails(name, username, url, notes, password)
                : new SetPassword(name, password);

        TerminalEdit? Read(CliContext asked)
        {
            if (fields.Length > 0)
            {
                return ReadFields(asked, name, fields, type, fromFile);
            }

            if (details && askPassword)
            {
                return ReadDetailsAndPassword(asked);
            }

            if (details || password is not null)
            {
                return named;
            }

            using var secret = ReadValue(asked);
            return secret is null ? null : new SetPassword(name, NewSecret.Of(new string(secret.Value)));
        }

        TerminalEdit? ReadDetailsAndPassword(CliContext asked)
        {
            using var typed = ReadValue(asked);
            return typed is null ? null : new SetDetails(name, username, url, notes, NewSecret.Of(new string(typed.Value)));
        }

        // A new item's name is checked before its password is read, so a refusal costs nobody a value.
        bool Creatable(CliContext asked)
        {
            if (Vault.IsCreatable(name, out var refused))
            {
                return true;
            }

            asked.Stderr.WriteLine($"keypaste set: {refused}");
            return false;
        }

        // A new item is never made without a password, so details alone on one that is not there ask for it, as add did.
        TerminalEdit? ReadNewItem(CliContext asked)
        {
            // Never read unasked from a pipe: a script written for a vault opened here pipes the master password as its first line.
            if (!asked.Prompt.IsInteractive)
            {
                asked.Refuse($"keypaste set: '{EditLines.Shown(entryPath)}' is a new item, so it needs a password too; nothing was saved. Add --password to pipe one, or --generate to make one.");
                return null;
            }

            asked.Stderr.WriteLine($"keypaste set: '{EditLines.Shown(entryPath)}' is a new item, so it needs a password too; --generate makes one");
            return ReadDetailsAndPassword(asked);
        }

        var asksWhenNew = details && !askPassword && password is null;
        var gaveIfNew = false;

        // Asked for whichever the item is, since only the person's answer in the app tells the terminal whether it is new.
        TerminalEdit? ReadForApp(CliContext asked)
        {
            if (!asksWhenNew || !asked.Prompt.IsInteractive)
            {
                return Read(asked);
            }

            asked.Stderr.WriteLine("keypaste set: a new item needs a password too; an item already there keeps its own");
            using var typed = ReadValue(asked, "Password if it is new, or Return for none: ", canBeNone: true);

            if (typed is null)
            {
                return null;
            }

            gaveIfNew = typed.Value.Length > 0;
            return gaveIfNew ? new SetDetails(name, username, url, notes, null) { PasswordIfNew = NewSecret.Of(new string(typed.Value)) } : named;
        }

        var readsPassword = fields.Length == 0 && password is null && (!details || askPassword);
        var readsValue = fromFile is null && recipe is null && (readsPassword || asksWhenNew || fields.Length > 0);
        var route = new OwnerRoute("set", ReadForApp, (done, asked) =>
        {
            var exit = Done(done, recipe, asked);

            if (gaveIfNew && done.Outcome != EditOutcome.Created)
            {
                asked.Stderr.WriteLine($"note: the password you typed was for a new item, so {EditLines.Shown(done.Item)} keeps its own.");
            }

            return EditJson.Write(asked, json, done, exit);
        })
        {
            ForMoreInput = asksWhenNew ? $"Add --password to pipe a password. {ValueFile.ForSeveralLines}" : readsValue ? ValueFile.ForSeveralLines : null,
        };

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            // Details without a password on an item not there yet are whole only once its password is read, so they are checked as they are applied.
            var isNew = details && password is null && vault.Find(name) is null;

            if (isNew && !Creatable(context))
            {
                return ExitCode.UsageError;
            }

            if (!isNew && TerminalEdits.Check(vault, named, EditLines.Scene(context)).Refusal is { } refused)
            {
                return EditLines.Refuse(context, "set", refused);
            }

            if ((isNew && !askPassword ? ReadNewItem(context) : Read(context)) is not { } full)
            {
                return ExitCode.UsageError;
            }

            if (WholeInput.RefusesMore(context, "set", readsValue ? ValueFile.ForSeveralLines : ValueFile.OnlyTheMasterPassword))
            {
                return ExitCode.UsageError;
            }

            var result = TerminalEdits.Apply(vault, TerminalEdits.Generate(full), EditLines.Scene(context), shown: null);
            if (result.Refusal is { } late)
            {
                return EditLines.Refuse(context, "set", late);
            }

            vault.Save();
            return EditJson.Write(context, json, result.Done!, Done(result.Done!, recipe, context));
        });
    }

    /// <summary>Says what was set, naming parts and never a value, and how much was generated when something was.</summary>
    internal static int Done(EditDone done, SecretRecipe? recipe, CliContext context)
    {
        var item = EditLines.Shown(done.Item);
        var generated = recipe is { } made ? $"{made.Describe("password")} generated" : null;

        var exit = done.Outcome switch
        {
            EditOutcome.Created => EditLines.Done(context, $"created {item}", generated),
            EditOutcome.FieldsSet => EditLines.Done(context, $"set {string.Join(", ", done.Names.Select(EditLines.Named))} on {item}", EditLines.Kept(done, "the item's earlier state stays in history")),
            _ when done.Action == EditAction.SetDetails => EditLines.Done(context, $"set {Parts(done.Names)} on {item}", generated, EditLines.Kept(done, "the item's earlier state stays in history")),
            _ => EditLines.Done(context, $"updated {item}", generated, EditLines.Kept(done, "the old value stays in history")),
        };

        // KeePassXC would make this item, so keypaste does, and says what it costs: from here on nothing can address
        // either one by the path they share.
        if (done.SharesPath)
        {
            context.Stderr.WriteLine(
                $"note: '{item}' now names two items. Address them by group and title; " +
                "keypaste get will refuse that path until one is renamed.");
        }

        return exit;
    }

    /// <summary>The standard fields a write named, in the app's words for them.</summary>
    private static string Parts(IReadOnlyList<string> names)
    {
        var words = names.Select(name => name == "url" ? "URL" : EditLines.Named(name)).ToList();
        return words.Count < 2 ? string.Join(string.Empty, words) : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";
    }

    /// <summary>Refuses parts that do not go together in one run.</summary>
    private static bool TryCheckParts(string[] fields, bool typed, bool generating, bool details, bool askPassword, bool fromFile, string? attach, string? attachmentName, out string error)
    {
        error = (fields.Length > 0, attach is not null) switch
        {
            (_, false) when attachmentName is not null => "--name applies to --attach",
            (_, false) when askPassword && generating => "--password and --generate both give the password; use one",
            (_, false) when fromFile && generating => "--value-file and --generate both give the value; use one",
            (_, false) when fromFile && askPassword => "--password and --value-file both give the password; use one",
            (_, false) when fromFile && fields.Length > 1 => "--value-file gives one value; set one --field with it, and the others in another run",
            (_, true) when fields.Length > 0 || details || generating || typed || askPassword || fromFile => "--attach is given on its own; set the item's other parts in another run",
            (true, _) when details => "--field is given on its own; set --username, --url and --notes in another run",
            (true, _) when askPassword => "--field is given on its own; set the password in another run",
            (true, _) when generating => "--field values are typed, piped or read from a file, not generated",
            (false, _) when typed => "--type applies to --field",
            _ => string.Empty,
        };

        return error.Length == 0;
    }

    /// <summary>The type tokens <c>--type</c> takes, in menu order.</summary>
    private static IEnumerable<string> Settable => FieldTypes.All.Where(descriptor => FieldTypes.IsForText(descriptor.Type)).Select(descriptor => descriptor.Token);

    /// <summary>Reads <c>--type</c>, when given, as one of <see cref="Settable"/>.</summary>
    private static bool TryReadType(string? token, out FieldType? type, out string error)
    {
        type = null;
        error = string.Empty;

        if (token is null)
        {
            return true;
        }

        if (!FieldTypes.TryParse(token, out var named) || !FieldTypes.IsForText(named))
        {
            error = named == FieldType.File && FieldTypes.TryParse(token, out _)
                ? "--type file is an attachment; give it with --attach"
                : $"--type takes {string.Join(", ", Settable)}";
            return false;
        }

        type = named;
        return true;
    }

    private static bool TryCheckFields(string[] fields, out string error)
    {
        error = string.Empty;
        HashSet<string> named = new(StringComparer.Ordinal);

        foreach (var field in fields)
        {
            if (!FieldNameRules.IsWritable(field, out error))
            {
                return false;
            }

            if (!named.Add(field))
            {
                error = $"--field '{field}' is given twice";
                return false;
            }
        }

        return true;
    }

    /// <summary>Takes the one field's value from its file, or reads each field's in turn, as the item's custom fields: of the type given, or of the one its name and value suggest, marked as a guess.</summary>
    private static SetFields? ReadFields(CliContext context, EntryName name, string[] fields, FieldType? type, SecretBuffer? fromFile)
    {
        List<FieldWrite> writes = [];

        foreach (var field in fields)
        {
            var shown = EditLines.Named(field);
            using var typed = fromFile is null ? ReadValue(context, $"Value for {shown}: ", $"Confirm value for {shown}: ") : null;

            if ((fromFile ?? typed) is not { } secret)
            {
                return null;
            }

            var value = new string(secret.Value);

            if (type is { } given && FieldValueRules.Unfit(given, field, value) is { } unfit)
            {
                context.Stderr.WriteLine($"keypaste set: the value for {shown} {unfit}; nothing was saved");
                return null;
            }

            // A type looser than the guess stays a guess until the person confirms it in the app, since nothing here asks.
            var guess = FieldTypes.KeepingLines(FieldTypeGuesser.Guess(field, value, isProtected: false), value);
            writes.Add(type is { } named
                ? new FieldWrite(field, value, Type: named, TypeGuessed: FieldTypes.Strictness(named) < FieldTypes.Strictness(guess))
                : new FieldWrite(field, value, Type: guess, TypeGuessed: true));
        }

        return new SetFields(name, writes);
    }

    /// <summary>Reads the value from a hidden prompt, twice when a person is typing, or once from stdin.</summary>
    private static SecretBuffer? ReadValue(CliContext context, string prompt = "Value: ", string confirm = "Confirm value: ", bool canBeNone = false)
    {
        if (!WholeInput.TryRead(context, "set", prompt, ValueFile.ForSeveralLines, out var first))
        {
            return null;
        }

        if (first is null)
        {
            context.Refuse($"keypaste set: {NoValueGiven}");
            return null;
        }

        if (!context.Prompt.IsInteractive || (canBeNone && first.Value.Length == 0))
        {
            return first;
        }

        if (!WholeInput.TryRead(context, "set", confirm, ValueFile.ForSeveralLines, out var second))
        {
            first.Dispose();
            return null;
        }

        using var confirmation = second;

        if (confirmation is not null && first.Value.SequenceEqual(confirmation.Value))
        {
            return first;
        }

        first.Dispose();
        context.Refuse("keypaste set: the two values did not match; nothing was saved");
        return null;
    }

    /// <summary>Adds a file to an item, or replaces the attachment of that name, under the vault's claim or through the app holding it.</summary>
    private static int Attach(string path, ParseResult line, CliContext context, EntryName name, string file, string? attachmentName, bool json)
    {
        var attachment = attachmentName ?? Path.GetFileName(file);

        if (!VaultNameRules.IsValidAttachmentName(attachment, out var nameError))
        {
            context.Refuse($"keypaste set: {nameError}");
            return ExitCode.UsageError;
        }

        if (!File.Exists(file))
        {
            context.Refuse($"keypaste set: no file at '{file}'");
            return ExitCode.NotFound;
        }

        // Refused before the master password is asked for, and before anything is sent to the app.
        if (new FileInfo(file).Length > EntryAttachment.MaximumSize)
        {
            return TooLarge(context, file);
        }

        var content = ReadFile(context, file, out var unread);

        if (content is null)
        {
            return unread;
        }

        try
        {
            var edit = AttachFile.Of(name, attachment, content);
            var route = new OwnerRoute("set", _ => edit, (done, asked) => EditJson.Write(asked, json, done, Attached(done, asked)));

            return VaultSession.OpenHeld(path, line, context, route, vault =>
            {
                var check = TerminalEdits.Check(vault, edit, EditLines.Scene(context));

                if (check.Refusal is { } refused)
                {
                    return EditLines.Refuse(context, "set", refused);
                }

                if (WholeInput.RefusesMore(context, "set", ValueFile.OnlyTheMasterPassword))
                {
                    return ExitCode.UsageError;
                }

                var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);

                if (result.Refusal is { } late)
                {
                    return EditLines.Refuse(context, "set", late);
                }

                vault.Save();
                return EditJson.Write(context, json, result.Done!, Attached(result.Done!, context));
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    /// <summary>Says what an attachment write did, after the act, as the verb does on a vault it opened and when the app made it.</summary>
    internal static int Attached(EditDone done, CliContext context)
    {
        var shown = EditLines.Named(done.Names[0]);
        var size = done.Size is { } bytes ? new EntryAttachment(done.Names[0], bytes).SizeText : null;

        return done.Outcome switch
        {
            EditOutcome.AttachmentReplaced => EditLines.Done(context, $"replaced {shown} on {EditLines.Shown(done.Item)}", size, EditLines.Kept(done, "what it held stays in history")),
            EditOutcome.Created => EditLines.Done(context, $"created {EditLines.Shown(done.Item)} holding {shown}", size),
            _ => EditLines.Done(context, $"attached {shown} to {EditLines.Shown(done.Item)}", size),
        };
    }

    /// <summary>Reads the whole file, at most <see cref="EntryAttachment.MaximumSize"/> bytes, saying why when it can't.</summary>
    /// <returns>The bytes, which the caller zeroes, or null and the exit code in <paramref name="exit"/>.</returns>
    private static byte[]? ReadFile(CliContext context, string file, out int exit)
    {
        exit = ExitCode.Success;
        var buffer = new byte[EntryAttachment.MaximumSize + 1];

        try
        {
            using Stream stream = File.OpenRead(file);
            var length = 0;
            int read;

            while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
            {
                length += read;
            }

            // A file that grew past the cap after it was measured is refused as one that was larger from the start.
            if (length > EntryAttachment.MaximumSize)
            {
                exit = TooLarge(context, file);
                return null;
            }

            return buffer[..length];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Stderr.WriteLine($"keypaste set: could not read '{file}': {ex.Message}");
            exit = ExitCode.NotFound;
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static int TooLarge(CliContext context, string file)
    {
        context.Refuse($"keypaste set: '{file}' is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches");
        return ExitCode.UsageError;
    }

    private static string PathOf(EntryName name) => name.GroupPath.Length == 0 ? name.Title : name.GroupPath + "/" + name.Title;
}
