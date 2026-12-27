using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Removes one variable: <c>keypaste project rm &lt;project&gt; &lt;KEY&gt; [--stage &lt;stage&gt;] [--entry &lt;entry&gt;]</c>.</summary>
/// <remarks>The field leaves the entry tagged into the stage, whose history keeps the value; no entry is deleted.</remarks>
internal static class ProjectRemoveCommand
{
    private static readonly Argument<string> _project = Syntax.Operand("project", "the project");
    private static readonly Argument<string> _key = Syntax.Operand("KEY", "the variable");

    internal static CliVerb Command { get; } = new("rm", "remove a variable", Execute)
    {
        _project, _key, CliOptions.Stages, CliOptions.Entry, CliOptions.Yes, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        if (!ProjectCommand.TryStage(line, out var profile, out var stageError))
        {
            context.Refuse($"keypaste project rm: {stageError}");
            return ExitCode.UsageError;
        }

        var project = line.GetValue(_project)!;
        var key = line.GetValue(_key)!;
        var assumeYes = line.GetValue(CliOptions.Yes);
        var json = line.GetValue(CliOptions.Json);

        // Same rule as `keypaste rm`: a piped run must ask for the deletion explicitly rather than
        // have a confirmation answered by whatever the next line of stdin happens to be.
        if (!assumeYes && !context.Prompt.IsInteractive)
        {
            context.Refuse("keypaste project rm: --yes is required when stdin is not a terminal");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"keypaste project rm: {locateError}");
            return ExitCode.UsageError;
        }

        var edit = new EnvRemoveKey(project, profile, key, line.GetValue(CliOptions.Entry));
        var route = new OwnerRoute("project rm", _ => edit, (done, asked) => EditJson.Write(asked, json, done, Done(done, asked), project, profile));

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            var check = TerminalEdits.Check(vault, edit, EditLines.Scene(context));
            if (check.Refusal is { } refused)
            {
                return EditLines.Refuse(context, "project rm", refused);
            }

            if (!assumeYes)
            {
                var answer = context.Prompt.ReadLine($"Remove {key} from {check.Preview!.Item}? {EditLines.Fate(vault, check.Preview.Entry!, "Its value stays in the item's history.")} [y/N] ");
                if (!EditLines.Confirmed(answer))
                {
                    context.Refuse("Cancelled.");
                    return ExitCode.Refused;
                }
            }

            var result = TerminalEdits.Apply(vault, edit, EditLines.Scene(context), shown: null);
            if (result.Refusal is { } late)
            {
                return EditLines.Refuse(context, "project rm", late);
            }

            vault.Save();
            return EditJson.Write(context, json, result.Done!, Done(result.Done!, context), project, profile);
        });
    }

    /// <summary>Says which item the variable left, and where its value stays.</summary>
    internal static int Done(EditDone done, CliContext context)
    {
        context.Stderr.WriteLine($"Removed {done.Names[0]} from {EntryName.Shown(done.Entry!)}{(done.HistoryDropped ? string.Empty : " (its value stays in the item's history, or in Trash with an item left holding nothing else)")}");
        return ExitCode.Success;
    }
}
