using System.CommandLine;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>Sets one variable: <c>keypaste project set [project] &lt;KEY&gt;[=value] [--stage &lt;stage&gt;] [--entry &lt;entry&gt;] [--type &lt;type&gt;] [--value-file &lt;file&gt;]</c>.</summary>
/// <remarks>
/// <para>
/// An existing variable is written where it lives; a new one becomes its own item in <c>env/&lt;project&gt;</c>, titled with its
/// name and tagged into the stage, or a field of the item <c>--entry</c> names. <c>--type</c> names its type; without it a new
/// variable's type is guessed and an existing one keeps its own.
/// </para>
/// <para>
/// With a bare <c>KEY</c> the value is read the way every other secret is — hidden, or one line of
/// stdin when piped, after the master password — and <c>--value-file</c> takes it whole from a file. Lines piped beyond the one
/// read are refused (<see cref="WholeInput"/>). The <c>KEY=value</c> form is accepted for
/// scripting; it puts the value in <c>argv</c>, where it is visible in the process list and in
/// shell history, and it says so once on stderr. The warning is one line and names no value: it
/// exists to be read the first time someone types this, not to be scrolled past.
/// </para>
/// <para>
/// The value is never echoed back, on either form.
/// </para>
/// </remarks>
internal static class ProjectSetCommand
{
    private static readonly Argument<string?> _project = Syntax.Optional("project", "the project, or the one this folder's sealed .env.keypaste names");
    private static readonly Argument<string?> _assignment = Syntax.Optional("KEY[=value]", "the variable, and its value unless you are asked for it");
    private static readonly Option<string> _type = Syntax.Value(
        "--type",
        "<type>",
        $"the variable's type: {string.Join(", ", FieldTypes.All.Where(type => EnvStore.IsSettableType(type.Type, out _)).Select(type => type.Token))}; guessed for a new variable when not given");

