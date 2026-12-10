using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// Puts an entry in a project's stage, or takes it out, through the entry's own KeePass tag:
/// <c>keypaste project tag|untag [project] &lt;entry&gt; [--stage &lt;stage&gt;]</c>.
/// </summary>
/// <remarks>
/// The tag is <c>env:&lt;project&gt;</c> for <c>dev</c> and <c>env:&lt;project&gt;:&lt;stage&gt;</c>
/// otherwise, which KeePassXC shows and edits as an ordinary tag. Each change is one edit
/// with one revision. Before it is written the verb names the stage it reaches and the fields
/// that join or leave, never a value, and asks.
/// </remarks>
internal static class ProjectTagCommand
{
    private static readonly Argument<string?> _project = Syntax.Optional("project", "the project, or the one this folder's sealed .env.keypaste names");
    private static readonly Argument<string?> _item = Syntax.Optional("item", "the item");

    internal static CliVerb Tag { get; } = new("tag", "put an item in a project's stage through its env: tag", (line, context) => Execute(line, context, tagging: true))
    {
        _project, _item, CliOptions.Stages, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    internal static CliVerb Untag { get; } = new("untag", "take it out again", (line, context) => Execute(line, context, tagging: false))
    {
        _project, _item, CliOptions.Stages, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context, bool tagging)
    {
        var verb = tagging ? "tag" : "untag";

        // The project is the first operand only when both are given.
        var (namedProject, entryPath) = line.GetValue(_item) is { } second
            ? (line.GetValue(_project), second)
            : (null, line.GetValue(_project));

        if (entryPath is null)
        {
            return Fail(context, verb, "expected <item>");
        }

        if (!ProjectCommand.TryStage(line, out var named, out var stageError))
        {
            return Fail(context, verb, stageError);
        }

        var assumeYes = line.GetValue(CliOptions.Yes);
        var json = line.GetValue(CliOptions.Json);

        // Same rule as `rm`: a piped run asks for the change explicitly rather than have a
        // confirmation answered by whatever the next line of stdin happens to be.
        if (!assumeYes && !context.Prompt.IsInteractive)
        {
            return Fail(context, verb, "--yes is required when stdin is not a terminal");
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Fail(context, verb, locateError);
        }

        if (!ProjectCommand.TryProject(context, namedProject, out var project, out var folderFile, out var projectError))
        {
            return Fail(context, verb, projectError);
        }

        var environment = named;

        if (!ProjectTag.TryFor(project, environment, out _, out var tagError))
        {
            return Fail(context, verb, tagError);
        }

        var edit = new TagItem(project, environment, entryPath, tagging);
        var route = new OwnerRoute($"project {verb}", _ => edit, (done, asked) => EditJson.Write(asked, json, done, Done(done, done.Project ?? project, environment, asked), done.Project ?? project, environment)) { Folder = folderFile };

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            if (!ProjectCommand.TryVerified(context, path, vault, folderFile, project, out project, out var unverified))
            {
                return Fail(context, verb, unverified);
            }

            edit = edit with { Project = project };
            var check = TerminalEdits.Check(vault, edit, EditLines.Scene(context));
            if (check.Refusal is { } refused)
            {
                return EditLines.Refuse(context, $"project {verb}", refused);
            }

            if (check.Unchanged is { } unchanged)
            {
                return EditJson.Write(context, json, unchanged, Done(unchanged, project, environment, context), project, environment);
            }

            foreach (var sentence in check.Preview!.TagSentences)
            {
                context.Stderr.WriteLine(sentence);
            }

            if (!assumeYes)
            {
                var answer = context.Prompt.ReadLine($"{(tagging ? "Tag" : "Untag")} {check.Preview.Item}? [y/N] ");
                if (!EditLines.Confirmed(answer))
                {
                    context.Stderr.WriteLine("Cancelled; nothing was written.");
                    return ExitCode.Refused;
                }
            }

            var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);
            if (result.Refusal is { } late)
            {
                return EditLines.Refuse(context, $"project {verb}", late);
            }

            vault.Save();
            return EditJson.Write(context, json, result.Done!, Done(result.Done!, project, environment, context), project, environment);
        });
    }

    /// <summary>Says which tags the item gained or lost, or that it was already where it was asked to be.</summary>
    internal static int Done(EditDone done, string project, string environment, CliContext context)
    {
        var style = context.ConsoleStyle;
        var where = $"{Shown(project)}/{environment}";
        var mark = style.Paint(context.Stderr, Tone.Ok, style.Glyph(context.Stderr, Mark.Done));

        context.Stderr.WriteLine(done.Outcome switch
        {
            EditOutcome.Unchanged when done.Action == EditAction.EnvTag => $"{Shown(done.Item)} is already in {where}; nothing was written",
            EditOutcome.Unchanged => $"{Shown(done.Item)} is not in {where}; nothing was written",
            EditOutcome.Tagged => $"  {mark} tagged {Shown(done.Item)} {done.Names[0]}",
            _ => $"  {mark} untagged {Shown(done.Item)} {string.Join(", ", done.Names)}",
        });

        return ExitCode.Success;
    }

    private static string Shown(string path) => EntryNameSanitizer.SanitizePath(path).Text;

    private static int Fail(CliContext context, string verb, string message)
    {
        context.Stderr.WriteLine($"keypaste project {verb}: {message}");
        return ExitCode.UsageError;
    }
}
