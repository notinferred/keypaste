using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>The environment-variable verbs: <c>keypaste env &lt;command&gt;</c>.</summary>
internal static class EnvCommand
{
    internal static Verb Command { get; } = new(
        "env",
        "list, set, import, export and compare a project's variables\n\n"
            + "a variable is a field of an item tagged env:<project> (the dev stage) or env:<project>:<stage>, "
            + "editable in KeePassXC. set and pull write a new one on --entry, or on the stage's home item "
            + "env/<project>/.env, created tagged. to read a value: `keypaste get <item> --field <KEY> --reveal`")
    {
        EnvListCommand.Command, EnvSetCommand.Command, EnvRemoveCommand.Command, EnvPullCommand.Command,
        EnvExportCommand.Command, EnvDiffCommand.Command, EnvTagCommand.Tag, EnvTagCommand.Untag,
    };

    /// <summary>The profile a command line names, <c>dev</c> when it names none; <see cref="StageOf"/> takes a mapped folder's instead.</summary>
    /// <returns>False with the reason when the name is not one keypaste resolves.</returns>
    internal static bool TryProfile(ParseResult line, out string profile, out string error)
    {
        profile = line.GetValue(CliOptions.Profile) ?? EnvProfileNames.Default;
        return EnvProfileNames.IsValid(profile, out error);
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
            error = $"{path} could not be read, so no environment could be found for this directory; name one";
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

    /// <summary>The stage to use in a mapped folder: the one the command line names with <c>-p</c>, else the folder's own.</summary>
    /// <param name="line">The command line.</param>
    /// <param name="named">What <see cref="TryProfile"/> read from it.</param>
    /// <param name="mapping">The folder's mapping.</param>
    /// <returns>The stage.</returns>
    internal static string StageOf(ParseResult line, string named, ProjectMapping mapping) =>
        line.GetValue(CliOptions.Profile) is null ? mapping.Stage : named;

    /// <summary>What a verb that could not infer a project asks for.</summary>
    internal const string NameAProject = "name an environment, as in: keypaste run -p dev acme-api -- npm start";
}
