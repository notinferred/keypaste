using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Removes an item, or one of its parts: <c>keypaste rm &lt;item&gt; [--field F | --attachment A]</c>.</summary>
/// <remarks>
/// <para>
/// An item goes to the Trash when the vault keeps one, and is asked about first. A field or an attachment stays in the
/// item's history, as KeePassXC's own edit keeps it, so nothing is asked.
/// </para>
/// <para>
/// Removing an attachment is not one of the edits sent to the app, so it is refused while
/// the app holds the vault; removing an item or a field is sent to it to allow.
/// </para>
/// </remarks>
internal static class RemoveCommand
{
    /// <summary>What an attachment removal says when the vault's history limits dropped the revision it made.</summary>
    private const string _notKept = "too large for this vault's history to keep the item as it was";

    private static readonly Argument<string> _item = Syntax.Operand("item", "the item's name");
    private static readonly Option<string> _field = Syntax.Value("--field", "name", "remove this custom field instead; its value stays in history");
    private static readonly Option<string> _attachment = Syntax.Value("--attachment", "name", "remove this attachment instead; history keeps it");

    internal static CliVerb Command { get; } = new("rm", "remove an item, or one of its fields or attachments", Execute)
    {
        _item, _field, _attachment, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        var entryPath = line.GetValue(_item)!;
        var field = line.GetValue(_field);
        var attachment = line.GetValue(_attachment);

        if (field is not null && attachment is not null)
        {
            context.Stderr.WriteLine("keypaste rm: remove a field or an attachment, one at a time");
            return CliApp.ExitUsageError;
        }

        if (field is not null && !FieldNameRules.IsWritable(field, out var nameError))
        {
            context.Stderr.WriteLine($"keypaste rm: {nameError}");
            return CliApp.ExitUsageError;
        }

        var assumeYes = line.GetValue(CliOptions.Yes);
        var json = line.GetValue(CliOptions.Json);

        // A delete is not something to have answered by whatever the next line of stdin happens
        // to be, so a piped run says so explicitly; in a vault with no recycle bin it cannot be undone.
        if (field is null && attachment is null && !assumeYes && !context.Prompt.IsInteractive)
        {
            context.Stderr.WriteLine("keypaste rm: --yes is required when stdin is not a terminal");
            return CliApp.ExitUsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Stderr.WriteLine($"keypaste rm: {locateError}");
            return CliApp.ExitUsageError;
        }

        if (field is not null)
        {
            return RemoveField(path, line, context, new RemoveField(entryPath, field), json);
        }

        if (attachment is not null)
        {
            return RemoveAttachment(path, line, context, entryPath, attachment);
        }

        var edit = new RemoveItem(entryPath);
        var route = new OwnerRoute("rm", _ => edit, (done, asked) => EditJson.Write(asked, json, done, Done(done, asked)));

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            var check = TerminalEdits.Check(vault, edit, EditLines.Scene(context));
            if (check.Refusal is { } refused)
            {
                return EditLines.Refuse(context, "rm", refused);
            }

            if (!assumeYes)
            {
                // Asked before the act, so it has to come from the vault rather than from what
                // keypaste would prefer to be true: one vault has a recycle bin and another does
                // not, and only one of those deletes can be undone.
                var answer = context.Prompt.ReadLine(check.Preview!.Recycles
                    ? $"Move '{entryPath}' to the Trash? [y/N] "
                    : $"Remove '{entryPath}'? This vault has no Trash. [y/N] ");
                if (!EditLines.Confirmed(answer))
                {
                    context.Stderr.WriteLine("Cancelled.");
                    return CliApp.ExitRefused;
                }
            }

            var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);
            if (result.Refusal is { } late)
            {
                return EditLines.Refuse(context, "rm", late);
            }

            vault.Save();
            return EditJson.Write(context, json, result.Done!, Done(result.Done!, context));
        });
    }

    /// <summary>Says what was removed and where it went, after the act, so a vault edited between the question and the answer cannot make it wrong.</summary>
    internal static int Done(EditDone done, CliContext context) => done.Outcome switch
    {
        EditOutcome.FieldRemoved => EditLines.Done(context, $"removed {EditLines.Named(done.Names[0])} from {EditLines.Shown(done.Item)}", "its value stays in history"),
        EditOutcome.Recycled => EditLines.Done(context, $"moved {EditLines.Shown(done.Item)} to the Trash"),
        _ => EditLines.Done(context, $"removed {EditLines.Shown(done.Item)}", "this vault has no Trash"),
    };

    private static int RemoveField(string path, ParseResult line, CliContext context, RemoveField edit, bool json)
    {
        var route = new OwnerRoute("rm", _ => edit, (done, asked) => EditJson.Write(asked, json, done, Done(done, asked)));

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);
            if (result.Refusal is { } refused)
            {
                return EditLines.Refuse(context, "rm", refused);
            }

            vault.Save();
            return EditJson.Write(context, json, result.Done!, Done(result.Done!, context));
        });
    }

    private static int RemoveAttachment(string path, ParseResult line, CliContext context, string entryPath, string attachment)
    {
        return VaultSession.OpenHeld(path, line, context, vault =>
        {
            if (vault.Find(entryPath) is not { } entry)
            {
                context.Stderr.WriteLine($"keypaste rm: no item '{EditLines.Shown(entryPath)}'");
                return CliApp.ExitNotFound;
            }

            bool removed;
            bool kept;

            try
            {
                removed = vault.RemoveAttachment(EntryName.Of(entry), attachment, out kept);
            }
            catch (VaultException ex)
            {
                context.Stderr.WriteLine($"keypaste rm: {ex.Message}");
                return CliApp.ExitUsageError;
            }

            if (!removed)
            {
                context.Stderr.WriteLine($"keypaste rm: '{EditLines.Shown(entry.Path)}' has no attachment '{EditLines.Named(attachment)}'");
                return CliApp.ExitNotFound;
            }

            vault.Save();
            return EditLines.Done(context, $"removed {EditLines.Named(attachment)} from {EditLines.Shown(entry.Path)}", kept ? "it stays in history" : _notKept);
        });
    }
}
