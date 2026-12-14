using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Removes one variable: <c>keypaste project rm [project] &lt;KEY&gt; [--stage &lt;stage&gt;] [--entry &lt;entry&gt;]</c>.</summary>
/// <remarks>The field leaves the entry tagged into the stage, whose history keeps the value; no entry is deleted.</remarks>
internal static class ProjectRemoveCommand
{
    private static readonly Argument<string?> _project = Syntax.Optional("project", "the project, or the one this folder's sealed .env.keypaste names");
    private static readonly Argument<string?> _key = Syntax.Optional("KEY", "the variable");

    internal static CliVerb Command { get; } = new("rm", "remove a variable", Execute)
    {
        _project, _key, CliOptions.Stages, CliOptions.Entry, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        if (!ProjectCommand.TryStage(line, out var named, out var stageError))
        {
            context.Stderr.WriteLine($"keypaste project rm: {stageError}");
            return ExitCode.UsageError;
        }

        // The project is the first operand only when both are given.
        var (namedProject, key) = line.GetValue(_key) is { } second
            ? (line.GetValue(_project), second)
            : (null, line.GetValue(_project));

        if (key is null)
        {
            context.Stderr.WriteLine("keypaste project rm: expected KEY");
            return ExitCode.UsageError;
        }
        var assumeYes = line.GetValue(CliOptions.Yes);
        var json = line.GetValue(CliOptions.Json);

        // Same rule as `keypaste rm`: a piped run must ask for the deletion explicitly rather than
        // have a confirmation answered by whatever the next line of stdin happens to be.
        if (!assumeYes && !context.Prompt.IsInteractive)
        {
            context.Stderr.WriteLine("keypaste project rm: --yes is required when stdin is not a terminal");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Stderr.WriteLine($"keypaste project rm: {locateError}");
            return ExitCode.UsageError;
        }

        if (!ProjectCommand.TryProject(context, namedProject, out var project, out var folderFile, out var projectError))
        {
            context.Stderr.WriteLine($"keypaste project rm: {projectError}");
            return ExitCode.UsageError;
        }

        var profile = named;

        var edit = new EnvRemoveKey(project, profile, key, line.GetValue(CliOptions.Entry));
        var folder = string.Empty;
        var route = new OwnerRoute("project rm", _ => edit, (done, asked) => EditJson.Write(asked, json, done, Done(done, ProjectCommand.FolderDetail(asked, folderFile, done.Project ?? project, profile), asked), done.Project ?? project, profile))
        {
            Folder = folderFile,
        };

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            if (!ProjectCommand.TryVerified(context, path, vault, folderFile, project, out project, out var unverified))
            {
                context.Stderr.WriteLine($"keypaste project rm: {unverified}");
                return ExitCode.UsageError;
            }

            edit = edit with { Project = project };
            folder = ProjectCommand.FolderDetail(context, folderFile, project, profile);
            var check = TerminalEdits.Check(vault, edit, EditLines.Scene(context));
            if (check.Refusal is { } refused)
            {
                return EditLines.Refuse(context, "project rm", refused);
            }

            if (!assumeYes)
            {
                var answer = context.Prompt.ReadLine($"Remove {key} from {check.Preview!.Item}? Its value stays in the item's history. [y/N] ");
                if (!EditLines.Confirmed(answer))
                {
                    context.Stderr.WriteLine("Cancelled.");
                    return ExitCode.Refused;
                }
            }

            var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);
            if (result.Refusal is { } late)
            {
                return EditLines.Refuse(context, "project rm", late);
            }

            vault.Save();
            return EditJson.Write(context, json, result.Done!, Done(result.Done!, folder, context), project, profile);
        });
    }

    /// <summary>Says which item the variable left, and that its value stays in that item's history.</summary>
    internal static int Done(EditDone done, string folder, CliContext context)
    {
        context.Stderr.WriteLine($"Removed {done.Names[0]} from {EntryName.Shown(done.Entry!)} (its value stays in the item's history, or in Trash with an item left holding nothing else){folder}");
        return ExitCode.Success;
    }
}
