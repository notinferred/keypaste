using System.CommandLine;
using System.Text.Json;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>
/// Lists projects, <c>keypaste project ls [--json]</c>, and shows one,
/// <c>keypaste project show [project] [--stage &lt;stage&gt;] [--stages] [--json]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Names only, never values — exactly like <c>keypaste ls</c>. Reading a value is already a verb:
/// <c>keypaste get &lt;entry&gt; --field &lt;KEY&gt; --reveal</c>. Adding a second way to print a
/// secret would widen the surface that has to stay honest for no new capability.
/// </para>
/// <para>
/// <c>ls</c> lists every project (<see cref="ProjectCatalog"/>): its stages, the protected ones marked, and the entries tagged into
/// each. A tag that starts like a project tag and breaks the grammar is a warning. <c>show</c> lists one project's stages, or one
/// with <c>--stage</c>, their entries and each entry's variables; the project is the one the nearest sealed <c>.env.keypaste</c> at or
/// above the working directory names when none is named.
/// </para>
/// <para>
/// Their <c>--json</c> keeps 1.0.0's keys, <c>environments</c> and <c>profile</c>, beside <c>stages</c> and <c>stage</c>, so a script
/// written against either reads it.
/// </para>
/// </remarks>
internal static class ProjectListCommand
{
    /// <summary>The longest name drawn. Generous: this is a listing of the reader's own vault.</summary>
    private const int _displayLength = 512;

    private static readonly Argument<string?> _project = Syntax.Optional("project", "the project, or the one this folder's sealed .env.keypaste names");

    internal static Option<bool> StagesOnly { get; } = Syntax.Flag("--stages", "the project's stages only");

    /// <summary><see cref="StagesOnly"/>'s name before 1.0.1, still taken through 1.x with a notice.</summary>
    internal static Option<bool> FormerProfiles { get; } = new("--profiles") { Arity = ArgumentArity.Zero, Hidden = true };

    internal static CliVerb List { get; } = new("ls", "list projects, their stages and tagged items", ExecuteList)
    {
        CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    internal static CliVerb Show { get; } = new("show", "show a project's stages, items and variables", ExecuteShow)
    {
        _project, CliOptions.Stages, StagesOnly, FormerProfiles, CliOptions.Json, CliOptions.Vault, CliOptions.Keyfile,
    };

    private static int ExecuteList(ParseResult line, CliContext context)
    {
        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Fail(context, "ls", locateError);
        }

        var json = line.GetValue(CliOptions.Json);

        return VaultSession.Open(path, line, context, vault =>
        {
            var catalog = ProjectCatalog.Read(vault);
            Warn(catalog.Problems, context);
            return json ? ProjectsAsJson(catalog.Projects, context) : Projects(catalog.Projects, context);
        });
    }

    private static int ExecuteShow(ParseResult line, CliContext context)
    {
        if (!ProjectCommand.TryStage(line, out var named, out var stageError))
        {
            return Fail(context, "show", stageError);
        }

        if (!VaultLocator.TryResolve(line, context.Environment, out var path, out var locateError))
        {
            return Fail(context, "show", locateError);
        }

        if (!ProjectCommand.TryProject(context, line.GetValue(_project), out var given, out var folderFile, out var projectError))
        {
            return Fail(context, "show", projectError);
        }

        var stage = ProjectCommand.NamedStage(line) is null ? null : named;
        var stagesOnly = line.GetValue(StagesOnly) || line.GetValue(FormerProfiles);
        var json = line.GetValue(CliOptions.Json);

        return VaultSession.Open(path, line, context, vault =>
        {
            if (!ProjectCommand.TryVerified(context, path, vault, folderFile, given, out var project, out var unverified))
            {
                return Fail(context, "show", unverified);
            }

            var catalog = ProjectCatalog.Read(vault);

            if (catalog.Projects.FirstOrDefault(listed => string.Equals(listed.Name, project, StringComparison.Ordinal)) is not { } listing)
            {
                context.Stderr.WriteLine($"keypaste project show: no project '{project}'");
                return CliApp.ExitNotFound;
            }

            // What the project's record could not match back after an edit in another app, so a reference refused by its ID is explained.
            foreach (var finding in ProjectRecords.Findings(vault).Where(finding => string.Equals(finding.Project, project, StringComparison.Ordinal)))
            {
                context.Stderr.WriteLine($"warning: {EntryNameSanitizer.SanitizeProse(finding.Text, _displayLength).Text}");
            }

            return Project(listing, Keys(vault, listing), stage, stagesOnly, json, context);
        });
    }

    private static int Projects(IReadOnlyList<ProjectListing> projects, CliContext context)
    {
        var altered = false;

        foreach (var project in projects)
        {
            var safe = EntryNameSanitizer.Sanitize(project.Name, _displayLength);
            altered |= safe.WasAltered;
            context.Stdout.WriteLine(safe.Text);
            altered |= Environments(project.Environments, context);
        }

        Note(context, altered);
        return CliApp.ExitSuccess;
    }