    internal static CliVerb Command { get; } = new("set", "set a variable, prompting for the value", Execute)
    {
        _project, _assignment, CliOptions.Stages, CliOptions.Entry, _type, ValueFile.Option, GenerateOption.Options, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int Execute(ParseResult line, CliContext context)
    {
        if (!GenerateOption.TryRead(line, out var recipe, out var recipeError))
        {
            context.Refuse($"keypaste project set: {recipeError}");
            return ExitCode.UsageError;
        }

        if (!ProjectCommand.TryStage(line, out var named, out var stageError))
        {
            context.Refuse($"keypaste project set: {stageError}");
            return ExitCode.UsageError;
        }

        // The project is the first operand only when both are given.
        var (namedProject, assignment) = line.GetValue(_assignment) is { } second
            ? (line.GetValue(_project), second)
            : (null, line.GetValue(_project));

        if (assignment is null)
        {
            context.Refuse("keypaste project set: expected KEY[=value]");
            return ExitCode.UsageError;
        }

        // Split on the first '=' only, so a value containing one survives intact.
        var equals = assignment.IndexOf('=');
        var key = equals < 0 ? assignment : assignment[..equals];
        var inlineValue = equals < 0 ? null : assignment[(equals + 1)..];

        if (key.Length == 0)
        {
            context.Refuse("keypaste project set: the variable name cannot be empty");
            return ExitCode.UsageError;
        }

        if (recipe is not null && inlineValue is not null)
        {
            context.Refuse(
                "keypaste project set: give a value or --generate, not both");
            return ExitCode.UsageError;
        }

        var valueFile = line.GetValue(ValueFile.Option);

        if (valueFile is not null && (inlineValue is not null || recipe is not null))
        {
            context.Refuse(inlineValue is not null
                ? "keypaste project set: give a value or --value-file, not both"
                : "keypaste project set: --value-file and --generate both give the value; use one");
            return ExitCode.UsageError;
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            context.Refuse($"keypaste project set: {locateError}");
            return ExitCode.UsageError;
        }

        if (!ProjectCommand.TryProject(context, namedProject, out var project, out var folderFile, out var projectError))
        {
            context.Refuse($"keypaste project set: {projectError}");
            return ExitCode.UsageError;
        }

        FieldType? type = null;

        if (line.GetValue(_type) is { } token)
        {
            if (!FieldTypes.TryParse(token, out var parsed))
            {
                context.Refuse($"keypaste project set: '{EntryNameSanitizer.Sanitize(token).Text}' is not a type; use one of {string.Join(", ", FieldTypes.All.Where(each => EnvStore.IsSettableType(each.Type, out _)).Select(each => each.Token))}");
                return ExitCode.UsageError;
            }

            if (!EnvStore.IsSettableType(parsed, out var unsettable))
            {
                context.Refuse($"keypaste project set: {unsettable}");
                return ExitCode.UsageError;
            }

            type = parsed;
        }

        var unread = ExitCode.Success;
        using var fromFile = valueFile is null ? null : ValueFile.Read(context, "project set", valueFile, out unread);

        if (unread != ExitCode.Success)
        {
            return unread;
        }

        var profile = named;
        var readsValue = inlineValue is null && recipe is null && fromFile is null;

        var edit = new EnvSetKey(project, profile, key, line.GetValue(CliOptions.Entry), null, type);
        var json = line.GetValue(CliOptions.Json);

        var guessesPrivateKey = false;

        EnvSetKey Given(string value)
        {
            guessesPrivateKey = type is null && FieldTypeGuesser.Guess(key, value, isProtected: false) == FieldType.PrivateKey;
            return edit with { Value = NewSecret.Of(value) };
        }

        // Said here because the guess is made where the vault is, and `run` then refuses the whole project.
        int Say(EditDone done, string into, string detail, CliContext asked)
        {
            var exit = Done(done, into, profile, recipe, detail, asked);

            if (guessesPrivateKey && done.Keys[0].Change == EnvWriteChange.New)
            {
                asked.Stderr.WriteLine($"note: {key} holds a private key, so it is typed private-key and keypaste run refuses the project. If a command needs it, set it again with --type secret.");
            }

            return exit;
        }

        EnvSetKey? Read(CliContext asked)
        {
            if (inlineValue is not null)
            {
                // Said once, where it happened, without the value in it.
                asked.Stderr.WriteLine(
                    "warning: the value came from the command line, where your shell records it");
                return Given(inlineValue);
            }

            if (recipe is { } wanted)
            {
                return edit with { Value = NewSecret.Generated(wanted) };
            }

            if (fromFile is not null)
            {
                return Given(new string(fromFile.Value));
            }

            // Prompted after the vault is reached, so the piped protocol stays one line per prompt, in
            // the order they are asked: the master password first, then the value.
            if (!WholeInput.TryRead(asked, "project set", $"Value for {key}: ", ValueFile.ForSeveralLines, out var typed))
            {
                return null;
            }

            using var secret = typed;

            if (secret is null)
            {
                asked.Refuse($"keypaste project set: {SetCommand.NoValueGiven}");
                return null;
            }

            return Given(new string(secret.Value));
        }

        var folder = string.Empty;
        var route = new OwnerRoute(
            "project set",
            Read,
            (done, asked) => EditJson.Write(asked, json, done, Say(done, done.Project ?? project, ProjectCommand.FolderDetail(asked, folderFile, done.Project ?? project, profile), asked), done.Project ?? project, profile))
        {
            Folder = folderFile,
            ForMoreInput = readsValue ? ValueFile.ForSeveralLines : null,
        };

        return VaultSession.OpenHeld(path, line, context, route, vault =>
        {
            if (!ProjectCommand.TryVerified(context, path, vault, folderFile, project, out project, out var unverified))
            {
                context.Refuse($"keypaste project set: {unverified}");
                return ExitCode.UsageError;
            }

            edit = edit with { Project = project };
            folder = ProjectCommand.FolderDetail(context, folderFile, project, profile);
            var check = TerminalEdits.Check(vault, edit, EditLines.Scene(context));
            if (check.Refusal is { } refused)
            {
                return EditLines.Refuse(context, "project set", refused);
            }

            if (Read(context) is not { } full)
            {
                return ExitCode.UsageError;
            }

            if (WholeInput.RefusesMore(context, "project set", readsValue ? ValueFile.ForSeveralLines : ValueFile.OnlyTheMasterPassword))
            {
                return ExitCode.UsageError;
            }

            var result = TerminalEdits.Apply(vault, TerminalEdits.Generate(full), EditLines.Scene(context), shown: null);
            if (result.Refusal is { } late)
            {
                return EditLines.Refuse(context, "project set", late);
            }

            if (result.Done!.Outcome != EditOutcome.Unchanged)
            {
                vault.Save();
            }

            return EditJson.Write(context, json, result.Done, Say(result.Done, project, folder, context), project, profile);
        });
    }

    /// <summary>Says which item the variable is on, and whether that item was created, never the value.</summary>
    internal static int Done(EditDone done, string project, string profile, SecretRecipe? recipe, string folder, CliContext context)
    {
        var written = done.Keys[0];
        var where = EntryName.Shown(written.Entry);
        var generated = recipe is { } used
            ? $" ({used.Describe("value")} generated)"
            : string.Empty;

        context.Stderr.WriteLine(written.Change switch
        {
            EnvWriteChange.Unchanged => $"{where} already holds that value for {written.Key}; nothing was written",
            EnvWriteChange.New when done.CreatesItem => $"Set {written.Key} on {where}, created and tagged {ProjectTagFor(project, profile)}{generated}",
            EnvWriteChange.New => $"Set {written.Key} on {where}{generated}",
            _ => $"Updated {written.Key} on {where} (previous value kept in item history){generated}",
        } + folder);

        return ExitCode.Success;
    }

    private static string ProjectTagFor(string project, string environment) =>
        ProjectTag.TryFor(project, environment, out var tag, out _) ? tag : string.Empty;
}
