using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Shows one item's fields, attachments and tags: <c>keypaste show &lt;item&gt; [--reveal]</c>.</summary>
/// <remarks>
/// Without <c>--reveal</c> every value is masked, the username and URL included, and no custom field
/// is read. Revealed text is drawn through <see cref="DisplayTextSanitizer"/>, so a value
/// that could misrepresent itself on a terminal is cleaned there and told on stderr; only
/// <c>--json</c> carries the values as the vault holds them. An item with a TOTP lists <c>totp</c> with
/// no value even then, since its code is computed only when <c>keypaste get &lt;item&gt; totp</c> asks.
/// Attachments are listed by name and size; their content is saved only by <c>get --attachment</c>.
/// </remarks>
internal static class ShowCommand
{
    private const string _mask = "********";

    private static readonly Argument<string> _item = Syntax.Operand("item", "the item's name");
    private static readonly Option<bool> _reveal = Syntax.Flag("--reveal", "show hidden values too");

    internal static CliVerb Command { get; } = new("show", "show an item's fields, attachments and tags; secrets with --reveal", Execute)
    {
        _item, _reveal, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    /// <summary>One field as shown: its name in the vault, its label, whether it is custom, its type and what that type gives this terminal, and its value when read.</summary>
    private sealed record ShownField(string Name, string Label, EntryField? Custom, FieldType Type, ReleaseForm Release, VaultValue<string>? Value);

    private static int Execute(ParseResult line, CliContext context)
    {
        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"keypaste show: {locateError}");
            return ExitCode.UsageError;
        }

        var entryPath = line.GetValue(_item)!;
        var reveal = line.GetValue(_reveal);
        var json = line.GetValue(CliOptions.Json);

