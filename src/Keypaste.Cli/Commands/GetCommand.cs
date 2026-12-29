using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Keypaste.Cli.Clipboard;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// Retrieves a password, any other field or the current TOTP code, or saves an attachment:
/// <c>keypaste get &lt;item&gt; [totp | --field &lt;name&gt; | --attachment &lt;name&gt; -o &lt;file&gt;]</c>.
/// </summary>
/// <remarks>
/// Without <c>--reveal</c> the secret goes to the clipboard and never to stdout. That is the whole
/// point of the verb: a password on stdout ends up in shell history, scrollback, and CI logs.
/// Either way the value leaves with its own item's placeholders filled in, or not at all.
/// A TOTP code is computed from the opened vault at the call and its seed zeroed before it leaves;
/// the seed itself never does. An attachment is written only to a new file, never to stdout.
/// </remarks>
internal static class GetCommand
{
    /// <summary>The longest <c>--timeout</c>: a timer waits at most 2^32 - 2 milliseconds, about 49.7 days.</summary>
    internal const int MaximumTimeoutSeconds = 4_294_967;

    /// <summary>How long the secret stays on the clipboard by default.</summary>
    /// <remarks>
    /// Read from the core rather than written here, so this and the desktop app's countdown are one
    /// number rather than two that agree today.
    /// </remarks>
    internal static readonly int DefaultTimeoutSeconds =
        (int)Core.Clipboard.ClipboardClear.DefaultWindow.TotalSeconds;

    private const string _verb = "keypaste get";

    private static readonly Argument<string> _item = Syntax.Operand("item", "the item's name");
    private static readonly Argument<string?> _totp = Syntax.Keyword(CredentialFields.Totp, "its current one-time code instead");
    private static readonly Option<string> _field = Syntax.Value("--field", "name", $"another field instead: username, url, notes, {CredentialFields.Totp} or a custom field");
    private static readonly Option<string> _attachment = Syntax.Value("--attachment", "name", "save this attachment to the file -o names instead");
    private static readonly Option<string> _output = Syntax.Value("--output", "file", "the new file --attachment is saved to", "-o");
    private static readonly Option<bool> _reveal = Syntax.Flag("--reveal", "print it rather than copy it");
    private static readonly Option<string> _timeout = Syntax.Value("--timeout", "seconds", $"clear the clipboard after this long, {DefaultTimeoutSeconds} by default; 0 never");

    internal static CliVerb Command { get; } = new("get", "copy an item's password or another field, or print it with --reveal", Execute)
    {
        _item, _totp, _field, _attachment, _output, _reveal, _timeout, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var word = line.GetValue(_totp);
        var totp = word is not null;
        if (totp && !string.Equals(word, CredentialFields.Totp, StringComparison.Ordinal))
        {
            context.Refuse($"keypaste get: after the item name only {CredentialFields.Totp} may follow; --field <name> reads a custom field");
            return ExitCode.UsageError;
        }

        var field = line.GetValue(_field);
        if (totp && field is not null)
        {
            context.Refuse($"keypaste get: {CredentialFields.Totp} and --field cannot be used together");
            return ExitCode.UsageError;
        }

        if (field is { Length: 0 })
        {
            context.Refuse("keypaste get: the field name cannot be empty");
            return ExitCode.UsageError;
        }

        if (string.Equals(field, CredentialFields.Totp, StringComparison.Ordinal))
        {
            (totp, field) = (true, null);
        }
        else if (field is not null && FieldNameRules.IsStandard(field))
        {
            field = field.ToLowerInvariant();

            if (field == "title")
            {
                context.Refuse("keypaste get: the title is the item's name, not a field to read");
                return ExitCode.UsageError;
            }
        }

        var attachment = line.GetValue(_attachment);
        var output = line.GetValue(_output);

        if (attachment is not null || output is not null)
        {
            return SaveAttachment(line, context, totp || field is not null || line.GetValue(_reveal) || line.GetValue(_timeout) is not null, attachment, output);
        }

        var timeout = DefaultTimeoutSeconds;
        var timeoutText = line.GetValue(_timeout);
        if (timeoutText is not null
            && (!int.TryParse(timeoutText, NumberStyles.None, CultureInfo.InvariantCulture, out timeout)
                || timeout < 0
                || timeout > MaximumTimeoutSeconds))
        {
            context.Refuse($"keypaste get: --timeout needs a whole number of seconds, at most {MaximumTimeoutSeconds}");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"keypaste get: {locateError}");
            return ExitCode.UsageError;
        }

