using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>The project verbs: <c>keypaste project &lt;command&gt;</c>.</summary>
internal static class ProjectCommand
{
    internal static Verb Command { get; } = new(
        "project",
        "list, show, set, import, export and compare a project's variables\n\n"
            + "a variable is a field of an item tagged env:<project> (the dev stage) or env:<project>:<stage>, "
            + "editable in KeePassXC. set and import write a new one on --entry, or on the stage's home item "
            + "env/<project>/.env, created tagged. with no project named, the one projects.json maps this directory to is used. "
            + "to read a value: `keypaste get <item> --field <KEY> --reveal`")
    {
        ProjectListCommand.List, ProjectListCommand.Show, ProjectSetCommand.Command, ProjectRemoveCommand.Command,
        ProjectImportCommand.Command, ProjectExportCommand.Command, ProjectDiffCommand.Command, ProjectTagCommand.Tag, ProjectTagCommand.Untag,
        ProjectUseCommand.Command,
    };

    /// <summary>The stage a command line names with <c>--stage</c>, or with its former name <c>--profile</c>, or null.</summary>
    internal static string? NamedStage(ParseResult line) => line.GetValue(CliOptions.Stage) ?? line.GetValue(CliOptions.FormerProfile);

    /// <summary>The stage a command line names, <c>dev</c> when it names none; <see cref="StageOf"/> takes a mapped folder's instead.</summary>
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

    /// <summary>The project a command line names, else the one <c>projects.json</c> maps the working directory to for this vault.</summary>
    /// <param name="context">Where keypaste's home and the working directory come from.</param>
    /// <param name="vaultPath">The vault in use.</param>
    /// <param name="named">The project the command line names, or null.</param>
    /// <param name="project">The project, when this returns true.</param>
    /// <param name="mapping">The folder's mapping when the project was inferred, else null.</param>
    /// <param name="error">Why none, in words the verb prefixes.</param>
    /// <returns>False when none is named and the directory maps to no one project.</returns>
    internal static bool TryProject(
        CliContext context,
        string vaultPath,
        string? named,
        [NotNullWhen(true)] out string? project,
        out ProjectMapping? mapping,
        out string error)
    {
        mapping = null;
        project = named;
        error = string.Empty;

        if (project is not null)
        {
            return true;
        }

        if (!TryInferProject(context, vaultPath, out mapping, out error))
        {
            return false;
        }

        project = mapping.Project;
        return true;
    }

    /// <summary>The mapping <c>projects.json</c> holds for the working directory, for one vault: its project and stage.</summary>
    /// <param name="context">Where keypaste's home and the working directory come from.</param>
    /// <param name="vaultPath">The vault in use.</param>
    /// <param name="mapping">The mapping, when this returns true.</param>
    /// <param name="error">Why none, in words the verb prefixes.</param>
    /// <param name="notMapped">What to add when no mapping covers the directory.</param>
    /// <returns>False when there is not exactly one.</returns>
    internal static bool TryInferProject(
        CliContext context,
        string vaultPath,
        [NotNullWhen(true)] out ProjectMapping? mapping,
        out string error,
        string notMapped = NameAProject)
    {
        mapping = null;
        var path = KeypasteHome.ProjectsPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));

        if (!ProjectMappings.TryLoad(path, out var mappings))
        {
            error = $"{path} could not be read, so no project could be found for this directory; name one";
            return false;
        }

        if (ProjectInference.TryInfer(mappings, vaultPath, context.WorkingDirectory, out mapping, out error))
        {
            return true;
        }

        if (string.Equals(error, ProjectInference.NotMapped, StringComparison.Ordinal))
        {
            error = $"{error}; {notMapped}";
        }

        return false;
    }

    /// <summary>The stage to use: the one the command line names with <c>--stage</c>, else a mapped folder's own, else <paramref name="named"/>.</summary>
    /// <param name="line">The command line.</param>
    /// <param name="named">What <see cref="TryStage"/> read from it.</param>
    /// <param name="mapping">The folder's mapping, or null when the project was named.</param>
    /// <returns>The stage.</returns>
    internal static string StageOf(ParseResult line, string named, ProjectMapping? mapping) =>
        mapping is not null && NamedStage(line) is null ? mapping.Stage : named;

    /// <summary>A done line's detail, <c> · &lt;project&gt;/&lt;stage&gt;</c>, when the folder chose the project, so a write never lands in its saved stage unsaid; else empty.</summary>
    internal static string FolderDetail(CliContext context, ProjectMapping? mapping, string project, string stage) =>
        mapping is null ? string.Empty : $" {context.ConsoleStyle.Glyph(context.Stderr, Mark.Dot)} {EditLines.Named(project)}/{stage}";

    /// <summary>What a verb that could not infer a project asks for.</summary>
    internal const string NameAProject = "name a project, as in: keypaste run --stage dev acme-api -- npm start";
}