        return VaultSession.Open(path, line, context, vault =>
        {
            if (vault.Find(entryPath) is not { } entry)
            {
                context.Refuse($"keypaste show: no item '{EditLines.Shown(entryPath)}'");
                return ExitCode.NotFound;
            }

            var name = EntryName.Of(entry);
            var tags = vault.Tags(name) ?? [];
            var fields = Fields(vault, entry, reveal, context);
            var attachments = vault.Attachments(name) ?? [];

            if (GivenRecord.Write(context, "keypaste show", vault, GivenRecord.ToOutput, [.. fields.Select(field => field.Value).OfType<VaultValue<string>>()]) is not { } record)
            {
                return ExitCode.InternalError;
            }

            IReadOnlyList<string> notes = [];

            var exit = record.Print(output =>
            {
                if (json)
                {
                    WriteJson(output, entry, tags, fields, record, attachments);
                }
                else
                {
                    notes = WriteText(output, context, entry, tags, fields, record, attachments, reveal);
                }
            });

            if (exit == ExitCode.Success)
            {
                foreach (var note in notes)
                {
                    context.Stderr.WriteLine(note);
                }
            }

            return exit;
        });
    }

    /// <summary>The standard fields that hold something, in the order agents name them, then <c>totp</c> with no value, then every custom field.</summary>
    /// <remarks>
    /// A custom field's value is read only when it will be printed. One KeePassXC made under a standard
    /// name in another case, such as <c>password</c>, has no value core reads, so it stays masked.
    /// </remarks>
    private static List<ShownField> Fields(Vault vault, VaultEntry entry, bool reveal, CliContext context)
    {
        (string Name, string Label)[] standard = [("username", "username"), ("password", "password"), ("url", "URL"), ("notes", "notes")];

        var name = EntryName.Of(entry);

        static ReleaseForm Release(FieldType type) => FieldTypes.Of(type).Release;

        ShownField Standard(string field, string label, VaultValue<string>? value)
        {
            // totp names the item's current code.
            var type = FieldTypes.OfRequest(field, entry.Kind, stored: null, isProtected: false);
            return new ShownField(field, label, null, type, field == CredentialFields.Totp ? ReleaseForm.CurrentCode : Release(type), value);
        }

        // A field that is a reference is shown as one, with what its source's type gives this terminal, and only its source's value.
        ShownField? Referred(string field, string label, EntryField? custom)
        {
            if (vault.FollowReference(name, field) is not { } followed)
            {
                return null;
            }

            var release = followed.Refusal is null ? Release(followed.Type) : ReleaseForm.Never;
            var value = reveal ? VaultValues.Followed(followed, name, field, context.Clock, out _) : null;
            return new ShownField(field, label, custom, FieldType.Reference, value is null && reveal ? ReleaseForm.Never : release, value);
        }

        ShownField Custom(EntryField field)
        {
            var type = vault.TypeOfCustom(name, field.Name);
            var release = Release(type);
            return new ShownField(field.Name, field.Name, field, type, release, reveal && !FieldNameRules.IsStandard(field.Name) ? Revealed(vault, name, field.Name, type, release, context) : null);
        }

        return
        [
            .. standard
                .Select(field => (field.Name, field.Label, Value: VaultValues.Standard(entry, field.Name)))
                .Where(field => field.Value is not null)
                .Select(field => (VaultValues.IsReference(entry, field.Name) ? Referred(field.Name, field.Label, null) : null) ?? Standard(field.Name, field.Label, reveal ? field.Value : null)),
            .. vault.MayHoldTotp(name) ? [Standard(CredentialFields.Totp, CredentialFields.Totp, null)] : Array.Empty<ShownField>(),
            .. (vault.Fields(name) ?? []).Select(field => Referred(field.Name, field.Name, field) ?? Custom(field)),
        ];
    }

    /// <summary>A custom field as its type releases it: its value, a one-time code's current code, or nothing for a type that never leaves.</summary>
    private static VaultValue<string>? Revealed(Vault vault, EntryName name, string field, FieldType type, ReleaseForm release, CliContext context)
    {
        switch (release)
        {
            case ReleaseForm.CurrentCode:
                return VaultValues.Code(vault, name, field, context.Clock, out _);
            case ReleaseForm.Value when type != FieldType.Reference:
                return VaultValues.Custom(vault, name, field);
            default:
                return null;
        }
    }

    private static void WriteJson(TextWriter output, VaultEntry entry, IReadOnlyList<string> tags, List<ShownField> fields, GivenRecord record, IReadOnlyList<EntryAttachment> attachments)
    {
        CliJson.WriteObject(output, writer =>
        {
            writer.WriteString("path", entry.Path);
            writer.WriteString("group", entry.GroupPath);
            writer.WriteString("title", entry.Title);

            writer.WriteStartArray("tags");
            foreach (var tag in tags)
            {
                writer.WriteStringValue(tag);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("fields");
            foreach (var field in fields)
            {
                writer.WriteStartObject();
                writer.WriteString("name", field.Name);
                writer.WriteString("type", FieldTypes.Token(field.Type));
                writer.WriteString("release", FieldTypes.ReleaseToken(field.Release));
                writer.WriteBoolean("standard", field.Custom is null);

                if (field.Custom is { } custom)
                {
                    writer.WriteBoolean("readonly", custom.IsReadOnly);
                }

                if (field.Value is { } value)
                {
                    writer.WriteString("value", value.GivenBy(record));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("attachments");
            foreach (var attachment in attachments)
            {
                writer.WriteStartObject();
                writer.WriteString("name", attachment.Name);
                writer.WriteString("type", FieldTypes.Token(EntryAttachment.Type));
                writer.WriteString("release", FieldTypes.ReleaseToken(FieldTypes.Of(EntryAttachment.Type).Release));
                writer.WriteNumber("size", attachment.Size);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    /// <returns>What standard error is told once all of it is out.</returns>
    private static List<string> WriteText(TextWriter writer, CliContext context, VaultEntry entry, IReadOnlyList<string> tags, List<ShownField> fields, GivenRecord record, IReadOnlyList<EntryAttachment> attachments, bool reveal)
    {
        var style = context.ConsoleStyle;

        var (shownPath, namesAltered) = ListCommand.Safe(entry.Path);
        writer.WriteLine(shownPath);

        if (tags.Count > 0)
        {
            var shownTags = tags.Select(tag => EntryNameSanitizer.Sanitize(tag)).ToList();
            namesAltered |= shownTags.Any(tag => tag.WasAltered);
            writer.WriteLine($"{style.Paint(context.Stdout, Tone.Muted, "tags:")} {string.Join(", ", shownTags.Select(tag => tag.Text))}");
        }

        var labels = fields.Select(field => field.Custom is null ? new SanitizedName(field.Label, false) : EntryNameSanitizer.Sanitize(field.Label)).ToList();
        namesAltered |= labels.Any(label => label.WasAltered);

        var width = labels.Count == 0 ? 0 : labels.Max(label => label.Text.Length);
        var indent = new string(' ', 2 + width + 2);
        var valuesAltered = false;

        for (var i = 0; i < fields.Count; i++)
        {
            var lines = new[] { _mask };

            if (fields[i].Value?.GivenBy(record) is { } value)
            {
                var shown = DisplayTextSanitizer.Sanitize(value, Math.Max(value.Length, 1));
                valuesAltered |= shown.WasAltered;
                lines = shown.Text.Split('\n');
            }

            var flags = fields[i].Custom is { } custom
                ? "  " + style.Paint(context.Stdout, Tone.Muted, FieldTypes.Word(fields[i].Type) + (custom.IsTypeGuessed ? ", guessed" : string.Empty) + (custom.IsReadOnly ? ", read-only" : string.Empty))
                : string.Empty;

            writer.WriteLine($"  {labels[i].Text.PadRight(width)}  {lines[0]}{(lines.Length == 1 ? flags : string.Empty)}");

            for (var j = 1; j < lines.Length; j++)
            {
                writer.WriteLine($"{indent}{lines[j]}{(j == lines.Length - 1 ? flags : string.Empty)}");
            }
        }

        if (attachments.Count > 0)
        {
            var shownAttachments = attachments.Select(attachment => EntryNameSanitizer.Sanitize(attachment.Name)).ToList();
            namesAltered |= shownAttachments.Any(attachment => attachment.WasAltered);
            var attachmentWidth = shownAttachments.Max(attachment => attachment.Text.Length);

            writer.WriteLine(style.Paint(context.Stdout, Tone.Muted, "attachments:"));

            for (var i = 0; i < attachments.Count; i++)
            {
                writer.WriteLine($"  {shownAttachments[i].Text.PadRight(attachmentWidth)}  {attachments[i].SizeText}");
            }
        }

        var notes = new List<string>();

        if (namesAltered)
        {
            notes.Add("note: a displayed name is not what the vault holds. Use --json to see it.");
        }

        if (valuesAltered)
        {
            notes.Add("note: a displayed value is not what the vault holds. Use --json --reveal to see it.");
        }

        if (!reveal && fields.Count > 0)
        {
            notes.Add(style.Paint(context.Stderr, Tone.Muted, "values are hidden; --reveal prints them"));
        }

        if (fields.Any(field => field.Custom is null && field.Name == CredentialFields.Totp))
        {
            notes.Add(style.Paint(context.Stderr, Tone.Muted, $"keypaste get {shownPath} totp gives the current one-time code"));
        }

        return notes;
    }
}