    /// <summary>One project: its stages, their entries and each entry's variables, or one stage's with <c>--stage</c>.</summary>
    private static int Project(ProjectListing listing, ILookup<(string, EntryName), string> keys, string? stage, bool stagesOnly, bool json, CliContext context)
    {
        var environments = listing.Environments
            .Where(environment => stage is null || string.Equals(environment.Name, stage, StringComparison.Ordinal))
            .ToList();

        if (environments.Count == 0)
        {
            context.Stderr.WriteLine($"keypaste project show: '{listing.Name}' has no '{stage}' stage");
            return CliApp.ExitNotFound;
        }

        if (stagesOnly)
        {
            if (json)
            {
                CliJson.WriteArray(context.Stdout, environments, (writer, environment) =>
                {
                    writer.WriteString("stage", environment.Name);
                    writer.WriteString("profile", environment.Name);
                    writer.WriteBoolean("protected", environment.IsProtected);
                });
            }
            else
            {
                foreach (var environment in environments)
                {
                    context.Stdout.WriteLine(environment.Name);
                }
            }

            return CliApp.ExitSuccess;
        }

        if (json)
        {
            return ProjectsAsJson([listing with { Environments = environments }], context, keys);
        }

        Note(context, Environments(environments, context, keys));
        return CliApp.ExitSuccess;
    }

    /// <summary>The variable fields each tagged entry gives each stage of a project, by stage and entry; names only.</summary>
    private static ILookup<(string, EntryName), string> Keys(Vault vault, ProjectListing listing) =>
        listing.Environments
            .SelectMany(environment => EnvResolution.List(vault, listing.Name, environment.Name).Sources
                .Select(source => (Place: (environment.Name, source.Entry), Name: source.Key)))
            .ToLookup(pair => pair.Place, pair => pair.Name);

    /// <summary>Writes each stage, indented, with its tagged entries beneath it and, when given, each entry's variables beneath that.</summary>
    /// <returns>Whether any drawn name is not what the vault holds.</returns>
    private static bool Environments(IEnumerable<ProjectEnvironment> environments, CliContext context, ILookup<(string, EntryName), string>? keys = null)
    {
        var altered = false;

        foreach (var environment in environments)
        {
            context.Stdout.WriteLine(environment.IsProtected ? $"  {environment.Name}  protected" : $"  {environment.Name}");

            foreach (var member in environment.Members)
            {
                var safe = EntryNameSanitizer.SanitizePath(Path(member), maximumLength: _displayLength);
                altered |= safe.WasAltered;
                context.Stdout.WriteLine("    " + safe.Text);

                foreach (var key in keys?[(environment.Name, member)] ?? [])
                {
                    var safeKey = EntryNameSanitizer.Sanitize(key, _displayLength);
                    altered |= safeKey.WasAltered;
                    context.Stdout.WriteLine("      " + safeKey.Text);
                }
            }
        }

        return altered;
    }

    private static int ProjectsAsJson(IReadOnlyList<ProjectListing> projects, CliContext context, ILookup<(string, EntryName), string>? keys = null)
    {
        CliJson.WriteArray(context.Stdout, projects, (json, project) =>
        {
            json.WriteString("project", project.Name);
            StagesAsJson(json, "stages", project.Environments, keys);
            StagesAsJson(json, "environments", project.Environments, keys);
        });

        return CliApp.ExitSuccess;
    }

    /// <summary>A project's stages as one JSON array, under <c>stages</c> and again under 1.0.0's <c>environments</c>.</summary>
    private static void StagesAsJson(Utf8JsonWriter json, string name, IReadOnlyList<ProjectEnvironment> stages, ILookup<(string, EntryName), string>? keys)
    {
        json.WriteStartArray(name);

        foreach (var environment in stages)
        {
            json.WriteStartObject();
            json.WriteString("name", environment.Name);
            json.WriteBoolean("protected", environment.IsProtected);
            json.WriteStartArray("members");

            foreach (var member in environment.Members)
            {
                json.WriteStartObject();
                json.WriteString("path", Path(member));
                json.WriteString("group", member.GroupPath);
                json.WriteString("title", member.Title);

                if (keys is not null)
                {
                    json.WriteStartArray("keys");

                    foreach (var key in keys[(environment.Name, member)])
                    {
                        json.WriteStringValue(key);
                    }

                    json.WriteEndArray();
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    /// <summary>Names each tag that starts like a project tag and is ignored, and whether it still protects its entry.</summary>
    private static void Warn(IReadOnlyList<ProjectTagProblem> problems, CliContext context)
    {
        foreach (var problem in problems)
        {
            var sentence = $"'{Path(problem.Entry)}' has the tag '{problem.Tag}', which puts it in no project: {problem.Problem}"
                + (problem.Protects ? "; every release of the item is still asked about live" : string.Empty);
            context.Stderr.WriteLine($"warning: {EntryNameSanitizer.SanitizeProse(sentence, _displayLength).Text}");
        }
    }

    private static string Path(EntryName entry) => entry.GroupPath.Length == 0 ? entry.Title : entry.GroupPath + "/" + entry.Title;

    /// <summary>Says on stderr that at least one drawn name is not the name the vault holds.</summary>
    /// <remarks>
    /// stderr rather than stdout, and no mark in the listing, because this output is parsed:
    /// <c>scripts/verify-keepassxc-writeback.sh</c> compares it against what KeePassXC reports. A
    /// parser does not read stderr, and a person does.
    /// </remarks>
    private static void Note(CliContext context, bool altered)
    {
        if (altered)
        {
            context.Stderr.WriteLine("note: a displayed name is not what the vault holds.");
        }
    }

    private static int Fail(CliContext context, string verb, string message)
    {
        context.Stderr.WriteLine($"keypaste project {verb}: {message}");
        return CliApp.ExitUsageError;
    }
}
