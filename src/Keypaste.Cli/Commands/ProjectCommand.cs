using System.CommandLine;
using Keypaste.Core;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>The project verbs: <c>keypaste project &lt;command&gt;</c>.</summary>
internal static class ProjectCommand
{
    internal static Verb Command { get; } = new(
        "project",
        "list, show, set, import, export and compare a project's variables\n\n"
            + "a variable is a field of an item tagged env:<project> (the dev stage) or env:<project>:<stage>, "
            + "editable in KeePassXC. set and import write a new one on --entry, or as its own item "
            + "env/<project>/<KEY>, created tagged. "
            + "to read a value: `keypaste get <item> --field <KEY> --reveal`")
    {
        ProjectListCommand.List, ProjectListCommand.Show, ProjectSetCommand.Command, ProjectRemoveCommand.Command,
        ProjectImportCommand.Command, ProjectExportCommand.Command, ProjectDiffCommand.Command, ProjectTagCommand.Tag, ProjectTagCommand.Untag,
    };

    /// <summary>The stage a command line names with <c>--stage</c>, or with its former name <c>--profile</c>, or null.</summary>
    internal static string? NamedStage(ParseResult line) => line.GetValue(CliOptions.Stage) ?? line.GetValue(CliOptions.FormerProfile);

    /// <summary>The stage a command line names, <c>dev</c> when it names none.</summary>
    /// <returns>False with the reason when the name is not one keypaste resolves, or it is named twice.</returns>
    internal static bool TryStage(ParseResult line, out string stage, out string error)
    {
        if (line.GetValue(CliOptions.Stage) is not null && line.GetValue(CliOptions.FormerProfile) is not null)
        {
            stage = EnvProfileNames.Default;
            error = $"{CliOptions.FormerProfile.Name} is {CliOptions.Stage.Name}'s former name; pass {CliOptions.Stage.Name} alone";
            return false;
        }

        stage = NamedStage(line) ?? EnvProfileNames.Default;
        return EnvProfileNames.IsValid(stage, out error);
    }
}