        var entryPath = line.GetValue(_item)!;
        var reveal = line.GetValue(_reveal);
        var json = line.GetValue(CliOptions.Json);
        var named = totp ? CredentialFields.Totp : field ?? "password";

        GivenRecord? record = null;

        // The vault is closed and the master password zeroed before the value is printed or the clipboard wait starts.
        return VaultSession.OpenThen<Given>(
            path,
            line,
            context,
            vault =>
            {
                var (exit, read) = Read(context, vault, entryPath, field, totp);

                if (read is null || vault.Find(entryPath) is not { } entry)
                {
                    return (exit, null);
                }

                record = GivenRecord.Write(context, _verb, vault, reveal ? GivenRecord.ToOutput : GivenRecord.ToClipboard, [(EntryName.Of(entry), named, null)]);
                return record is null ? (ExitCode.InternalError, null) : (exit, read);
            },
            given =>
            {
                var secret = given.Value;

                if (reveal && json)
                {
                    CliJson.WriteObject(context.Stdout, writer =>
                    {
                        writer.WriteString("item", entryPath);
                        WriteField(writer, named, given);
                        writer.WriteString("value", secret);
                    });
                    return ExitCode.Success;
                }

                if (reveal)
                {
                    context.Stdout.WriteLine(secret);
                    return ExitCode.Success;
                }

                // Written once the value is on the clipboard and before the wait to clear it, so a script reads it at once.
                return Copy(context, secret, timeout, record!.NotGiven, () => EditJson.Write(context, json, ExitCode.Success, writer =>
                {
                    writer.WriteString("item", entryPath);
                    WriteField(writer, named, given);
                    writer.WriteBoolean("copied", true);

                    if (timeout == 0)
                    {
                        writer.WriteNull("clears_after_seconds");
                    }
                    else
                    {
                        writer.WriteNumber("clears_after_seconds", timeout);
                    }
                }));
            });
    }

    /// <summary>What a read gives: the value or current code, the field's type, and the release form it was given under.</summary>
    private sealed record Given(string Value, FieldType Type, ReleaseForm Release)
    {
        /// <inheritdoc/>
        public override string ToString() => $"Given {{ Type = {Type}, Release = {Release} }}";
    }

    /// <summary>The field a read named, as <c>--json</c> names every field: <c>{name, type, release}</c>.</summary>
    private static void WriteField(Utf8JsonWriter writer, string name, Given given)
    {
        writer.WriteStartObject("field");
        writer.WriteString("name", name);
        writer.WriteString("type", FieldTypes.Token(given.Type));
        writer.WriteString("release", FieldTypes.ReleaseToken(given.Release));
        writer.WriteEndObject();
    }

    private static (int Exit, Given? Given) Read(CliContext context, Vault vault, string entryPath, string? field, bool totp)
    {
        var entry = vault.Find(entryPath);
        if (entry is null)
        {
            context.Refuse($"keypaste get: no item '{EditLines.Shown(entryPath)}'");
            return (ExitCode.NotFound, null);
        }

        var name = EntryName.Of(entry);

        if (totp)
        {
            return Code(ReadTotp(context, vault, name, entryPath));
        }

        // A field that is a reference gives its source's value as the source's type releases it to this terminal, never its own text.
        if (vault.FollowReference(name, field ?? "password") is { } followed)
        {
            if (FieldRelease.ForTerminal(followed, context.Clock.GetUtcNow(), out var refusal) is not { } given)
            {
                context.Refuse($"keypaste get: the field '{EditLines.Named(field ?? "password")}' of '{EditLines.Shown(entryPath)}' {refusal}");
                return (ExitCode.UsageError, null);
            }

            var gave = FieldTypes.Of(followed.Type).Release == ReleaseForm.CurrentCode ? ReleaseForm.CurrentCode : ReleaseForm.Value;
            return (ExitCode.Success, new Given(given, FieldType.Reference, gave));
        }

        var type = FieldTypes.OfRequest(field ?? "password", entry.Kind, stored: null, isProtected: false);

        // A custom field gives what its type releases: a one-time code its current code, and a type that never leaves nothing.
        if (field is not (null or "password" or "username" or "url" or "notes"))
        {
            type = vault.TypeOfCustom(name, field);

            var release = FieldTypes.Of(type).Release;

            if (release is ReleaseForm.Never or ReleaseForm.UseUnseen || type == FieldType.Reference)
            {
                context.Refuse($"keypaste get: the field '{EditLines.Named(field)}' of '{EditLines.Shown(entryPath)}' {FieldRelease.Refusal(type)}");
                return (ExitCode.UsageError, null);
            }

            if (release == ReleaseForm.CurrentCode)
            {
                return Code(ReadFieldCode(context, vault, name, entryPath, field), type);
            }
        }

        var stored = field switch
        {
            null or "password" => entry.Password,
            "username" => NullIfEmpty(entry.Username),
            "url" => NullIfEmpty(entry.Url),
            "notes" => NullIfEmpty(entry.Notes),
            _ => vault.ReadField(name, field),
        };

        if (stored is null)
        {
            context.Refuse($"keypaste get: '{EditLines.Shown(entryPath)}' has no field '{EditLines.Named(field ?? "password")}'");
            return (ExitCode.NotFound, null);
        }

        var fill = vault.FillPlaceholders(name, stored);
        if (fill is null)
        {
            context.Refuse($"keypaste get: no item '{entryPath}'");
            return (ExitCode.NotFound, null);
        }

        if (fill.Value is not { } secret)
        {
            context.Refuse(
                $"keypaste get: the {field ?? "password"} of '{entryPath}' {fill.Refusal}; keypaste show '{entryPath}' --reveal shows it as the vault holds it");
            return (ExitCode.InternalError, null);
        }

        return (ExitCode.Success, new Given(secret, type, ReleaseForm.Value));
    }

    private static (int Exit, Given? Given) Code((int Exit, string? Code) read, FieldType type = FieldType.OneTimeCode) =>
        (read.Exit, read.Code is { } code ? new Given(code, type, ReleaseForm.CurrentCode) : null);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>Writes an attachment to a new file, refusing any flag that reads a value instead.</summary>
    private static int SaveAttachment(ParseResult line, CliContext context, bool readsValue, string? attachment, string? output)
    {
        if (readsValue)
        {
            context.Refuse($"keypaste get: --attachment saves a file; {CredentialFields.Totp}, --field, --reveal and --timeout read a value instead");
            return ExitCode.UsageError;
        }

        if (attachment is null || output is null)
        {
            context.Refuse("keypaste get: --attachment <name> and -o <file> go together");
            return ExitCode.UsageError;
        }

        var file = Path.GetFullPath(output, context.WorkingDirectory);

        if (File.Exists(file) || Directory.Exists(file))
        {
            context.Refuse($"keypaste get: something is already at '{file}'; keypaste writes only a new file. Choose another path.");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"keypaste get: {locateError}");
            return ExitCode.UsageError;
        }

        var entryPath = line.GetValue(_item)!;

        return VaultSession.Open(path, line, context, vault =>
        {
            if (vault.Find(entryPath) is not { } entry)
            {
                context.Refuse($"keypaste get: no item '{EditLines.Shown(entryPath)}'");
                return ExitCode.NotFound;
            }

            var shown = EditLines.Named(attachment);
            var name = EntryName.Of(entry);

            if (vault.Attachments(name) is not { } held || !held.Any(each => string.Equals(each.Name, attachment, StringComparison.Ordinal)))
            {
                context.Refuse($"keypaste get: '{EditLines.Shown(entry.Path)}' has no attachment '{shown}'");
                return ExitCode.NotFound;
            }

            if (GivenRecord.Write(context, _verb, vault, GivenRecord.ToFile, [(name, CredentialFields.Attachment, $"; attachment {shown}")]) is not { } record)
            {
                return ExitCode.InternalError;
            }

            var saved = vault.SaveAttachment(name, attachment, file, out var failure);

            if (saved != AttachmentSaveOutcome.Saved)
            {
                record.NotGiven();
            }

            switch (saved)
            {
                case AttachmentSaveOutcome.Saved:
                    break;

                case AttachmentSaveOutcome.PathAlreadyExists:
                    context.Refuse($"keypaste get: something is already at '{file}'; keypaste writes only a new file. Choose another path.");
                    return ExitCode.UsageError;

                default:
                    context.Refuse($"keypaste get: could not write '{file}': {failure}");
                    return ExitCode.InternalError;
            }

            EditLines.Done(context, $"saved {shown} from {EditLines.Shown(entry.Path)} to {file}");
            EditJson.Write(context, line.GetValue(CliOptions.Json), ExitCode.Success, writer =>
            {
                writer.WriteString("item", entry.Path);
                writer.WriteString("attachment", attachment);
                writer.WriteString("file", file);
            });
            context.Stderr.WriteLine(OperatingSystem.IsWindows()
                ? "note: the file is not encrypted, and it inherits its directory's permissions; keypaste does not restrict them on Windows."
                : "note: the file is not encrypted, and only you can read it (mode 600).");
            context.Stderr.WriteLine("      Delete it when you are done; keypaste cannot take it back.");
            return ExitCode.Success;
        });
    }

    private static (int Exit, string? Code) ReadFieldCode(CliContext context, Vault vault, EntryName name, string entryPath, string field)
    {
        using var spec = vault.ReadFieldTotp(name, field, out var refusal);
        if (spec is null)
        {
            context.Refuse($"keypaste get: the one-time code in '{EditLines.Named(field)}' of '{EditLines.Shown(entryPath)}' cannot be computed{(refusal is null ? string.Empty : $": {refusal}")}");
            return (refusal is null ? ExitCode.NotFound : ExitCode.InternalError, null);
        }

        return (ExitCode.Success, spec.Code(context.Clock).Value);
    }

    private static (int Exit, string? Code) ReadTotp(CliContext context, Vault vault, EntryName name, string entryPath)
    {
        using var spec = vault.ReadTotp(name, out var refusal);
        if (spec is null)
        {
            context.Refuse(refusal is null
                ? $"keypaste get: '{entryPath}' has no one-time code"
                : $"keypaste get: the one-time code of '{entryPath}' cannot be computed: {refusal}");
            return (refusal is null ? ExitCode.NotFound : ExitCode.InternalError, null);
        }

        return (ExitCode.Success, spec.Code(context.Clock).Value);
    }

    private static int Copy(CliContext context, string secret, int timeoutSeconds, Action failed, Action copied)
    {
        var status = context.Clipboard.TrySet(secret, clearedLater: timeoutSeconds > 0, out var error);
        if (status != ClipboardStatus.Ok)
        {
            failed();

            // Never fall back to printing the secret. A user who wants it on stdout says so.
            context.Refuse(status == ClipboardStatus.NoDisplay
                ? $"keypaste get: {error}. Use --reveal to print it instead."
                : $"keypaste get: could not use the clipboard: {error}. Use --reveal instead.");
            return ExitCode.InternalError;
        }

        copied();

        if (timeoutSeconds == 0)
        {
            context.Stderr.WriteLine("Copied to clipboard. It will not be cleared automatically.");
            return ExitCode.Success;
        }

        return context.ClearCopyAfter("get", TimeSpan.FromSeconds(timeoutSeconds));
    }
}
